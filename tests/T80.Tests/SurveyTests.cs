using System.Diagnostics;
using System.Text.Json;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class SurveyTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("T80 observation ");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private string Source => Path.Combine(root.FullName, "Two paths.cs");
    private static string Sample => Path.Combine(AppContext.BaseDirectory, "samples", "vi-observe.lisp");

    public SurveyTests()
    {
        File.WriteAllText(Source, """
            class X {
                void CreateAsync() {
                    try {
                        WriteSourcesAsync(stagePath, sources);
                        ValidateStagedAsync(stagePath, workspace);
                        MoveExactSources(stagePath, rootPath);
                        File.Move(stagedDescriptorPath, rootPath);
                    } finally { gate?.Dispose(); }
                }
                void PublishAsync() {
                    try {
                        WriteSourcesAsync(stagePath, sources);
                        ValidateStagedAsync(stagePath, workspace);
                        MoveExactSources(stagePath, RootPath);
                        File.Replace(stagedDescriptorPath, RootPath);
                        EnsureEquivalent(expected, publishedState);
                    } catch { Rollback(); throw; }
                }
                bool One(int amount) => amount > 0 && amount <= 100;
                bool Two(int n) => n > 0 && n <= 100;
            }
            """);
    }

    private async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "lisp", "t80-lisp.exe"))
        {
            WorkingDirectory = root.FullName,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync().WaitAsync(Timeout); }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        return (child.ExitCode, await output, await error);
    }

    [Fact]
    public async Task ScriptCanReadEachObservationAndCollectEvidenceWithoutWindowOrPrinterNoise()
    {
        string script = Path.Combine(root.FullName, "trial.lisp");
        File.WriteAllText(script, """
            (format t "ordinary output")
            (let* ((file (first *arguments*))
                   (pair (asymmetry file "CreateAsync" "PublishAsync"
                             :steps '(("Verify" "^EnsureEquivalent"))))
                   (states (mapcar (lambda (c) (getf c :state)) (getf (first (getf pair :rows)) :cells))))
              (unless (equal states '("absent" "present")) (error "Unpaired observation lost"))
              (failure-paths file "PublishAsync" :steps '(("Replace" "File[.]Replace")))
              (duplicate-decisions "." :concepts '(("limit" "> 0 && .* <= 100")))
              (contract-mentions (list file "absent") '("rootPath" "Nothing"))
              (boundaries (list file ".") '(("Publish" "call:File[.]Replace")))
              (change-propagation (second *arguments*) :changed '("empty.txt"))
              (let ((ref (corr-search file :exhaustive 2 :minimum 0.0d0)))
                (corr-wait ref)
                (let* ((page (corr-page ref :count 1))
                       (family (first (getf page :families))))
                  (corr-members (getf family :ref) :count 1)
                  (corr-inspect (getf family :representative)))))
            """);
        using var init = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "init", "-q" }
        })!;
        await init.WaitForExitAsync().WaitAsync(Timeout);
        Assert.Equal(0, init.ExitCode);

        var result = await Run("--observe", script, "--", Path.GetFileName(Source), root.FullName);
        Assert.True(result.Exit == 0, result.Error);
        var records = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
        Assert.Equal(["procedures", "failures", "duplicates", "contracts", "boundaries", "change-propagation",
            "correlator", "correlator", "correlator"], records.Select(r => r.GetProperty("instrument").GetString()));
        JsonElement Cell(int instrument, int cell) => records[instrument].GetProperty("rows")[0].GetProperty("cells")[cell];
        Assert.Equal(Source, Cell(0, 1).GetProperty("sites")[0].GetProperty("path").GetString());
        Assert.Contains("Rollback()", Cell(1, 1).GetRawText());
        Assert.Equal(2, Cell(2, 0).GetProperty("sites").GetArrayLength());
        Assert.Equal(2, Cell(2, 0).GetProperty("count").GetInt32());
        Assert.Equal("limit", records[2].GetProperty("rows")[0].GetProperty("label").GetString());
        Assert.Equal("unknown", Cell(3, 1).GetProperty("state").GetString());
        Assert.Equal("present", Cell(4, 1).GetProperty("state").GetString());
        var page = records[6].GetProperty("result");
        Assert.Equal("exact", page.GetProperty("coverage").GetString());
        Assert.Equal(2, page.GetProperty("workers").GetInt32());
        Assert.Equal(page.GetProperty("total").GetInt64(), page.GetProperty("visited").GetInt64());
        Assert.Equal(["page", "members", "inspect"], records.Skip(6).Select(r => r.GetProperty("operation").GetString()));
    }

    [Fact]
    public async Task BatchReturnsANonzeroStatusOnFailedSearch()
    {
        var path = Path.Combine(root.FullName, "query.lisp");
        File.WriteAllText(path, """(corr-wait (corr-search "missing-source-file"))""");
        var result = await Run("--observe", path);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Output);
        Assert.Contains("failed", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SameMatrixInViAndBatchStartsOnTheUnpairedStepAndOpensItsEvidence()
    {
        using var image = new LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open(Source);
        Result? output = null;
        vi.DisplayResult = view => output = view;
        async Task Command(string command)
        {
            foreach (char c in ":" + command) vi.Type(c);
            vi.Key(Keys.Enter);
            await vi.Pending.WaitAsync(Timeout);
        }
        await Command("runtime vi-observe");
        await Command("publication");
        Assert.True(vi.Correlating, vi.Message);
        Assert.Equal("Verify published", vi.Field!.Selected);
        Assert.Null(output);
        vi.Type('q');
        await Command("table");
        Assert.True(output != null, vi.Message);
        using var view = output;
        string Screen() => string.Join("\n", view.Frame!.Children!.SelectMany(p => p.Lines!));
        Assert.Contains("> Verify published", Screen());
        Assert.Contains("EnsureEquivalent(expected, publishedState)", Screen());
        await view.Send("SPACE");
        Assert.Null(view.Error);
        Assert.Contains(Source, Screen());
        await view.Send("N");
        Assert.Null(view.Error);
        Assert.Contains("C# invocation syntax", Screen());
        await view.Send("N");
        await view.Send("UP");
        Assert.Null(view.Error);
        Assert.Contains("> Publish descriptor", Screen());
        Assert.False(vi.Dirty);
        var result = await Run("--run", Sample, "UP", "--", Source);
        Assert.True(result.Exit == 0, result.Error);
        Assert.Contains("> Verify published", result.Output);
        Assert.Contains("> Publish descriptor", result.Output);
    }

    public void Dispose() => root.Delete(true);
}
