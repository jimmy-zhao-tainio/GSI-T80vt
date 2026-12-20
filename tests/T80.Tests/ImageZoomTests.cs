using T80.Views;
using Xunit;

namespace T80.Tests;

public sealed class ImageZoomTests
{
    private sealed class Clock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Step(int milliseconds) => ticks += TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private static Bitmap Pattern(int width, int height)
    {
        var bitmap = new Bitmap(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bitmap.SetPixel(x, y, Color.FromArgb(x & 255, y & 255, (x >> 8) | (y >> 8) << 4));
        return bitmap;
    }

    [Theory]
    [InlineData(72, 72)]
    [InlineData(144, 144)]
    [InlineData(300, 150)]
    public void SourcePixelsIgnorePrintResolutionAtActualSize(int dpiX, int dpiY)
    {
        using var bitmap = Pattern(127, 53);
        bitmap.SetResolution(dpiX, dpiY);
        using var view = new ImageView(bitmap);
        using var frame = new Bitmap(173, 91);
        using var g = Graphics.FromImage(frame);
        view.ToggleActualSize();
        view.Draw(g, new Rectangle(8, 3, 157, 85));
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                Assert.Equal(bitmap.GetPixel(x, y), frame.GetPixel(23 + x, 19 + y));
    }

    [Fact]
    public void FitEnlargesAndShrinksWithThePaneUntilManualZoom()
    {
        var clock = new Clock();
        using var bitmap = Pattern(8, 4);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(24, 18);
        using var g = Graphics.FromImage(target);
        void Check(Rectangle pane, Rectangle image, double scale)
        {
            view.Draw(g, pane);
            Assert.Equal(scale, view.Scale(pane.Size));
            for (int y = 0; y < pane.Height; y++)
                for (int x = 0; x < pane.Width; x++)
                {
                    var expected = image.Contains(x, y)
                        ? bitmap.GetPixel((int)((x + .5 - image.X) / scale), (int)((y + .5 - image.Y) / scale))
                        : Color.Black;
                    Assert.Equal(expected.ToArgb(), target.GetPixel(x, y).ToArgb());
                }
        }
        Check(new(0, 0, 18, 8), new(1, 0, 16, 8), 2);
        Check(new(0, 0, 4, 4), new(0, 1, 4, 2), .5);
        var area = new Rectangle(0, 0, 24, 18);
        Check(area, new(0, 3, 24, 12), 3);
        Assert.Equal(4096, view.Scale(new Size(40000, 20000)));
        view.Zoom(area, new Point(9, 8), 1);
        clock.Step(500);
        view.Draw(g, area);
        Assert.Equal(3 * Math.Pow(1.008, 20), view.Scale(new Size(4, 4)), 10);
        Assert.Equal(4, view.NaturalHeight);
        view.ToggleActualSize();
        Check(area, new(0, 3, 24, 12), 3);
    }

    [Fact]
    public void DoubleClickCentersAtActualSizeThenRestoresLiveFit()
    {
        var clock = new Clock();
        using var bitmap = Pattern(8, 4);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(24, 18);
        using var g = Graphics.FromImage(target);
        var pane = new Rectangle(0, 0, 24, 18);
        void CheckActualSize()
        {
            Assert.False(view.Animating);
            Assert.Equal(1, view.Scale(pane.Size));
            Assert.Equal(1, view.Scale(new Size(4, 2)));
            view.Draw(g, pane);
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                    Assert.Equal(bitmap.GetPixel(x, y), target.GetPixel(x + 8, y + 7));
        }

        view.DoubleClick();
        CheckActualSize();
        view.Pan(pane.Size, -4, 3);
        view.Draw(g, pane);
        Assert.Equal(bitmap.GetPixel(7, 3), target.GetPixel(11, 13));
        view.DoubleClick();
        CheckActualSize();

        view.Zoom(pane, new Point(9, 8), 6);
        clock.Step(30);
        view.Draw(g, pane);
        Assert.True(view.Animating);
        view.DoubleClick();
        clock.Step(500);
        CheckActualSize();
        view.DoubleClick();
        Assert.Equal(3, view.Scale(pane.Size));
        Assert.Equal(.5, view.Scale(new Size(4, 2)));
    }

    [Theory]
    [InlineData(641, 379, 299, 185)]
    [InlineData(600, 360, 300, 180)]
    public void SameSourcePixelSurvivesFractionalWheelSteps(int width, int height, int w, int h)
    {
        var area = new Rectangle(11, 7, w, h);
        var mouse = new Point(259, 64);
        using var bitmap = Pattern(width, height);
        var clock = new Clock();
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(320, 210);
        using var g = Graphics.FromImage(target);
        view.Draw(g, area);
        int expected = target.GetPixel(mouse.X, mouse.Y).ToArgb();
        int mismatches = 0;
        for (int i = 0; i < 63; i++)
        {
            view.Zoom(area, mouse, .25);
            foreach (int ms in new[] { 16, 34, 50, 300 })
            {
                clock.Step(ms);
                g.Clear(Color.Black);
                view.Draw(g, area);
                if (target.GetPixel(mouse.X, mouse.Y).ToArgb() != expected) mismatches++;
            }
            Assert.Equal((double)w / width * Math.Pow(1.008, (i + 1) * 5), view.Scale(area.Size), 9);
        }
        Assert.Equal(0, mismatches);
    }

    [Fact]
    public void WheelChangesTheVeryNextPaintAndNearestPixelsMatchSource()
    {
        var clock = new Clock();
        using var bitmap = Pattern(90, 60);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(220, 180);
        using var g = Graphics.FromImage(target);
        var area = new Rectangle(10, 10, 200, 160);
        var center = new Point(110, 90);
        void DrawAndCheck(Point anchor, double factor)
        {
            g.Clear(Color.Black);
            view.Draw(g, area);
            Assert.Equal(factor, view.Scale(area.Size), 9);
            // At 1:1, the bitmap's upper left is (65,60). Invert the
            // specified zoom around the pointer independently for every pixel.
            for (int y = 0; y < target.Height; y++)
                for (int x = 0; x < target.Width; x++)
                {
                    int sx = (int)Math.Floor(anchor.X + .5 - 65 + (x - anchor.X) / factor);
                    int sy = (int)Math.Floor(anchor.Y + .5 - 60 + (y - anchor.Y) / factor);
                    var expected = area.Contains(x, y) && sx >= 0 && sx < 90 && sy >= 0 && sy < 60
                        ? bitmap.GetPixel(sx, sy) : Color.Black;
                    Assert.Equal(expected.ToArgb(), target.GetPixel(x, y).ToArgb());
                }
        }
        view.ToggleActualSize();
        DrawAndCheck(center, 1);
        view.Zoom(area, center, 1);
        clock.Step(16);
        double factor = Math.Pow(1.008, 20);
        DrawAndCheck(center, 1 + (factor - 1) * (1 - Math.Exp(-.48)));
        clock.Step(500);
        DrawAndCheck(center, factor);
        Assert.False(view.Animating);
        view.DoubleClick();
        var mouse = new Point(95, 95);
        view.Zoom(area, mouse, 1);
        clock.Step(500);
        DrawAndCheck(mouse, factor);
    }

    [Fact]
    public void RapidWheelTicksUseTheLatestPointerAndKeepAllDeltas()
    {
        var clock = new Clock();
        using var bitmap = Pattern(600, 360);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(320, 210);
        using var g = Graphics.FromImage(target);
        var area = new Rectangle(11, -7, 300, 180);
        view.Draw(g, area);
        foreach (var pointer in new Point[] { new(200, 65), new(183, 85), new(120, 45), new(138, 64), new(126, 116) })
        {
            int before = target.GetPixel(pointer.X, pointer.Y).ToArgb();
            view.Zoom(area, pointer, .25);
            view.Zoom(area, pointer, .75);
            clock.Step(10);
            view.Draw(g, area);
            Assert.Equal(before, target.GetPixel(pointer.X, pointer.Y).ToArgb());
        }
        clock.Step(500);
        view.Draw(g, area);
        Assert.Equal(.5 * Math.Pow(1.008, 100), view.Scale(area.Size), 10);
        Assert.False(view.Animating);
    }

    [Fact]
    public void PanTakesOverTheDisplayedFrameAndResetRestoresFit()
    {
        var clock = new Clock();
        using var bitmap = Pattern(600, 360);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(320, 210);
        using var g = Graphics.FromImage(target);
        var area = new Rectangle(11, 7, 300, 180);
        var mouse = new Point(135, 49);
        view.Zoom(area, mouse, 3);
        clock.Step(20);
        view.Draw(g, area);
        Assert.True(view.Animating);
        var during = view.Scale(area.Size);
        var pixel = target.GetPixel(194, 73);
        view.Pan(area.Size, -13, 9);
        clock.Step(500);
        view.Draw(g, area);
        Assert.Equal(during, view.Scale(area.Size));
        Assert.False(view.Animating);
        Assert.Equal(pixel, target.GetPixel(181, 82));
        view.Zoom(area, mouse, -1);
        view.Reset();
        Assert.False(view.Animating);
        Assert.Equal(.5, view.Scale(area.Size));
        Assert.Equal(.25, view.Scale(new Size(150, 90)));
        view.ToggleActualSize();
        Assert.Equal(1, view.Scale(area.Size));
        view.Draw(g, area);
        Assert.Equal(bitmap.GetPixel(150, 90), target.GetPixel(11, 7));
    }

    [Fact]
    public void TransparentPixelsCompositeOverBlackAndDeepZoomStaysInBounds()
    {
        var clock = new Clock();
        using var bitmap = new Bitmap(3, 3);
        bitmap.SetPixel(1, 1, Color.FromArgb(128, 255, 0, 0));
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(75, 75);
        using var g = Graphics.FromImage(target);
        var area = new Rectangle(5, 5, 65, 65);
        g.Clear(Color.White);
        view.ToggleActualSize();
        view.Draw(g, area);
        Assert.Equal(Color.Black.ToArgb(), target.GetPixel(36, 36).ToArgb());
        var red = Color.FromArgb(128, 0, 0);
        Assert.Equal(red, target.GetPixel(37, 37));
        view.Zoom(area, new Point(37, 37), 80);
        clock.Step(500);
        view.Draw(g, area);
        Assert.Equal(4096, view.Scale(area.Size));
        Assert.Equal(red, target.GetPixel(5, 5));
        Assert.Equal(red, target.GetPixel(69, 69));
        Assert.Equal(Color.White.ToArgb(), target.GetPixel(70, 70).ToArgb());
        Assert.Equal(System.Drawing.Drawing2D.CompositingMode.SourceOver, g.CompositingMode);
    }

    [Fact]
    public void ZoomOutRetracesZoomInAndDoesNotPaintOutsideTheTile()
    {
        var clock = new Clock();
        using var bitmap = Pattern(174, 106);
        using var view = new ImageView(bitmap, clock);
        using var target = new Bitmap(121, 87);
        using var g = Graphics.FromImage(target);
        var area = new Rectangle(4, 6, 113, 75);
        var mouse = new Point(98, 56);
        void Paint()
        {
            clock.Step(500);
            g.Clear(Color.Magenta);
            view.Draw(g, area);
            Assert.Equal(Color.Magenta.ToArgb(), target.GetPixel(3, 10).ToArgb());
            Assert.Equal(Color.Magenta.ToArgb(), target.GetPixel(area.Right, 51).ToArgb());
        }
        Paint();
        using var original = (Bitmap)target.Clone();
        for (int i = 0; i < 10; i++)
        {
            view.Zoom(area, mouse, 7.5);
            Paint();
            view.Zoom(area, mouse, -7.5);
            Paint();
        }
        for (int y = 0; y < target.Height; y++)
            for (int x = 0; x < target.Width; x++)
                Assert.Equal(original.GetPixel(x, y), target.GetPixel(x, y));
    }
}
