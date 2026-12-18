using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViSpinnerTests
{
    private static byte[] Strip(int columns, long ticks, string? ai = "AI", bool active = true,
        string? reference = null)
    {
        using var font = new VgaSurface(new Size(columns * 8, 16), 1);
        using var pane = new ViPane(new Document());
        var area = new Rectangle(Point.Empty, font.Size);
        if (reference == null)
            new ViStatus("NORMAL", '\0', false, ai).Draw(font, area, pane, active, ticks);
        else font.Print(reference, 0, 0, area.Width, VgaSurface.Black, VgaSurface.White);
        using var bitmap = new Bitmap(area.Width, area.Height);
        using var graphics = Graphics.FromImage(bitmap);
        font.Present(graphics);
        // Column-major so a glyph or suffix is a contiguous slice.
        var pixels = new byte[area.Width * area.Height];
        for (int x = 0; x < area.Width; x++)
            for (int y = 0; y < area.Height; y++)
                pixels[x * area.Height + y] = bitmap.GetPixel(x, y).R;
        return pixels;
    }

    [Fact]
    public void FramesFollowTimeAndKeepThePositionAndPercentageFixed()
    {
        const string cycle = "|/-\\|";
        for (int step = 0; step < cycle.Length; step++)
        {
            long start = step * ViStatus.FrameMs;
            var actual = Strip(80, start);
            Assert.Equal(actual, Strip(80, start + ViStatus.FrameMs - 1));
            string tail = $"AI {cycle[step]}  1:1  100% ";
            var expected = Strip(tail.Length, 0, reference: tail);
            Assert.Equal(expected, actual[^expected.Length..]);
        }
    }

    [Fact]
    public void InactiveIdleAndDeferredAnswersDoNotAnimate()
    {
        Assert.Equal(Strip(80, 0, null, false), Strip(80, ViStatus.FrameMs, active: false));
        Assert.Equal(Strip(80, 0, null), Strip(80, ViStatus.FrameMs, null));
        var ready = Strip(80, 0, "AI READY");
        Assert.Equal(ready, Strip(80, ViStatus.FrameMs, "AI READY"));
        Assert.NotEqual(ready, Strip(80, 0, null));
    }

    [Fact]
    public void EvenTheSmallestSplitHasOneAnimatingCell()
    {
        const int glyph = 8 * 16;
        for (int width = 1; width <= 34; width++)
        {
            var first = Strip(width, 0);
            var second = Strip(width, ViStatus.FrameMs);
            Assert.Single(Enumerable.Range(0, width), i =>
                !first.AsSpan(i * glyph, glyph).SequenceEqual(second.AsSpan(i * glyph, glyph)));
        }
    }
}
