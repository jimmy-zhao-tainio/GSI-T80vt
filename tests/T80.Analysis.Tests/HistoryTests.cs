using System.Diagnostics;
using System.Text;
using Xunit;

namespace T80.Analysis.Tests;

public sealed partial class HistoryTests : IDisposable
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

    [Fact]
    public void PortableFixtureUsesEveryColumnAndKeepsTheFamilySeparate()
    {
        const string main = "000000100000000000110001111001";
        const string partner = "000000000000000000000001111001";
        const string family = "000000100000000000110001111011";
        string all = new('1', 30);
        var single = CouplingRow.Measure("B", main, all, partner);
        Assert.Equal((5, 8, 0, 22), (single.Joint, single.WithAnchor, single.Other, single.WithoutAnchor));
        Assert.Equal(62.5, single.DifferencePp);
        var expanded = CouplingRow.Measure("B", family, all, partner);
        Assert.Equal((5, 9, 0, 21), (expanded.Joint, expanded.WithAnchor, expanded.Other, expanded.WithoutAnchor));
        Assert.Equal(500d / 9, expanded.DifferencePp);
        Assert.Equal(0d, CouplingRow.Measure("always", main, all, all).DifferencePp);
        var unknown = CouplingRow.Measure("B", "1010", "?11?", "1001");
        Assert.Equal((1, 1, 0d), (unknown.WithAnchor, unknown.WithoutAnchor, unknown.DifferencePp));
        Assert.Throws<ArgumentException>(() => CouplingRow.Measure("B", "1", "10", "0"));
    }

    private const string Anchor = "Core/Source.cs", Local = "Core/Other.cs", Outside = "Other/Space [1].cs";
    private CouplingResult Read(CouplingQuery q) => History.Coupling(root.FullName, q);

    [Fact]
    public void CountsBeforeLimitingAndRanksPositiveZeroNegativeThenUnavailable()
    {
        const string busy = "Busy.cs", negative = "A.cs", tie = "Z.cs", late = "Late.cs";
        Commit("root", Anchor, Local, Outside, busy, negative, tie);
        Commit("with", Anchor, Outside, tie, busy);
        var start = Git("rev-parse", "HEAD");
        Commit("other", Local, busy, negative);
        Commit("other", Local, busy, negative, late);
        Commit("other", Local, busy, negative, late);
        string end = Git("rev-parse", "HEAD");
        Commit("future", Anchor, negative);
        var q = new CouplingQuery(Anchor, "Core", end, Support: 1);
        var report = Read(q);
        Assert.Equal(end, report.Query.Revision);
        Assert.Equal(start, report.Timeline[0].Id);
        Assert.Equal(end, report.Timeline[^1].Id);
        Assert.Equal([true, false, false, false], report.Timeline.Select(c => c.Anchor));
        Assert.Equal([negative, busy, late, Outside, tie], report.Field.Select(r => r.Path));
        Assert.Equal([Outside, tie, busy, negative, late], report.Page().Select(r => r.Path));
        Assert.Equal([100d, 100d, 0d, -100d, null], report.Page().Select(r => r.DifferencePp));
        var limited = Read(q with { Limit = 1, Offset = 2 });
        Assert.Equal(5, limited.Field.Length);
        Assert.Equal(busy, Assert.Single(limited.Page()).Path);
        Assert.Equal(4, limited.Cost.GitProcesses);
        Assert.Equal([busy, negative], Read(q with { Support = 3 }).Page().Select(r => r.Path));
        var recent = Read(q with { Commits = 2 });
        Assert.True(recent.Coverage.WindowLimited);
        Assert.Equal(2, recent.Coverage.Scanned);
        Assert.All(recent.Field, row => Assert.Null(row.DifferencePp));
        Assert.Equal(1, Read(q with { Revision = start }).Coverage.Roots);
        Assert.All(Read(q with { Revision = start }).Field, row => Assert.Null(row.DifferencePp));
    }

    [Fact]
    public void CreationDeletionAndRenameUseTheActualParent()
    {
        const string renamed = "Other/Renamed.cs";
        Commit("base", Local);
        Commit("create A", Anchor);
        Commit("create B", Anchor, Outside);
        Commit("joint", Anchor, Outside);
        Git("mv", "--", Outside, renamed);
        Commit("rename", Local);
        Commit("renamed", Local, renamed);
        File.Delete(Path.Combine(root.FullName, Anchor));
        Commit("delete A", renamed);
        Commit("gone", Local, renamed);
        Commit("recreate", Anchor, renamed);
        var q = new CouplingQuery(Anchor, "Core/", Support: 1);
        var result = Read(q);
        var before = result.Field.Single(row => row.Path == Outside);
        var after = result.Field.Single(row => row.Path == renamed);
        Assert.Equal("00110000", before.Eligible);
        Assert.Equal("01110000", before.Touched);
        Assert.Equal((1, 1, 1, 1), (before.Joint, before.WithAnchor, before.Other, before.WithoutAnchor));
        Assert.Equal("00001100", after.Eligible);
        Assert.Equal("00011111", after.Touched);
        Assert.Equal((1, 1, 1, 1), (after.Joint, after.WithAnchor, after.Other, after.WithoutAnchor));
        Assert.Empty(Read(q with { Support = 3 }).Field);
    }

    [Fact]
    public void ScopeFilteringFollowsTheAllPathLimitAndRetainsTests()
    {
        const string excluded = "Generated/X.cs", suffix = "X.g.cs", lower = "tests/Check.G.cs",
            sibling = "Core/Source.Part.cs", other = "CoreTests/Tests.cs";
        Commit("base", Anchor, Local, excluded, suffix, lower, other);
        Commit("oversized", [Anchor, other, .. Enumerable.Range(1, 49).Select(i => $"blob{i}.txt")]);
        Commit("outside", other, "Core/Doc.txt");
        Commit("sibling", sibling, other, lower, excluded, suffix);
        Commit("main", Anchor, other, lower, excluded, suffix);
        var q = new CouplingQuery(Anchor, "Core/", Support: 1, ExcludeDirectories: ["Generated", "Tests"], ExcludeSuffixes: [".g.cs"]);
        var result = Read(q);
        Assert.Equal(1, result.Coverage.Oversized);
        Assert.Equal(1, result.Coverage.OutsideScope);
        Assert.Equal([other, lower], result.Field.Select(r => r.Path));
        Assert.Equal([false, true], result.Timeline.Select(c => c.Anchor));
        Assert.Equal([true, true], Read(q with { Family = true }).Timeline.Select(c => c.Anchor));
        Assert.All(result.Field, row => Assert.Equal(0d, row.DifferencePp));
    }

    [Fact]
    public void MergeIsSkippedAndAnInterleavedBranchCannotInventOpportunities()
    {
        Commit("root", Anchor, Local);
        var main = Git("branch", "--show-current");
        Git("checkout", "-q", "-b", "side");
        Commit("create outside on side", Local, Outside);
        Commit("touch on side", Local, Outside);
        string side = Git("rev-parse", "HEAD");
        Git("checkout", "-q", main);
        Commit("independent main", Anchor);
        Git("merge", "--quiet", "--no-ff", "side", "-m", "merge");
        Commit("after merge", Anchor, Outside);
        string latest = Git("rev-parse", "HEAD");
        var data = Read(new(Anchor, "Core", Support: 1));
        Assert.Equal(5, data.Coverage.Scanned);
        var row = Assert.Single(data.Field);
        Assert.Equal((1, 1, 1, 1), (row.Joint, row.WithAnchor, row.Other, row.WithoutAnchor));
        Assert.Equal([side, latest], data.Timeline.Where((c,i) => row.Eligible[i] == '1').Select(c => c.Id));
    }

    [Fact]
    public void InvalidQueriesAndCancellationNeverBecomeObservedZeros()
    {
        var q = new CouplingQuery(Anchor, "Core");
        foreach (string path in new[] { "../a.cs", "Core/../a.cs", "/Core/A.cs", "C:/Core/A.cs", "Core//x.cs",
            "Core/./x.cs", "Core/a\0.cs", "Core/a\n.cs", "Core/x.txt", "CoreElse/a.cs" })
            Assert.Throws<ArgumentException>(() => Read(q with { Anchor = path }));
        Assert.Throws<ArgumentException>(() => Read(q with { Scope = "." }));
        Assert.Throws<ArgumentException>(() => Read(q with { Revision = "--all" }));
        Assert.Throws<ArgumentException>(() => Read(q with { Limit = 201 }));
        Assert.Throws<ArgumentException>(() => Read(q with { Offset = -1 }));
        Assert.Throws<OperationCanceledException>(() => History.Coupling(root.FullName, q, new(true)));
        Assert.Throws<IOException>(() => Read(q));
    }

    public void Dispose()
    {
        // Git marks loose objects read-only on Windows.
        if (OperatingSystem.IsWindows())
            foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        root.Delete(true);
    }
}
