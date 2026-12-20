using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class InspectionMapTests
{
    [Fact]
    public void FourEqualWeightsFormASquareGrid()
    {
        var boxes = InspectionMap.Layout(new(100, 100), [5, 5, 5, 5]).ToArray();
        Assert.Equal(4, boxes.Length);
        Assert.Equal(new Rectangle(0, 0, 50, 50), boxes[0].Box);
        Assert.Equal(new Rectangle(0, 50, 50, 50), boxes[1].Box);
        Assert.Equal(new Rectangle(50, 0, 50, 50), boxes[2].Box);
        Assert.Equal(new Rectangle(50, 50, 50, 50), boxes[3].Box);
    }

    [Theory]
    [InlineData(811, 271)]
    [InlineData(401, 797)]
    [InlineData(503, 503)]
    public void SharedEdgesPartitionTheFieldInProportionToPositiveValues(int w, int h)
    {
        decimal[] weights = [36, 0, 27, 16, -100, 10, 7, 3, 1];
        var boxes = InspectionMap.Layout(new(w, h), weights).ToArray();
        Assert.Equal(new[] { 0, 2, 3, 5, 6, 7, 8 }, boxes.Select(b => b.Index));
        Assert.Equal(w * h, boxes.Sum(b => b.Box.Width * b.Box.Height));
        foreach (var (index, box) in boxes)
        {
            Assert.True(new Rectangle(0, 0, w, h).Contains(box));
            Assert.DoesNotContain(boxes, other => other.Index != index && other.Box.IntersectsWith(box));
            decimal expected = weights[index] / 100 * w * h;
            Assert.InRange(Math.Abs(expected - box.Width * box.Height), 0m, box.Width + box.Height + 1m);
        }
    }

    [Fact]
    public void SmallAndSkewedFieldsNeverInventArea()
    {
        Assert.Empty(InspectionMap.Layout(Size.Empty, [1]));
        Assert.Empty(InspectionMap.Layout(new(1, 1), [0, -1]));
        decimal[] skewed = [decimal.MaxValue, decimal.MaxValue, 0.0000000000000000000000000001m];
        var pair = InspectionMap.Layout(new(320, 160), skewed).ToArray();
        Assert.Equal(2, pair.Length);
        Assert.All(pair, b => Assert.Equal(new Size(160, 160), b.Box.Size));

        var tiny = InspectionMap.Layout(new(7, 3), Enumerable.Repeat(1m, 100_000).ToArray()).ToArray();
        Assert.InRange(tiny.Length, 1, 21);
        Assert.Equal(21, tiny.Sum(b => b.Box.Width * b.Box.Height));
        Assert.All(tiny, b => Assert.True(b.Box.Width > 0 && b.Box.Height > 0));
    }

    [Fact]
    public void ClicksFollowPaintedTilesAcrossSelectionScrollAndReflow()
    {
        using var font = new VgaSurface(new(240, 150), 1);
        using var bitmap = new Bitmap(240, 150);
        using var g = Graphics.FromImage(bitmap);
        var map = new InspectionMap();
        var area = new Rectangle(11, 12, 100, 50);
        decimal[] weights = [1, 0, 1];
        string[] labels = ["First", "", "Second"];
        font.Fill(new Rectangle(Point.Empty, font.Size), VgaSurface.Dim);
        map.Draw(font, area, labels, weights, 0);
        font.Present(g);
        Assert.Equal(-1, map.Hit(new(10, 12)));
        Assert.Equal(VgaSurface.Dim, bitmap.GetPixel(10, 12).ToArgb());
        Assert.Equal(0, map.Hit(new(59, 12)));
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(59, 12).ToArgb());
        Assert.Equal(-1, map.Hit(new(60, 12)));
        Assert.Equal(VgaSurface.Black, bitmap.GetPixel(60, 12).ToArgb());
        Assert.Equal(2, map.Hit(new(61, 12)));
        Assert.Equal(2, map.Hit(new(110, 61)));
        Assert.Equal(-1, map.Hit(new(111, 61)));

        area.Offset(80, 60);
        map.Draw(font, area, labels, weights, 2);
        font.Present(g);
        Assert.Equal(-1, map.Hit(new(59, 12)));
        Assert.Equal(0, map.Hit(new(139, 72)));
        Assert.Equal(2, map.Hit(new(141, 72)));
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(141, 72).ToArgb());
        map.Draw(font, area, labels, [9, 0, 1], 0);
        Assert.Equal(0, map.Hit(new(141, 72)));
        map.Draw(font, area, labels, [0, 0, 0], -1);
        Assert.Equal(-1, map.Hit(new(141, 72)));
    }

    [Fact]
    public void ALongPathRetainsTheLeafInWholeCenteredVgaCells()
    {
        using var font = new VgaSurface(new(256, 96), 2);
        using var bitmap = new Bitmap(256, 96);
        using var g = Graphics.FromImage(bitmap);
        var area = new Rectangle(7, 5, 192, 72);
        font.Clear();
        new InspectionMap().Draw(font, area, [@"C:\project\out\tools.dll"], [10], 0);
        font.Present(g);
        using var expected = new VgaSurface(font.Size, 2);
        expected.Clear();
        expected.Fill(area, VgaSurface.White);
        expected.Print("tools.dll", 31, 25, 144, VgaSurface.Black, VgaSurface.White);
        using var reference = new Bitmap(256, 96);
        using (var graphics = Graphics.FromImage(reference)) expected.Present(graphics);
        for (int y = 0; y < 96; y++)
            for (int x = 0; x < 256; x++)
                Assert.Equal(reference.GetPixel(x, y), bitmap.GetPixel(x, y));
    }
}
