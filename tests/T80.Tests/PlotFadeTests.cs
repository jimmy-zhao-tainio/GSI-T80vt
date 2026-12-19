using T80.Analysis;
using T80.Correlation;
using Xunit;

namespace T80.Tests;

public sealed class PlotFadeTests
{
    private static Bitmap Present(VgaSurface font)
    {
        var bitmap = new Bitmap(font.Size.Width, font.Size.Height);
        using var graphics = Graphics.FromImage(bitmap);
        font.Present(graphics);
        return bitmap;
    }

    [Fact]
    public void ReversingGainStartsFromTheDisplayedShadeAndEndsAtTheExactTarget()
    {
        using var font = new VgaSurface(new Size(3, 3), 1);
        var camera = new MatrixCamera(3, 3);
        camera.Place(new(-1, -1, 3, 3));
        var fade = new PlotFade();
        int[] pixels = new int[9];
        int Frame(long time, int gain, int level)
        {
            fade.Begin(camera, 0, gain, pixels, null, time);
            pixels[4] = VgaSurface.Black | level * 0x10101;
            fade.Blit(font, camera.Bounds, pixels);
            using var image = Present(font);
            return image.GetPixel(0, 0).R;
        }

        Assert.Equal(20, Frame(0, 0, 20));
        Assert.False(fade.Animating);
        int start = Frame(10, 6, 200);
        Assert.InRange(start, 21, 199);
        Assert.True(fade.Animating);
        Assert.Equal(start, Frame(10, 6, 200));
        int rising = Frame(42, 6, 200);
        Assert.InRange(rising, start + 1, 199);
        int falling = Frame(43, 0, 20);
        Assert.InRange(falling, 21, rising - 1);
        Assert.InRange(Frame(80, 0, 20), 21, falling - 1);
        Assert.Equal(20, Frame(160, 0, 20));
        Assert.False(fade.Animating);

        Frame(165, 6, 200);
        camera.Magnify(1);
        Assert.Equal(200, Frame(166, 6, 200));
        Assert.False(fade.Animating);
    }

    [Fact]
    public void SelectingACurveImmediatelyRetargetsBothSourcesAndOnlyFadesTheInk()
    {
        const string file = "unloaded.cs";
        Observation Pair(string name, int a, int b) => new(name,
            [new("present", [new(file, a, "if"), new(file, b, "if")], Count: 2)]);
        var report = new Report("duplicates", [file], [Pair("First", 1, 2), Pair("Second", 3, 4)], [], 2);
        var snapshot = new FieldReport(report, Enumerable.Range(1, 4)
            .Select(i => new FieldLine(file, i, "if (item)", [])).ToArray());
        var chart = new ObservationField(snapshot);
        using var font = new VgaSurface(new Size(780, 336), 1);
        Bitmap Draw(ObservationField target, long time)
        {
            font.Clear();
            target.Draw(font, new(Point.Empty, font.Size), null, time);
            return Present(font);
        }
        using var first = Draw(chart, 0);
        Assert.False(chart.Animating);
        chart.Key("n");
        Assert.Equal((3, 4), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
        using var start = Draw(chart, 10);
        Assert.True(chart.Animating);
        using var mid = Draw(chart, 45);
        using var end = Draw(chart, 130);
        Assert.False(chart.Animating);
        int x = chart.Camera.Bounds.Right + font.CellWidth;
        Assert.InRange(start.GetPixel(x, 0).R, 1, 70);
        Assert.InRange(start.GetPixel(x, 16).R, 170, 245);
        Assert.True(mid.GetPixel(x, 0).R < start.GetPixel(x, 0).R);
        Assert.True(mid.GetPixel(x, 16).R > start.GetPixel(x, 16).R);
        Assert.Equal(0, end.GetPixel(x, 0).R);
        Assert.Equal(255, end.GetPixel(x, 16).R);

        var direct = new ObservationField(snapshot);
        direct.Key("n");
        using var reference = Draw(direct, 0);
        bool intermediate = false;
        for (int j = 0; j < end.Height; j++)
        for (int i = 0; i < end.Width; i++)
        {
            var value = end.GetPixel(i, j);
            Assert.Equal(reference.GetPixel(i, j), value);
            if (i >= chart.Camera.Bounds.Right) continue;
            int a = first.GetPixel(i, j).R, b = start.GetPixel(i, j).R;
            intermediate |= a < b && b < value.R;
        }
        Assert.True(intermediate);
        chart.Key("]");
        using var gain = Draw(chart, 140);
        Assert.True(chart.Animating);
        chart.Key("<Tab>");
        using var unchanged = Draw(chart, 142);
        Assert.True(chart.Animating);
        chart.Key("+");
        using var zoomed = Draw(chart, 144);
        Assert.False(chart.Animating);
    }
}
