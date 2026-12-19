using System.IO.Compression;
using System.Text;
using T80.Analysis;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class BoundaryViewTests
{
    private static BoundaryView Sample(int length, params int[] edits)
    {
        const string text = "P.Read(0)";
        var at = new SourceLocation("Caller.cs", "blob", 1, 3, text, 1);
        var site = new BoundarySite(at, "M:C.Test", text, "member", "M:P.Read(System.Int32)", "Provider", [at], null);
        string Id(int i) => i.ToString("x40");
        var columns = Enumerable.Range(1, length).Select(i =>
            new BoundaryColumn(Id(i), Id(i - 1), "2026-12-19", "", true, true, 0)).ToArray();
        using var buffer = new MemoryStream();
        using (var zip = new BrotliStream(buffer, CompressionLevel.Fastest, true)) zip.Write(Encoding.UTF8.GetBytes(text));
        var cells = Enumerable.Range(1, length).Select(i =>
            new BoundaryCell(edits.Contains(i), [new(edits.Contains(i) ? "changed" : "retained", 0, 0, true)])).ToArray();
        return new(new(new("boundary", Id(length), "P.cs", "fixture", length, length, 0, 0, false, false,
            columns, [new(at.Path, "Client", cells)], [site], []), new() { ["blob"] = buffer.ToArray() }));
    }

    [Fact]
    public void SameCountsLeaveDifferentTracesAndEachCommitRemainsReachable()
    {
        using var font = new VgaSurface(new Size(900, 496), 1);
        using var image = new Bitmap(900, 496);
        using var g = Graphics.FromImage(image);
        int Ink(BoundaryView view, int column)
        {
            font.Clear();
            view.Draw(font, new(Point.Empty, font.Size), null);
            font.Present(g);
            var p = view.Plot;
            return image.GetPixel(p.X + (int)((column - .5) * p.Width / 12), p.Y + p.Height / 4).R;
        }
        var burst = Sample(12, 1, 2, 3);
        var repeated = Sample(12, 1, 6, 11);
        Assert.True(Ink(burst, 2) > Ink(repeated, 2));
        Assert.True(Ink(repeated, 6) > Ink(burst, 6));
        repeated.Key("n");
        Assert.Equal(1.ToString("x40"), repeated.Revision);
        repeated.Key("n");
        Assert.Equal(6.ToString("x40"), repeated.Revision);
        repeated.Key("<Right>");
        Assert.Equal(7.ToString("x40"), repeated.Revision);
        repeated.Key("N");
        Assert.Equal(6.ToString("x40"), repeated.Revision);
        repeated.Key("<Left>");
        repeated.Key("]");
        repeated.Key("+");
        repeated.Draw(font, new(0, 0, 96, 80), null);
        Assert.Equal(5.ToString("x40"), repeated.Revision);
    }

    [Fact]
    public void FieldShowsContinuityWhileSpectrumSeparatesLocationsWithinOneLane()
    {
        var a = new SourceLocation("Caller.cs", "blob", 10, 1, "Read()", 100);
        var b = a with { Line = 90 };
        BoundarySite Site(SourceLocation use) => new(use, "M:C.Test", "Read()", "member", "M:P.Read", "P", [a], null);
        string Id(int n) => n.ToString("x40");
        var columns = Enumerable.Range(1, 5).Select(i =>
            new BoundaryColumn(Id(i), Id(i - 1), "2026-12-19", "", true, true, 0)).ToArray();
        BoundaryCell[] cells = [
            new(true, [new("added", null, 0, false)]),
            new(false, [new("retained", 0, 0, false), new("retained", 1, 1, false)]),
            new(true, [new("removed", 0, null, false)]),
            new(false, [new("unknown", null, 0, false)]),
            new(false, [])
        ];
        using var buffer = new MemoryStream();
        using (var zip = new BrotliStream(buffer, CompressionLevel.Fastest, true))
            zip.Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Read()\n", 100))));
        var view = new BoundaryView(new(new("boundary", Id(5), "P.cs", "fixture", 5, 5, 0, 0, false, false,
            columns, [new("Caller.cs", "Client", cells)], [Site(a), Site(b)], []), new() { ["blob"] = buffer.ToArray() }));
        using var font = new VgaSurface(new Size(1000, 480), 1);
        using var image = new Bitmap(1000, 480);
        using var g = Graphics.FromImage(image);
        void Draw()
        {
            font.Clear();
            view.Draw(font, new(Point.Empty, font.Size), null, 0);
            font.Present(g);
        }
        Draw();
        // Five 100-pixel commits. The first of two lanes carries the uses.
        int y = view.Plot.Top + view.Plot.Height / 4;
        int Ink(int x) => image.GetPixel(x, y).R;
        Assert.True(Ink(113) > Ink(150) && Ink(185) > Ink(150));
        Assert.InRange(Ink(150), 1, 10);
        view.Move(new(185, y));
        Assert.Equal(b, view.Use);
        view.Key("f");
        Draw();
        Assert.Equal(0, Ink(25));
        Assert.True(Ink(75) > 0);
        Assert.True(Ink(125) > 0 && Ink(125) == Ink(175));
        Assert.True(Ink(225) > 0);
        Assert.Equal(0, Ink(275));
        Assert.Equal(0, Ink(325));
        Assert.True(Ink(350) > 0);
        Assert.Equal(0, Ink(375));
        Assert.Equal(0, Ink(450));
        view.Move(new(113, y));
        Assert.Equal(b, view.Use);
        view.Key("s");
        Draw();
        Assert.Equal(b, view.Use);
        Assert.InRange(Ink(150), 1, 10);
        view.Move(new(113, y));
        Assert.Equal(a, view.Use);
        view.Key("]");
        view.Key("+");
        var exposure = view.Describe()["SPECTRUM".Length..];
        view.Key("f");
        Assert.Equal("FIELD" + exposure, view.Describe());
        view.Key("s");
        Assert.Equal("SPECTRUM" + exposure, view.Describe());
    }

    [Fact]
    public void UnknownHistoryNeverJumpsToTheWorkingTree()
    {
        var empty = new BoundaryView(new(new("boundary", new string('a', 40), "Missing.cs", "fixture",
            4, 1, 1, 0, false, false, [], [], [], ["no usable parent"]), []));
        using var font = new VgaSurface(new Size(224, 112), 1);
        empty.Draw(font, new(Point.Empty, font.Size), null);
        empty.Key("n");
        Assert.Null(empty.Use);
        Assert.Null(empty.Target);
        Assert.Contains("NO RESOLVED USE", empty.Describe());
        Assert.False(empty.Press(new Point(40, 50)));
    }
}
