using System.Diagnostics;
using System.Text;
using Xunit;

namespace T80.Analysis.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("T80 history ");
    private const string A = "folder/receiver [1].cs", B = "folder/å companion.cs", C = "-extra.cs";

    public HistoryTests() => Git("init", "--quiet", ".");

    private string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        foreach (string arg in new[] { "-c", "user.name=Test", "-c", "user.email=t@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        string error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, error);
        return output.TrimEnd('\r', '\n');
    }

    private void Edit(string path)
    {
        string file = Path.Combine(root.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, "line\n");
    }

    private void Commit(string subject, params string[] paths)
    {
        foreach (var path in paths) Edit(path);
        Git("add", "--all", "--", ".");
        Git("commit", "--allow-empty", "--quiet", "-m", subject);
    }

    [Fact]
    public void LiteralPathsCountsExamplesAndWindowAreIndependentOfDisplayLimit()
    {
        Commit("first", A, B, C);
        Commit("just anchor", A);
        Commit("more Ω", A, B);
        var id = Git("rev-parse", "HEAD");
        Commit("empty");
        Commit("broad", [A, B, .. Enumerable.Range(0, 51).Select(n => $"bulk/{n}")]);
        var report = History.Changes(root.FullName, [A, A], 5, 1, 1);
        Assert.Equal(2, report.Total);
        var row = Assert.Single(report.Rows);
        Assert.Equal(B, row.Label);
        Assert.Contains(A, row.Detail);
        Assert.Contains("2/3", row.Detail);
        Assert.Equal("absent", row.Cells[1].State);
        Assert.Equal(["more Ω", "first"], row.Cells[2].Sites.Select(e => e.Text));
        Assert.Equal(id, row.Cells[2].Sites[0].Context);
        Assert.Contains(report.Notes, n => n.Contains("Excluded 1"));
        Assert.Empty(History.Changes(root.FullName, [A], 4, 2, 10).Rows);
        Assert.Single(History.Changes(root.FullName, [A], 5, 2, 10).Rows);
    }

    [Fact]
    public void WorkingSetCombinesStagedUnstagedAndUntrackedWithoutWritingTheIndex()
    {
        Commit("together", A, B, C);
        File.Delete(Path.Combine(root.FullName, C));
        Commit("remove");
        Assert.Empty(History.Changes(root.FullName, [], 10, 1, 10).Rows);
        Edit(A);
        Git("add", "--", A);
        Edit(B);
        Edit(C);
        string index = Path.Combine(root.FullName, ".git", "index");
        var before = File.ReadAllBytes(index);
        var report = History.Changes(Path.Combine(root.FullName, "folder"), [], 10, 1, 10);
        Assert.Equal(before, File.ReadAllBytes(index));
        Assert.Equal(3, report.Total);
        Assert.All(report.Rows, r => Assert.Equal("present", r.Cells[1].State));
        var selected = History.Changes(root.FullName, [A, B], 10, 1, 10);
        Assert.Equal([C, C, B], selected.Rows.Select(r => r.Label));
        Assert.Equal(["absent", "absent", "present"], selected.Rows.Select(r => r.Cells[1].State));
    }

    [Fact]
    public void ShallowBoundaryDoesNotCountAsEveryFileChangingTogether()
    {
        Commit("base", C);
        Commit("change", A, B);
        Git("clone", "--quiet", "--depth=1", "--no-local", "--no-checkout", ".", "shallow copy");
        var report = History.Changes(Path.Combine(root.FullName, "shallow copy"), [A], 10, 1, 10);
        Assert.Empty(report.Rows);
        Assert.Contains(report.Notes, n => n.Contains("Shallow history. Excluded 1"));
    }

    [Fact]
    public void WorkingSetDoesNotRunAConfiguredCleanFilter()
    {
        File.WriteAllText(Path.Combine(root.FullName, ".gitattributes"), "*.cs filter=probe\n");
        Commit("initial", A, B);
        Git("config", "filter.probe.required", "true");
        Git("config", "filter.probe.clean", "no-such-filter");
        File.WriteAllText(Path.Combine(root.FullName, A), "next\n");
        var report = History.Changes(root.FullName, [], 10, 1, 10);
        Assert.Equal([".gitattributes", B], report.Rows.Select(row => row.Label));
    }

    [Fact]
    public void UnbornHeadAndRepositoryBoundariesAreExplicit()
    {
        Edit(A);
        var report = History.Changes(root.FullName, [], 100, 1, 10);
        Assert.Empty(report.Rows);
        Assert.Contains("No commits at HEAD.", report.Notes);
        Assert.Throws<ArgumentException>(() => History.Changes(root.FullName, ["../other"], 2, 1, 10));
        Assert.Throws<ArgumentException>(() => History.Changes(root.FullName, [A], 0, 1, 10));
    }

    public void Dispose()
    {
        // Git marks loose objects read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        root.Delete(true);
    }
}
