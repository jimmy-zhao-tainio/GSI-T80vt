using T80.Lisp;
using Xunit;
using Panel = T80.Lisp.Panel;

namespace T80.Tests;

public sealed class BiChartTests
{
    private static string Sample(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", name + ".lisp"));

    private static async Task<Reply> Ask(LispSession image, Request input)
    {
        var reply = await image.Ask(input).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Null(reply.Error);
        return reply;
    }

    private static IEnumerable<Panel> Flatten(Panel panel) =>
        new[] { panel }.Concat((panel.Children ?? []).SelectMany(Flatten));

    [Fact]
    public async Task GalleryCyclesThroughEveryVectorChartAndPreservesSelection()
    {
        using var image = new LispSession();
        var page = await Ask(image, new("eval", Sample("vi-bi")));
        Task<Reply> Key(string key) => Ask(image, new("event", Handle: page.Handle, Key: key));
        var names = new HashSet<string>();
        var status = (Reply r) => r.View!.Children![1].Lines![0];
        for (int i = 0; i < 36; i++)
        {
            var plot = page.View!.Children![0];
            Assert.Equal("scope", plot.Kind);
            Assert.Null(plot.Pixels);
            Assert.True(plot.Fills?.Length > 0 || plot.Layers!.Any(l => l.Commands.Length > 0));
            Assert.True(names.Add(status(page).TrimStart().Split(' ')[0]));
            Assert.Equal("inverse", page.View.Children[1].Kind);
            if (i == 0) Assert.Contains("4/8   Lookup", status(await Key("RIGHT")));
            page = await Key("PAGEDOWN");
        }
        Assert.Contains("STREAM   4/8   Lookup", status(page));
        Assert.Contains("1/36", status(await Key("SPACE")));
        Assert.Contains("36/36", status(await Key("END")));
        Assert.Contains("CANDLESTICK", status(await Key("SPACE")));
        var translucent = await Ask(image, new("eval", "(bi :bar '((:value 1)) :alpha .5)"));
        Assert.Equal(.5f, Assert.Single(translucent.View!.Children![0].Fills!).Alpha);
        var plain = await Ask(image, new("eval", "(scope (scope-fill '(0 2 #C(2 2))))"));
        Assert.Null(Assert.Single(plain.View!.Fills!).Alpha);
        var sector = await Ask(image, new("eval", "(bi :pie '((:value 1) (:value 3)))"));
        var hit = await Ask(image, new("event", Handle: sector.Handle, Key: "CLICK", Part: "bi", X: 230, Y: 340));
        Assert.Contains("75.0%", status(hit));
        var box = await Ask(image, new("eval", "(bi :box-plot '((:values (9 1 4 3 8))))"));
        Assert.Contains("MIN 1   Q1 3   MED 4   Q3 8   MAX 9", status(box));
        foreach (var bad in new[] {
            "(scope (scope-fill '(0 2 #C(2 2)) 128 1.1))",
            "(bi :ribbon '((:values (0 -1))))", "(bi :pie '((:value 0)))",
            "(bi :bar '((:id 1 :value 4) (:id 1 :value 6)))",
            "(bi :candlestick '((:open 4 :close 6 :high 5 :low 2)))",
            "(bi :line '((:values (1 2)) (:values (1 2 3))))" })
            Assert.NotNull((await image.Ask(new("eval", bad))).Error);
    }

    [Fact]
    public async Task ProfileShadingTracksSelectionAndOpeningValues()
    {
        using var image = new LispSession();
        const string rows = "'((:values (2 4 2 4)) (:values (4 2 4 2)))";
        var chart = await Ask(image, new("eval", $"(bi :radar {rows})"));
        static ScopeFill Selected(Reply reply) => reply.View!.Children![0].Fills!.MaxBy(f => f.Alpha)!;
        var first = Selected(chart);
        Assert.Equal(180f, first.Vertices[1], 3);
        var second = Selected(await Ask(image, new("event", Handle: chart.Handle, Key: "RIGHT")));
        Assert.Equal(60f, second.Vertices[1], 3);
        var half = await Ask(image, new("eval", $"(bi :radar {rows} :alpha .5)"));
        Assert.Equal(first.Alpha / 2, Selected(half).Alpha);
        var lines = await Ask(image, new("eval", $"(bi :radar {rows} :alpha 0)"));
        Assert.Null(lines.View!.Children![0].Fills);
        var grid = await Ask(image, new("eval", "(bi :small-multiples '((:values (2 -1 4 3))))"));
        var area = grid.View!.Children![0].Fills!.Single(f => f.Vertices.Length == 10).Vertices;
        Assert.Equal(area[1], area[^1]);
        Assert.Equal(area[^4], area[^2]);
        Assert.True(area[3] > area[1] && area[5] < area[1]);
    }

    [Fact]
    public async Task DashboardRoutesClicksAndKeysOnceAndLinksByIdentifierAcrossSortOrders()
    {
        using var image = new LispSession();
        var dashboard = await Ask(image, new("eval", Sample("dashboard")));
        Task<Reply> Key(string key, string part = "") => Ask(image,
            new("event", Handle: dashboard.Handle, Key: key, Part: part, X: 300, Y: 80));
        static void Check(Reply r, string active, string region)
        {
            var bars = Flatten(r.View!).Where(p => p.Kind is "dim" or "inverse").ToArray();
            Assert.Equal(4, bars.Length);
            Assert.Contains(active, Assert.Single(bars, p => p.Kind == "inverse").Lines![0]);
            Assert.All(bars, p => Assert.Contains(region, p.Lines![0]));
        }
        Check(dashboard, "LINE   4/5", "West");
        Check(await Key("PAGEDOWN"), "BULLET   3/5", "West");
        Check(await Key("RIGHT"), "BULLET   4/5", "Central");
        Check(await Key("CLICK", "months"), "HEATMAP   1/5", "North");
        Check(await Key("LEFT"), "HEATMAP   5/5", "Central");
        Check(await Key("PAGEUP"), "STREAM   5/5", "Central");
        var sorted = await Key("HOME");
        Check(sorted, "STREAM   1/5", "North");
        Assert.All(Flatten(sorted.View!).Where(p => p.Kind == "scope"), p => Assert.Null(p.Pixels));
    }

    [Fact]
    public void SharedSlopingEdgesHaveNoSeamAndThinFillsRetainCoverage()
    {
        byte[] pixels = new byte[6];
        ScopePolygons.Paint([
            new([0, 0, 2, 0, 0, 2], 1),
            new([2, 0, 2, 2, 0, 2], 1),
            new([0, 2, 2, 2, 2, 2.0625f, 0, 2.0625f], 1)
        ], 2, 3, 1, 1, pixels);
        Assert.Equal(new byte[] { 255, 255, 255, 255, 16, 16 }, pixels);
    }

    [Fact]
    public void TranslucentFillsBlendInOrderAndKeepVectorStrokesVisible()
    {
        byte[] pixels = [0, 0, 0, 213];
        ScopePolygons.Paint([
            new([0, 0, 4, 0, 4, 1, 0, 1], 1, .5f),
            new([1, 0, 4, 0, 4, 1, 1, 1], 1, .5f),
            new([2, 0, 4, 0, 4, 1, 2, 1], 0, .5f)
        ], 4, 1, 1, 1, pixels);
        Assert.Equal(new byte[] { 128, 191, 96, 213 }, pixels);
    }

    [Fact]
    public void FillsClipIntegrateFractionalCoverageAndRespectConcavityAtBothScales()
    {
        var scene = new Panel("scope", Width: 8, Height: 6, Layers: [], Fills: [
            new([-1, 0, 3.5f, 0, 3.5f, 2, 1, 2, 1, 5, -1, 5], 1),
            new([2, 1, 9, 1, 9, 4, 2, 4], .25f)]);
        using var renderer = new ScopeRenderer(software: true);
        var a = renderer.Render(scene, new Size(8, 6), 0);
        Assert.Equal(255, a[8 + 2]);
        Assert.Equal(128, a[3]);
        Assert.Equal(0, a[3 * 8 + 1]);
        Assert.Equal(64, a[3 * 8 + 7]);
        var b = renderer.Render(scene, new Size(16, 12), 0);
        Assert.Equal(255, b[6]);
        Assert.Equal(0, b[7]);
    }
}
