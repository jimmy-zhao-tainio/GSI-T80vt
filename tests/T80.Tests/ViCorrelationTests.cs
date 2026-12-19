using T80.Correlation;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViCorrelationTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GSI-corr-");
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private readonly string reference, changed;
    private const string Standard = "Begin(input);\nValidate(input);\nSave(input);\n";
    private const string Missing = "Begin(record);\nSave(record);\n";

    public ViCorrelationTests()
    {
        reference = Path.Combine(root.FullName, "Version A.cs");
        changed = Path.Combine(root.FullName, "Version B.cs");
        File.WriteAllText(reference, string.Concat(Enumerable.Repeat(Standard, 16)));
        File.WriteAllText(changed, "// deployed\n\n" + Missing);
        vi = new ViDesk(image, () => { });
        vi.Open(directory: root.FullName);
    }

    private void Feed(string input)
    {
        foreach (char c in input)
            if (c == '\n') vi.Key(Keys.Enter);
            else if (c == '\e') vi.Key(Keys.Escape);
            else vi.Type(c);
    }

    private async Task Run(string ex)
    {
        Feed(":" + ex + "\n");
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        await vi.ScanPending.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task GapOpensTwoAlignedLocationsWithoutLosingAnUnrelatedEditAndReusesBothPanes()
    {
        Feed("iuntouched\e");
        var scratch = vi.Panes.Current;
        await Run(@"corr ""Version A.cs"" | Version B.cs");
        var map = Assert.IsType<CorrelationView>(vi.Matrix);
        Assert.Equal(16, Assert.Single(map.Gaps).Support);
        Feed("n\n");
        Assert.False(vi.Correlating);
        Assert.Equal(3, vi.Panes.All.Count);
        Assert.Equal("untouched", scratch.Document.Text.ToString());
        Assert.True(scratch.Document.Dirty);
        var left = vi.Panes.All[1];
        var right = vi.Panes.All[2];
        Assert.Equal(reference, left.Document.Path);
        Assert.Equal(changed, right.Document.Path);
        Assert.Equal(1, left.Document.Text.LineAt(left.Caret));
        Assert.Equal(3, right.Document.Text.LineAt(right.Caret));
        using var font = new VgaSurface(new Size(870, 540), 1);
        vi.Draw(font, new(8, 8, 848, 512), true);
        Assert.Equal(1 - left.Top, 3 - right.Top);
        await Run("correlate");
        Assert.Same(map, vi.Matrix);
        Feed("\n");
        Assert.Equal(3, vi.Panes.All.Count);
        Assert.Same(right, vi.Panes.Current);
        Assert.True(vi.Dirty);
    }

    [Fact]
    public async Task StaleLocalBufferRefusesAJumpWithoutRevertingIt()
    {
        vi.Open(changed);
        Feed("4GIX\e");
        var source = vi.Panes.Current.Document;
        string original = source.Text.ToString();
        await Run("corr Version A.cs | Version B.cs");
        Feed("n\n");
        Assert.Contains("Source changed", vi.Message);
        Assert.True(vi.Correlating);
        Assert.Single(vi.Panes.All);
        Feed("q");
        Assert.Same(source, vi.Panes.Current.Document);
        Assert.Equal(original, source.Text.ToString());
        Assert.True(vi.Dirty);
    }

    [Fact]
    public async Task BackgroundScanOnlyReturnsOnDemandAndStopForgetsTheMap()
    {
        await Run("corr! .");
        Assert.Null(vi.Matrix);
        Feed("iwords\e");
        await Run("corr");
        Assert.Equal(16, Assert.Single(vi.Matrix!.Gaps).Support);
        Assert.Equal("Validate(input);", vi.Matrix.Column.Text);
        Assert.Equal("Save(record);", vi.Matrix.Row.Text);
        Feed("\e");
        await Run("corrstop");
        File.Delete(reference);
        await Run("corr");
        Assert.Empty(vi.Matrix!.Gaps);
        Feed("q");
        Assert.Equal("words", vi.Panes.Current.Document.Text.ToString());
    }

    [Fact]
    public async Task CancelledOrSupersededWorkNeverReplacesTheNewestView()
    {
        Feed(":corr .\n");
        var initial = vi.ScanPending;
        Feed(":corrstop\n");
        await initial;
        Assert.False(vi.Correlating);
        Feed(":corr Version A.cs\n");
        var former = vi.ScanPending;
        await Run("corr Version B.cs");
        await former;
        Assert.Equal(changed, vi.Matrix!.Column.Path);
        Assert.Equal(2, vi.Matrix.X.Points.Length);
    }

    [Fact]
    public async Task LispUsesLiveWorkerAndLookupTableAndCanSuppressUnsupportedCandidates()
    {
        await Run("lisp (correlate (source-tree \".\") :normalize '(whitespace comments local-identifiers) :compare 'expression-structure)");
        Assert.Null(vi.Message);
        Assert.Equal(Weights.Structure, vi.Matrix!.Recipe.Compare);
        Assert.Single(vi.Matrix.Gaps);
        Feed("q");
        await Run("lisp (correlate \"Version A.cs\" :against \"Version B.cs\" :support 17 :compare (lambda (ts sh cx ns) (* ts sh)))");
        Assert.Null(vi.Message);
        var plan = vi.Matrix!.Recipe;
        Assert.Empty(vi.Matrix.Gaps);
        Assert.Equal(6561, plan.Compare.Table!.Length);
        Assert.Equal(255, plan.Compare.Table[^1]);
        Assert.Equal(64, plan.Compare.Table[((4 * 9 + 4) * 9 + 1) * 9 + 3]);
        Feed("q");
        await Run("lisp (correlate \".\" :compare '(0 0 0 0))");
        Assert.False(vi.Correlating);
        Assert.Contains("positive", vi.Message);
        await Run("lisp (progn (correlate \".\") (error \"failed\"))");
        Assert.False(vi.Correlating);
        Assert.Contains("failed", vi.Message);
        await Run("lisp (correlate \".\" :normalize '(literals) :compare '(1 2 3 4))");
        Assert.Equal(new Normalization(false, false, false, true), vi.Matrix!.Recipe.Normalize);
        Assert.Equal(new Weights(1, 2, 3, 4), vi.Matrix.Recipe.Compare);
    }

    [Fact]
    public async Task ShippedLispRecipesSuppressTheDiagonalAndReportEightWitnessesInBackground()
    {
        await Run("runtime vi-correlator");
        Assert.Null(vi.Message);
        await Run("divergence Version A.cs");
        var view = Assert.IsType<CorrelationView>(vi.Matrix);
        Assert.Equal(12, view.GainDb);
        Assert.Equal(0f, CorrelationRenderer.Score(view.Column.Print, view.Column.Print, view.Recipe.Compare));
        Feed("q");
        await Run("omissions");
        Assert.Null(vi.Matrix);
        await Run("corr");
        Assert.Equal(8, vi.Matrix!.Recipe.Support);
        Assert.Equal(16, Assert.Single(vi.Matrix.Gaps).Support);
        Assert.Equal("Save(record);", vi.Matrix.Row.Text);
    }

    [Fact]
    public async Task MatrixGainAndExcerptLightSettleWithoutChangingTheHit()
    {
        await Run("corr .");
        var view = Assert.IsType<CorrelationView>(vi.Matrix);
        using var font = new VgaSurface(new Size(900, 416), 1);
        void Draw(long time) => view.Draw(font, new(Point.Empty, font.Size), null, time);
        view.Camera.Locate(0, 0);
        Draw(0);
        Assert.False(vi.PlotAnimating);
        view.Key("<Right>");
        Draw(10);
        Assert.True(vi.PlotAnimating);
        Assert.Equal(1, view.Camera.X);
        Draw(130);
        Assert.False(vi.PlotAnimating);
        var hit = view.Column;
        view.Key("[");
        Draw(135);
        Assert.True(vi.PlotAnimating);
        Assert.Equal(-3, view.GainDb);
        Assert.Equal(hit, view.Column);
        Draw(260);
        Assert.False(vi.PlotAnimating);
        view.Key("g");
        Draw(270);
        Assert.True(vi.PlotAnimating);
        Feed("q");
        Assert.False(vi.PlotAnimating);
    }

    [Fact]
    public async Task DisplayGainPreservesSourceSelectionZoomAndGapEvidence()
    {
        await Run("lisp (correlate \".\" :gain 9.5)");
        Feed("n+");
        var view = Assert.IsType<CorrelationView>(vi.Matrix);
        Assert.Equal(9.5, view.GainDb);
        var before = (view.Column, view.Row, view.Camera.Zoom, Assert.Single(view.Gaps));
        Feed("]]");
        Assert.Equal(15.5, view.GainDb);
        Feed(new string(']', 20));
        Assert.Equal(36, view.GainDb);
        Feed(new string('[', 30));
        Assert.Equal(-24, view.GainDb);
        Feed("g");
        Assert.Equal(0, view.GainDb);
        Assert.Equal(before, (view.Column, view.Row, view.Camera.Zoom, Assert.Single(view.Gaps)));
        Feed("]q");
        await Run("corr");
        Assert.Equal(3, vi.Matrix!.GainDb);
    }

    [Fact]
    public async Task PlaybackCannotExecuteKeysInTheHiddenDocument()
    {
        vi.Open(reference);
        await Run("corr .");
        Feed("qqa:corr\nqddq");
        var doc = vi.Panes.Current.Document;
        var before = doc.Text;
        Feed("@a");
        Assert.Contains("macros", vi.Message);
        Assert.False(vi.Correlating);
        Assert.Same(before, doc.Text);
    }

    [Fact]
    public async Task AiSeesTheMapAndCanJumpToAGapWithoutEditingUnderTheOverlay()
    {
        vi.Assistant = async (_, lisp, editor, ct) =>
        {
            string first = await editor("ex", "corr .", ct);
            Assert.Contains("Matrix", first);
            Assert.Contains("1 GAP", first);
            await Assert.ThrowsAsync<IOException>(() => lisp("(vi-insert \"unseen\")", ct));
            Assert.Contains("GAP 1/1", await editor("keys", "n", ct));
            string pair = await editor("keys", "<CR>", ct);
            Assert.Contains("Version A.cs clean line 2/", pair);
            Assert.Contains("Version B.cs clean line 4/", pair);
            return "Done";
        };
        Feed(":ai find the omission\n");
        await vi.AiPending.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(vi.Message);
        Assert.False(vi.Correlating);
        Assert.False(vi.Dirty);
        Assert.Equal(2, vi.Panes.All.Count);
    }

    [Fact]
    public async Task MousePickingAndDoubleClickUseTheCurrentZoomedCoordinates()
    {
        await Run("corr .");
        var matrix = vi.Matrix!;
        using var font = new VgaSurface(new Size(870, 540), 1);
        vi.Draw(font, new(8, 8, 848, 512), true);
        var cursor = new Point(77, 463);
        vi.MatrixMove(cursor);
        var x = matrix.Column;
        var y = matrix.Row;
        Assert.NotEqual(x.Line, y.Line);
        vi.MatrixScroll(cursor, false, -240);
        vi.Draw(font, new(8, 8, 848, 512), true);
        Assert.Equal(x, matrix.Column);
        Assert.Equal(y, matrix.Row);
        vi.Pick(cursor, true);
        Assert.False(vi.Correlating);
        Assert.Equal(2, vi.Panes.All.Count);
        var first = vi.Panes.All[0];
        var second = vi.Panes.All[1];
        Assert.Equal(x.Line, first.Document.Text.LineAt(first.Caret) + 1);
        Assert.Equal(y.Line, second.Document.Text.LineAt(second.Caret) + 1);
    }

    [Fact]
    public void CameraKeepsBothAxesUnderThePointerAndSupportsFractionalWheelPackets()
    {
        var camera = new MatrixCamera(92371, 330);
        camera.Place(new(29, 103, 533, 533));
        Point at = new(115, 543);
        double X() => camera.Left + (at.X - 29 + .5) * camera.StepX;
        double Y() => camera.Top + (at.Y - 103 + .5) * camera.StepY;
        double x = X(), y = Y();
        for (int i = 0; i < 167; i++) camera.Magnify(.017, at);
        Assert.Equal(x, X(), 8);
        Assert.Equal(y, Y(), 8);
        Assert.Equal((int)x, camera.X);
        Assert.Equal((int)y, camera.Y);
        camera.Pan(100000, -100000);
        Assert.Equal(0, camera.Left);
        Assert.Equal(330 - 330 / camera.Zoom, camera.Top);
        camera.Fit();
        Assert.Equal(1, camera.Zoom);
        Assert.Equal(0, camera.Top);
    }

    [Fact]
    public void OverviewIncludesOffCentreFeaturesAndReturnsToExactLines()
    {
        var points = Enumerable.Range(0, 512).Select(i =>
            new SourcePoint("a", i + 1, "", new Fingerprint(1UL << (i % 8 * 8), 3, 0, 0))).ToArray();
        var (x, y) = FeatureScale.Create(points, points, default);
        Assert.Same(x, y);
        Assert.Equal(4, x.At(6).Stride);
        Assert.Equal(0x01010101UL, x.At(6).Values[0].Tokens);
        Assert.Equal(points[5].Print, x.At(1.7).Values[5]);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        root.Delete(true);
    }
}
