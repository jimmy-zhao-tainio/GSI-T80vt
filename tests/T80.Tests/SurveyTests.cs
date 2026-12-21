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

    private string Git(params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        foreach (var arg in new[] { "-c", "user.name=Test", "-c", "user.email=t@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=/dev/null", "-c", "core.autocrlf=false" }.Concat(args))
            info.ArgumentList.Add(arg);
        using var child = Process.Start(info)!;
        var text = child.StandardOutput.ReadToEnd();
        var error = child.StandardError.ReadToEnd();
        child.WaitForExit();
        Assert.True(child.ExitCode == 0, error);
        return text.Trim();
    }

    [Fact]
    public async Task CouplingReturnsTheSameFractionsAndWitnessesInViAndHeadlessMode()
    {
        string repo = Path.Combine(root.FullName, "example");
        Directory.CreateDirectory(Path.Combine(repo, "scope"));
        const string a = "scope/one.cs", b = "other.cs", sibling = "scope/two.cs";
        string Make(params string[] paths)
        {
            foreach (var path in paths) File.AppendAllText(Path.Combine(repo, path), "test\n");
            Git("-C", repo, "add", ".");
            Git("-C", repo, "commit", "-q", "-m", "observation");
            return Git("-C", repo, "rev-parse", "HEAD");
        }

        try
        {
            Git("init", "--quiet", repo);
            Make(a, b, sibling);
            string[] ids = [Make(a, b), Make(sibling), Make(a), Make(a, b), Make(a, b)];
            var result = await Run("--observe", Sample, "--", "coupling", "example", a, "scope", ids[^1]);
            Assert.True(result.Exit == 0, result.Error);
            using var data = JsonDocument.Parse(result.Output);
            var report = data.RootElement;
            Assert.Equal(ids, report.GetProperty("timeline").EnumerateArray().Select(c => c.GetProperty("id").GetString()));
            var row = Assert.Single(report.GetProperty("rows").EnumerateArray());
            Assert.Equal(b, row.GetProperty("label").GetString());
            Assert.Equal("11111", row.GetProperty("eligible").GetString());
            Assert.Equal("10011", row.GetProperty("touched").GetString());
            Assert.Equal(75, row.GetProperty("difference-pp").GetDouble());
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(directory: root.FullName);
            Result? response = null;
            vi.DisplayResult = view => response = view;
            async Task Command(string name)
            {
                foreach (char ch in ":" + name) vi.Type(ch);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(Timeout);
            }
            await Command("runtime vi-observe");
            await Command($"coupling example | {a} | scope | {ids[^1]}");
            var history = vi.Coupling;
            Assert.True(history != null, vi.Message);
            Assert.Equal(b, history.Selected);
            Assert.Equal((3, 4, 0, 1), (history.Row.Joint, history.Row.WithAnchor, history.Row.Other, history.Row.WithoutAnchor));
            Assert.Equal(75, history.Row.DifferencePp);
            Assert.Equal("observation", history.Commit.Subject);
            Assert.Equal("A + B", history.State(0));
            Assert.Equal("neither", history.State(1));
            Assert.Equal("A only", history.State(2));
            vi.Key(Keys.Enter);
            vi.Key(Keys.Down);
            Assert.Equal(ids[1], history.Commit.Id);
            vi.Type('q');
            Assert.False(vi.Correlating);
            await Command("corr");
            Assert.Same(history, vi.Coupling);
            Assert.Equal(ids[1], history.Commit.Id);
            vi.Type('q');
            await Command("table");
            Assert.True(response != null, vi.Message);
            using var table = response;
            string Screen() => string.Join("\n", table.Frame!.Children!.SelectMany(p => p.Lines!));
            Assert.Contains("> other.cs", Screen());
            Assert.Contains("3/4", Screen());
            Assert.Contains("0/1", Screen());
            Assert.Contains("+75.0", Screen());
            await table.Send("SPACE");
            string evidence = Screen();
            foreach (var id in ids) Assert.Contains(id, evidence);
            Assert.Contains("A only", evidence);
            Assert.Contains("neither", evidence);
            Assert.Equal(3, evidence.Split("A + B").Length - 1);
            await table.Send("N");
            Assert.Contains(ids[^1], Screen());
            await table.Send("N");
            Assert.Contains("> other.cs", Screen());
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        }
    }

    [Fact]
    public async Task BoundaryOpensPinnedSourceWithoutTouchingTheCheckout()
    {
        string repo = Path.Combine(root.FullName, "fixture");
        Directory.CreateDirectory(repo);
        Git("init", "--quiet", repo);
        string Save(string provider, string consumer)
        {
            File.WriteAllText(Path.Combine(repo, "P.cs"), provider);
            File.WriteAllText(Path.Combine(repo, "C.cs"), consumer);
            Git("-C", repo, "add", ".");
            Git("-C", repo, "commit", "-qm", "revision");
            return Git("-C", repo, "rev-parse", "HEAD");
        }
        try
        {
            string first = Save("class P { public int Read(int n) => n; }", "class C { int F(P p) => p.Read(1); }");
            string second = Save("class P { public int Read(int n) => n + 3; }", "class C { int F(P p) => p.Read(2); }");
            Save("class P { }", "class C { }");
            var result = await Run("--observe", Sample, "--", "boundary", "fixture", "P.cs#P.Read", second, "1");
            Assert.True(result.Exit == 0, result.Error);
            using var json = JsonDocument.Parse(result.Output);
            var report = json.RootElement;
            Assert.Equal(first, report.GetProperty("timeline")[0].GetProperty("parent").GetString());
            var change = report.GetProperty("rows")[0].GetProperty("cells")[0].GetProperty("changes")[0];
            Assert.True(change.GetProperty("declaration-changed").GetBoolean());
            Assert.Equal("changed", change.GetProperty("state").GetString());
            var site = report.GetProperty("sites")[change.GetProperty("after").GetInt32()];
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(directory: root.FullName);
            async Task Ex(string name)
            {
                foreach (char ch in ":" + name) vi.Type(ch);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(Timeout);
            }
            await Ex("runtime vi-observe");
            await Ex($"boundary fixture | P.cs#P.Read | {second} | 1");
            Assert.True(vi.Boundary != null, vi.Message);
            var view = vi.Boundary;
            Assert.Equal(second, view.Revision);
            Assert.Equal(site.GetProperty("use").GetProperty("blob").GetString(), view.Use!.Blob);
            Assert.Equal("P.cs", view.Target!.Path);
            using var font = new VgaSurface(new Size(900, 496), 1);
            view.Draw(font, new(Point.Empty, font.Size), null, 0);
            var selected = view.Selected;
            view.Key("]");
            view.Draw(font, new(Point.Empty, font.Size), null, 10);
            Assert.True(view.Animating);
            view.Scroll(new Point(120, 80), false, -300);
            view.Draw(font, new(0, 0, 192, 96), null, 11);
            Assert.Equal(selected, view.Selected);
            Assert.False(view.Animating);
            vi.Type(' ');
            Assert.Equal(first, view.Revision);
            vi.Type('f');
            Assert.StartsWith("FIELD ", view.Describe());
            Assert.Equal(first, view.Revision);
            vi.Key(Keys.Enter);
            Assert.False(vi.Correlating);
            Assert.Equal(2, vi.Panes.All.Count);
            Assert.All(vi.Panes.All, pane =>
            {
                Assert.Null(pane.Document.Path);
                Assert.EndsWith(first[..10], pane.Document.HistoricalName);
                Assert.False(pane.Document.Dirty);
            });
            Assert.Contains("p.Read(1)", vi.Panes.All[0].Document.Text.ToString());
            Assert.Equal("Read", vi.Panes.All[0].Document.Text.Slice(vi.Panes.All[0].Caret, 4));
            await Ex("corr");
            Assert.Same(view, vi.Boundary);
            Assert.StartsWith("FIELD ", view.Describe());
            vi.Type('s');
            Assert.StartsWith("SPECTRUM ", view.Describe());
            Assert.Equal(first, view.Revision);
            vi.Type(' ');
            vi.Key(Keys.Enter);
            Assert.Contains("p.Read(2)", vi.Panes.All[0].Document.Text.ToString());
            Assert.Equal(2, vi.Panes.All.Count);
            await Ex("corr");
            vi.Type('q');
            Assert.False(vi.Correlating);
            Assert.Equal("class C { }", File.ReadAllText(Path.Combine(repo, "C.cs")));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        }
    }

    [Fact]
    public async Task SemanticBorrowsOneColumnAndVisitsTwoRevisionsOfTheSameFile()
    {
        const string parent = """
            class C {
              int A(P p) => p.Read(1);
              int B(P p) => p.Read(2);
            }
            """;
        const string child = """
            class C {
              int Combined(P p) => p.Read(3) + p.Next();
            }
            """;
        string repo = Path.Combine(root.FullName, "semantic");
        Git("init", "--quiet", repo);
        string Commit(string text)
        {
            File.WriteAllText(Path.Combine(repo, "C.cs"), text);
            Git("-C", repo, "add", ".");
            Git("-C", repo, "commit", "-qm", "revision");
            return Git("-C", repo, "rev-parse", "HEAD");
        }
        try
        {
            File.WriteAllText(Path.Combine(repo, "P.cs"),
                "class P { public int Read(int n) => n; public int Next() => 5; }");
            File.WriteAllText(Path.Combine(repo, "Peer.cs"), "class Peer { int X(P p) => p.Next(); }");
            Commit("class C {}");
            string old = Commit(parent);
            string current = Commit(child);
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(directory: root.FullName);
            async Task Ex(string name)
            {
                foreach (char ch in ":" + name) vi.Type(ch);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(Timeout);
            }
            await Ex("runtime vi-observe");
            await Ex("boundary semantic | P.cs#P | HEAD | 2");
            Assert.True(vi.Boundary != null, vi.Message);
            var view = vi.Boundary;
            vi.Key(Keys.Right);
            Assert.Equal(current, view.Revision);
            Assert.Equal("C.cs", view.Use!.Path);
            // Remove access to the repository before the first Lisp read.
            Directory.Move(repo, Path.Combine(root.FullName, "detached"));
            await Ex("runtime vi-semantic");
            Assert.Null(vi.Message);
            await Ex("semantic");
            Assert.True(view.Map != null, vi.Message);
            var map = view.Map;
            Assert.Equal(2, map.Selection.Count());
            Assert.Equal(2, map.X.Use.Line);
            Assert.Equal(2, map.Y!.Use.Line);
            using var font = new VgaSurface(new Size(900, 496), 1);
            void Draw(long ticks) => view.Draw(font, new(Point.Empty, font.Size), null, ticks);
            Draw(0);
            Assert.True(view.Press(new Point((int)(.46 * view.Plot.Width), view.Plot.Height * 3 / 4)));
            Assert.Equal("Peer.cs", map.Y!.Use.Path);
            Assert.True(view.Move(new Point((int)(.46 * view.Plot.Width), view.Plot.Height / 4)));
            Assert.Equal(2, map.Y!.Use.Line);
            vi.Type(']');
            Draw(10);
            Assert.True(view.Animating);
            Assert.Contains("+3 dB", view.Describe());
            vi.Key(Keys.PageDown);
            Assert.Equal(3, map.Y!.Use.Line);
            Assert.Equal(old, map.Y.Revision);
            vi.Type(' ');
            Assert.Equal(3, map.Y.Use.Line);
            Draw(200);
            await Ex("eval (vi-message \"~D\" (getf (sc-previous (getf (sc-current) :prior)) :line))");
            Assert.Equal("3", vi.Message);

            void AssertPair()
            {
                Assert.False(vi.Correlating, vi.Message);
                Assert.Equal(2, vi.Panes.All.Count);
                var x = vi.Panes.All[0];
                var y = vi.Panes.All[1];
                Assert.NotSame(x.Document, y.Document);
                Assert.Equal(current, x.Document.HistoricalRevision);
                Assert.Equal(old, y.Document.HistoricalRevision);
                Assert.Equal(child.ReplaceLineEndings("\n"), x.Document.Text.ToString().TrimEnd('\n'));
                Assert.Equal(parent.ReplaceLineEndings("\n"), y.Document.Text.ToString().TrimEnd('\n'));
                Assert.Equal(1, x.Document.Text.LineAt(x.Caret));
                Assert.Equal(2, y.Document.Text.LineAt(y.Caret));
                Assert.Equal("Read", x.Document.Text.Slice(x.Caret, 4));
                Assert.Equal("Read", y.Document.Text.Slice(y.Caret, 4));
            }
            vi.Key(Keys.Enter);
            AssertPair();
            await Ex("corr");
            Assert.Same(map, vi.Boundary?.Map);
            await Ex("eval (sc-visit)");
            Assert.Null(vi.Message);
            AssertPair();
            await Ex("corr");
            await Ex("eval (sc-pipe (sc-keep #'sc-unmatched))");
            Assert.Null(vi.Message);
            Assert.Single(view.Map!.Selection);
            Assert.Equal(3, view.Map.Y!.Use.Line);
            await Ex("eval (sc-replay)");
            Assert.Equal(2, view.Map!.Selection.Count());
            Assert.Contains("+3 dB", view.Describe());
            await Ex("eval (sc-pipe (sc-keep (constantly nil)))");
            Assert.Equal("0 selected", vi.Message);
            Assert.Equal(2, view.Map.Selection.Count());
            vi.Key(Keys.End);
            Assert.Null(view.Map.Prior);
            Assert.Equal("Peer.cs", view.Map.Y!.Use.Path);
            await Ex("eval (sc-visit :peer)");
            Assert.Equal(current, vi.Panes.Current.Document.HistoricalRevision);
            Assert.Contains("class Peer", vi.Panes.Current.Document.Text.ToString());
            await Ex("corr");
            await Ex("eval (defparameter *saved* (vi-boundary-cursor))");
            vi.Type('q');
            Assert.Same(view, vi.Boundary);
            Assert.Null(view.Map);
            Assert.Equal("p.Next()", view.Use!.Text.Substring(view.Use.Column - 3, 8));
            vi.Key(Keys.Left);
            await Ex("eval (vi-boundary-visit *saved* 0 1)");
            Assert.Contains("changed", vi.Message);
            Assert.True(vi.Correlating);
            await Ex("eval (vi-boundary-visit (vi-boundary-cursor) 999999 0)");
            Assert.Contains("outside", vi.Message);
            Assert.True(vi.Correlating);
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        }
    }

    public void Dispose() => root.Delete(true);
}
