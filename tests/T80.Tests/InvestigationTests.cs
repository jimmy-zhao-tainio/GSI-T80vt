using System.Text.Json.Nodes;
using T80.Correlation;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class InvestigationTests : IDisposable
{
    private readonly DirectoryInfo tree = Directory.CreateTempSubdirectory("sc001-");
    private readonly LispSession image = new();
    private readonly ViDesk vi;

    public InvestigationTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open(directory: tree.FullName);
    }

    private async Task<string> Ex(string command)
    {
        foreach (char c in ":" + command) vi.Type(c);
        vi.Key(Keys.Enter);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        return vi.Message ?? "";
    }

    private async Task<string> Search(string source)
    {
        string id = (await Ex("lisp " + source)).Trim('"');
        Assert.Matches("^S[A-F0-9]+$", id);
        return id;
    }

    private JsonNode Query(string command) => JsonNode.Parse(vi.SearchCommand(command))!;

    private async Task<JsonNode> Page(string id)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var page = Query("page " + id);
            if ((string?)page["state"] != "running")
            {
                Assert.Equal("complete", (string?)page["state"]);
                Assert.Equal("exact", (string?)page["coverage"]);
                Assert.Equal((long)page["total"]!, (long)page["visited"]!);
                Assert.False((bool)page["provisional"]!);
                return page;
            }
            Assert.True((bool)page["provisional"]!);
            await Task.Delay(10, limit.Token);
        }
    }

    [Fact]
    public async Task TheScorerOrdersFamiliesBeforeTheLimitAndPinsTheirEvidence()
    {
        var x = tree.CreateSubdirectory("x");
        var y = tree.CreateSubdirectory("y");
        void Source(DirectoryInfo dir, string file, string text) => File.WriteAllText(Path.Combine(dir.FullName, file + ".cs"), text);
        Source(x, "a", "Alpha(packet);");
        Source(x, "b", "ready = false;");
        Source(y, "a", "Alpha(packet);");
        Source(y, "b", "valid = false;");
        Source(y, "c", "Alpha(packet);");
        Source(y, "d", "Alpha(packet);");
        const string define = "lisp (defun prefer (tokens shape context names) (declare (ignore context)) " +
            "(if (and (= tokens 1) (= shape 1)) (if (= names 1) HIGH LOW) 0))";
        const string run = "(corr-search \"x\" :against \"y\" :count 2 :minimum 0.75d0 :compare #'prefer)";
        await Ex(define.Replace("HIGH", "1").Replace("LOW", "0.875d0"));
        string first = await Search(run);
        await Ex(define.Replace("HIGH", "0.875d0").Replace("LOW", "1"));
        string second = await Search(run);
        var page = await Page(first);
        Assert.Equal(8, (int)page["total"]!);
        Assert.DoesNotContain("Alpha(packet)", page.ToJsonString());
        var ranked = page["families"]!.AsArray();
        Assert.Equal(2, ranked.Count);
        Assert.Equal(3, (int)ranked[0]!["members"]!);
        Assert.Equal(1, (int)ranked[1]!["members"]!);
        Assert.Equal(1, (double)ranked[0]!["score"]!);
        Assert.Equal(223 / 255f, (float)ranked[1]!["score"]!);
        var reversed = (await Page(second))["families"]!.AsArray();
        Assert.Equal(1, (int)reversed[0]!["members"]!);
        Assert.Equal(3, (int)reversed[1]!["members"]!);
        Assert.EndsWith("b.cs", (string?)reversed[0]!["x"]!["path"]);
        Assert.EndsWith("b.cs", (string?)reversed[0]!["y"]!["path"]);
        string a = (string)ranked[0]!["ref"]!, b = (string)ranked[1]!["ref"]!;
        string member = (string)ranked[0]!["representative"]!;
        Assert.Equal("3", await Ex($"lisp (length (getf (corr-members \"{a}\") :members))"));
        Assert.Equal("3", await Ex($"lisp (getf (corr-inspect \"{member}\") :members)"));
        await Ex($"lisp (corr-dismiss \"{member}\")");
        var promoted = Query("page " + first + " 0 1")["families"]![0]!;
        Assert.Equal(a, (string?)promoted["ref"]);
        Assert.NotEqual(member, (string?)promoted["representative"]);
        Assert.Equal(2, (int)promoted["active"]!);
        Query("dismiss " + a);
        Assert.Equal(b, (string?)Query("page " + first + " 0 1")["families"]![0]!["ref"]);
        Assert.Equal("a.cs", Path.GetFileName((string?)Query("inspect " + member)["y"]!["path"]));
        Query("undo " + a);
        Assert.Equal(2, (int)Query("page " + first)["families"]![0]!["active"]!);
        await Ex($"lisp (corr-undo \"{member}\")");
        Assert.Equal(member, (string?)Query("page " + first)["families"]![0]!["representative"]);
        Assert.Null(vi.Matrix);
        Assert.Single(vi.Panes.All);

        string concrete = (string)Query("members " + a + " 2 1")["members"]![0]!["ref"]!;
        await Ex("corrvisit " + concrete);
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.EndsWith("d.cs", vi.Panes.Current.Document.Path);
        await Ex("corr");
        Assert.Equal(1f, CorrelationRenderer.Score(vi.Matrix!.Column.Print, vi.Matrix.Row.Print, vi.Matrix.Recipe.Compare));
        Assert.EndsWith("d.cs", vi.Matrix.Row.Path);
        vi.Type('q');
        Source(y, "d", "Replaced(packet);");
        Assert.Contains("Source changed", await Ex($"lisp (corr-visit \"{concrete}\")"));
        Assert.Equal("Alpha(packet);", (string?)Query("inspect " + concrete)["y"]!["excerpt"]![0]!["text"]);
    }

    [Fact]
    public async Task ScoringIsIndependentOfOmissionsGainAndDisplay()
    {
        var before = tree.CreateSubdirectory("before");
        for (int i = 0; i < 16; i++)
            File.WriteAllText(Path.Combine(before.FullName, $"{i:D2}.cs"), "Decode(packet);\nBegin(packet);\nValidate(packet);\nCommit(packet);\nEnd(packet);");
        File.WriteAllText(Path.Combine(tree.FullName, "after.cs"), "Decode(packet);\nBegin(packet);\nCommit(packet);\nEnd(packet);");
        const string zero = "(lambda (a b c d) (declare (ignore a b c d)) 0)";
        const string start = "(corr-search \"before\" :against \"after.cs\" :minimum 0.1d0 :compare ";
        var omitted = await Page(await Search(start + zero + ")"));
        Assert.Equal(1, (int)omitted["gaps"]!);
        Assert.Empty(omitted["families"]!.AsArray());
        await Ex("corr before | after.cs");
        await vi.ScanPending;
        Assert.Equal(16, Assert.Single(vi.Matrix!.Gaps).Support);
        vi.Type('q');
        File.WriteAllText(Path.Combine(tree.FullName, "after.cs"),
            "Decode(packet);\nBegin(packet);\nRecord(packet, false);\nCommit(packet);\nEnd(packet);");
        var substituted = await Page(await Search(start + zero + ")"));
        Assert.Equal(0, (int)substituted["gaps"]!);
        Assert.Empty(substituted["families"]!.AsArray());

        await Ex("runtime vi-correlator");
        string? reference = null;
        foreach (int gain in new[] { -24, 36 })
        {
            var id = await Search(start + $"#'context-disagreement :gain {gain})");
            var page = await Page(id);
            var family = page["families"]![0]!;
            Assert.Equal(16, (int)family["members"]!);
            var item = (string)family["representative"]!;
            var evidence = Query("inspect " + item);
            Assert.Equal(3, (int)evidence["x"]!["line"]!);
            Assert.Equal(3, (int)evidence["y"]!["line"]!);
            string canonical = evidence.ToJsonString().Replace(id, "S");
            reference ??= canonical;
            Assert.Equal(reference, canonical);
            await Ex($"lisp (corr-visit \"{item}\")");
            await Ex("corr");
            Assert.Equal(gain, vi.Matrix!.GainDb);
            var crosshair = (vi.Matrix.Camera.X, vi.Matrix.Camera.Y);
            vi.Key(Keys.Tab);
            vi.Type(gain < 0 ? ']' : '[');
            Assert.Equal(canonical, Query("inspect " + item).ToJsonString().Replace(id, "S"));
            Assert.Equal(crosshair, (vi.Matrix.Camera.X, vi.Matrix.Camera.Y));
            vi.Type('q');
        }
    }

    [Fact]
    public async Task ExcerptLimitsDoNotTruncateTheSourceForAVisit()
    {
        string line = new string('a', 1023) + "\U0001F600.tail()";
        File.WriteAllText(Path.Combine(tree.FullName, "long.cs"), line + "\n" + line);
        string id = await Search("(corr-search \".\" :minimum 0)");
        string member = (string)(await Page(id))["families"]![0]!["representative"]!;
        var first = Query("inspect " + member)["x"]!["excerpt"]![0]!;
        Assert.True((bool)first["truncated"]!);
        Assert.Equal(1023, ((string)first["text"]!).Length);
        Assert.Equal(line.Length, (int)first["length"]!);
        await Ex("corrvisit " + member);
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.Equal(line.Length, vi.Panes.Current.Document.Text.End(0));
    }

    [Fact]
    public async Task DenseSearchReportsTheVisitedSampleAndSkippedSource()
    {
        File.WriteAllText(Path.Combine(tree.FullName, "dense.cs"), string.Concat(Enumerable.Repeat("Scan(item);\n", 1500)));
        File.WriteAllText(Path.Combine(tree.FullName, "binary.cs"), "\0");
        string id = await Search("(corr-search \".\" :minimum 0 :count 2)");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        JsonNode page;
        while ((string?)(page = Query("page " + id))["state"] == "running")
            await Task.Delay(10, limit.Token);
        Assert.Equal("complete", (string?)page["state"]);
        Assert.Equal("sample", (string?)page["coverage"]);
        Assert.Equal(1500L * 1499 / 2, (long)page["total"]!);
        Assert.Equal(1_048_576, (int)page["visited"]!);
        Assert.Equal(1_048_576, (int)page["matched"]!);
        Assert.Contains("Match limit", (string?)page["omission"]);
        Assert.Equal(1, (int)page["skipped"]!);
        Assert.EndsWith("binary.cs", (string?)page["skipped-inputs"]![0]!["path"]);
        Assert.Equal(2, page["families"]!.AsArray().Count);
        Assert.Throws<IOException>(() => Query("page " + id + " 0 2147483647"));
    }

    [Fact]
    public async Task CancellationAndReleaseAreDistinctFromACompletedEmptySearch()
    {
        File.WriteAllText(Path.Combine(tree.FullName, "big.cs"), string.Concat(Enumerable.Repeat("Scan(item);\n", 60000)));
        File.WriteAllText(Path.Combine(tree.FullName, "one.cs"), "Single(item);\n");
        string id = await Search("(corr-search \"big.cs\" :minimum 1)");
        Assert.Equal("cancelled", (string?)Query("cancel " + id)["state"]);
        Assert.Equal("cancelled", (string?)Query("page " + id)["state"]);
        Assert.Equal("expired", (string?)Query("release " + id)["state"]);
        Assert.Equal("expired", (string?)Query("status " + id)["state"]);
        var empty = await Page(await Search("(corr-search \"one.cs\")"));
        Assert.Empty(empty["families"]!.AsArray());
        Assert.Equal(0, (int)empty["total"]!);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        tree.Delete(true);
    }
}
