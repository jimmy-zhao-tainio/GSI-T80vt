using T80.Lisp;
using Xunit;
using Panel = T80.Lisp.Panel;

namespace T80.Tests;

public sealed class InstrumentViewTests
{
    private static Panel Plot(string name, int width, int height) =>
        new("plot", Width: width, Height: height,
            Pixels: Enumerable.Repeat((byte)255, width * height).ToArray(), Name: name);

    [Fact]
    public void ATextInstrumentRequestsTheNaturalBoxHeightUntilItContainsAPlot()
    {
        var view = new InstrumentView();
        var text = new Panel("stack", Children: [
            new("dim", ["a"]),
            new("row", Children: [new("text", ["b", "c"]), new("text", ["d"])])
        ]);
        Assert.Equal(3, view.PreferredRows(text));
        Assert.Null(view.PreferredRows(new Panel("row", Children: [text, Plot("p", 8, 8)])));
        Assert.Equal(3, view.PreferredRows(text));
    }

    private static Bitmap Capture(VgaSurface surface)
    {
        var bitmap = new Bitmap(surface.Size.Width, surface.Size.Height);
        using var graphics = Graphics.FromImage(bitmap);
        surface.Present(graphics);
        return bitmap;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TextAndDimKeepTheirRowsAroundTwoEquallySizedPlots(int scale)
    {
        var root = new Panel("stack", Children: [
            new("text", ["█", "██"], Name: "header"),
            new("row", Children: [Plot("left", 4, 4), Plot("right", 4, 4)]),
            new("dim", ["█"], Name: "footer")
        ]);
        var area = new Rectangle(9, 5, 136 * scale, 112 * scale);
        using var surface = new VgaSurface(new Size(area.Right, area.Bottom), scale);
        var view = new InstrumentView();
        view.Draw(surface, area, root);
        Point At(int x, int y) => new(9 + x * scale, 5 + y * scale);

        Assert.Equal(("header", 1, 1), view.Hit(At(8, 16)));
        Assert.Equal(("left", 3, 3), view.Hit(At(63, 95)));
        Assert.Equal(("", 0, 0), view.Hit(At(64, 32)));
        Assert.Equal(("right", 0, 0), view.Hit(At(72, 32)));
        Assert.Equal(("right", 3, 3), view.Hit(At(135, 95)));
        Assert.Equal(("footer", 0, 0), view.Hit(At(0, 96)));

        using var image = Capture(surface);
        int Ink(int x, int y) => image.GetPixel(At(x, y).X, At(x, y).Y).ToArgb();
        Assert.Equal(VgaSurface.White, Ink(3, 7));
        Assert.Equal(VgaSurface.Dim, Ink(3, 103));
        Assert.Equal(VgaSurface.Black, Ink(71, 45));
        Assert.Equal(VgaSurface.White, Ink(72, 45));
    }

    [Fact]
    public void InternalGuttersStayInsideEachRowsEqualShare()
    {
        var root = new Panel("row", Children: [
            new("row", Children: [
                new("text", ["a"], Name: "a"), new("text", ["b"], Name: "b")]),
            new("text", ["c"], Name: "c")
        ]);
        var view = new InstrumentView();
        using var surface = new VgaSurface(new Size(120, 16), 1);
        view.Draw(surface, new Rectangle(Point.Empty, surface.Size), root);
        // Fifteen columns split into seven + gutter + seven. The left seven
        // split again, so the two gutters occupy columns three and seven.
        Assert.Equal(("a", 2, 0), view.Hit(new(23, 0)));
        Assert.Equal(("", 0, 0), view.Hit(new(24, 0)));
        Assert.Equal(("b", 2, 0), view.Hit(new(55, 0)));
        Assert.Equal(("", 0, 0), view.Hit(new(56, 0)));
        Assert.Equal(("c", 6, 0), view.Hit(new(119, 0)));
    }

    [Fact]
    public void NestedFlexibleBranchesShareSpareRowsAndExcludeLetterboxingFromHits()
    {
        var root = new Panel("stack", Children: [
            new("stack", Children: [new("text", ["x"]), Plot("wide", 16, 4)]),
            Plot("square", 4, 4)
        ]);
        var view = new InstrumentView();
        using var surface = new VgaSurface(new Size(64, 144), 1);
        view.Draw(surface, new Rectangle(Point.Empty, surface.Size), root);
        // One text row, then two 64 x 64 slots. The wide image is 64 x 16.
        Assert.Equal(("", 0, 0), view.Hit(new(5, 39)));
        Assert.Equal(("wide", 0, 0), view.Hit(new(0, 40)));
        Assert.Equal(("wide", 15, 3), view.Hit(new(63, 55)));
        Assert.Equal(("", 0, 0), view.Hit(new(63, 56)));
        Assert.Equal(("square", 0, 0), view.Hit(new(0, 80)));
        Assert.Equal(("square", 3, 3), view.Hit(new(63, 143)));
    }

    [Fact]
    public void ScrollAndResizeUseOnlyTheLastDrawAndPreserveUnclippedSourceCoordinates()
    {
        using var surface = new VgaSurface(new Size(80, 80), 1);
        var view = new InstrumentView();
        var plot = Plot("scope", 16, 16);
        view.Draw(surface, new Rectangle(-16, -32, 64, 64), plot);
        Assert.Equal(("scope", 4, 8), view.Hit(Point.Empty));
        Assert.Equal(("", 0, 0), view.Hit(new(-1, -1)));
        view.Draw(surface, new Rectangle(8, 8, 64, 64), plot);
        Assert.Equal(("", 0, 0), view.Hit(Point.Empty));
        Assert.Equal(("scope", 4, 4), view.Hit(new(24, 24)));
        view.Draw(surface, new Rectangle(8, 8, 64, 32), plot);
        Assert.Equal(("scope", 0, 8), view.Hit(new(24, 24)));
        Assert.Equal(("", 0, 0), view.Hit(new(23, 24)));

        view.Draw(surface, new Rectangle(0, 0, 7, 15), plot);
        Assert.Equal(("", 0, 0), view.Hit(new(24, 24)));
        view.Draw(surface, Rectangle.Empty, plot);
        Assert.Equal(("", 0, 0), view.Hit(Point.Empty));
    }

    [Fact]
    public void OverflowingChildrenClipToWholeCellsInsideTheAssignedArea()
    {
        var root = new Panel("stack", Children: [
            new("row", Children: [new("text", ["██", "██"], Name: "first"), Plot("second", 1, 1)]),
            new("text", ["█"])
        ]);
        using var surface = new VgaSurface(new Size(40, 64), 1);
        var view = new InstrumentView();
        var area = new Rectangle(5, 7, 13, 25);
        surface.Fill(new Rectangle(Point.Empty, surface.Size), Color.Red.ToArgb());
        view.Draw(surface, area, root);
        Assert.Equal(("first", 0, 0), view.Hit(new(12, 22)));
        Assert.Equal(("", 0, 0), view.Hit(new(13, 22)));
        Assert.Equal(("", 0, 0), view.Hit(new(12, 23)));
        using var image = Capture(surface);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            Assert.Equal(!area.Contains(x, y), image.GetPixel(x, y).ToArgb() == Color.Red.ToArgb());
    }

    [Fact]
    public void MonoPreservesTheBrightestPixelInEachDownsampledFootprint()
    {
        using var surface = new VgaSurface(new Size(2, 2), 1);
        surface.Mono(new Rectangle(0, 0, 2, 2), [
             9, 0, 0,    0, 0, 0,
             0, 0, 255,  0, 0, 0,
             0, 0, 0,    9, 20, 2,
             0, 71, 0,   0, 0, 159
        ], 6, 4);
        using var image = Capture(surface);
        Assert.Equal(VgaSurface.White, image.GetPixel(0, 0).ToArgb());
        Assert.Equal(VgaSurface.Black, image.GetPixel(1, 0).ToArgb());
        Assert.Equal(Color.FromArgb(71, 71, 71).ToArgb(), image.GetPixel(0, 1).ToArgb());
        Assert.Equal(Color.FromArgb(159, 159, 159).ToArgb(), image.GetPixel(1, 1).ToArgb());
    }
}
