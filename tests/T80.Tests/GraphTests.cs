using T80.Lisp;
using Xunit;
using Panel = T80.Lisp.Panel;

namespace T80.Tests;

public sealed class GraphTests
{
    [Fact]
    public async Task SelectionUsesSourceValuesAcrossViewsAndReportsSignedDifferences()
    {
        using var session = new LispSession();
        async Task<Reply> Ask(Request input)
        {
            var reply = await session.Ask(input).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            return reply;
        }
        static string Status(Reply result) => Assert.Single(Assert.Single(result.View!.Children!,
            panel => panel.Kind == "inverse").Lines!);
        static Panel Plot(Reply result) => Assert.Single(result.View!.Children!, p => p.Kind == "scope");

        var start = await Ask(new("eval", """
            (defvar *picked* nil)
            (graph '((2 4 6) (7 1 3)) :x #(0 1 10) :names '("A" "B")
                   :on-select (lambda (&rest args) (setf *picked* args)))
            """));
        Task<Reply> Key(string key, int x = 0, int y = 0, string part = "") =>
            Ask(new("event", Handle: start.Handle, Key: key, X: x, Y: y, Part: part));
        Assert.Contains("A   X 1   Y 4", Status(start));
        Assert.Null(Plot(start).Pixels);
        Assert.Contains(Plot(start).Labels!, l => l.Text == "10");
        Assert.Equal(Status(start), Status(await Key("CLICK", 1148, 552, "other")));
        await Key("P");
        var next = await Key("DOWN");
        Assert.Contains("B   X 1   Y 1   dX 0   dY -3", Status(next));
        Assert.Same(Plot(start).Layers![0].Commands, Plot(next).Layers![0].Commands);
        var waterfall = await Key("SPACE");
        Assert.StartsWith(" WATERFALL", Status(waterfall));
        Assert.Contains("B   X 1   Y 1   dX 0   dY -3", Status(waterfall));
        Assert.Contains("B   X 10   Y 3   dX 9   dY -1", Status(await Key("CLICK", 1148, 555, "graph")));
        Assert.DoesNotContain("dY", Status(await Key("P")));
        Assert.Contains("(1 2 10 3)", (await Ask(new("eval", "*picked*"))).Value);

        var dots = await Ask(new("eval", "(graph '((0 2) (1 3)) :x '((0 1) (1 0)) :view :scatter)"));
        var hit = await Ask(new("event", Handle: dots.Handle, Key: "CLICK", Part: "graph", X: 88, Y: 22));
        Assert.Contains("2/2   graph   X 0   Y 3", Status(hit));
        var alone = await Ask(new("event", Handle: dots.Handle, Key: "SPACE"));
        Assert.Equal(Status(hit), Status(alone));
        Assert.True(Plot(alone).Layers!.Length < Plot(hit).Layers!.Length);
        Assert.Contains("PATH", Status(await Ask(new("eval", "(graph #(1 2 3) :x #(2 1 2) :view :path)"))));
        Assert.Contains("Y 0", Status(await Ask(new("eval", "(graph '(0 0 0))"))));
        foreach (var expr in new[] { "(graph '())", "(graph '((0 1) (0)))", "(graph '(1 2) :x '(1 1))",
                     "(graph '(1 2) :sample 2)", "(scope (layer (scope-label 1 2 3)))" })
            Assert.NotNull((await session.Ask(new("eval", expr))).Error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LabelsKeepNativeGlyphsAndTheFirstLabelWinsCollisions(int scale)
    {
        using var view = new InstrumentView();
        using var surface = new VgaSurface(new Size(400 * scale, 216 * scale), scale);
        var panel = new Panel("stack", Children: [
            new("scope", Width: 800, Height: 400, Layers: [],
                Labels: [new(400, 200, "M", 1, 255), new(400, 200, " ", 1, 255)]),
            new("inverse", ["X"])]);
        view.Draw(surface, new Rectangle(Point.Empty, surface.Size), panel);
        using var bitmap = new Bitmap(surface.Size.Width, surface.Size.Height);
        using (var g = Graphics.FromImage(bitmap)) surface.Present(g);
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(300 * scale, 206 * scale).ToArgb());
        using var expected = new VgaSurface(new Size(8 * scale, 16 * scale), scale);
        expected.Print("M", 0, 0, 8 * scale, VgaSurface.White);
        using var glyph = new Bitmap(8 * scale, 16 * scale);
        using (var g = Graphics.FromImage(glyph)) expected.Present(g);
        // Thirteen whole rows, one inverted. The plot is centred in 192 pixels.
        for (int x = 0; x < glyph.Width; x++)
        for (int y = 0; y < glyph.Height; y++)
            Assert.Equal(glyph.GetPixel(x, y).ToArgb(), bitmap.GetPixel(196 * scale + x, 88 * scale + y).ToArgb());
    }
}
