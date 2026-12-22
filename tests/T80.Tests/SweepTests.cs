using System.Runtime.InteropServices;
using T80.Audio;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class SweepTests
{
    [Fact]
    public void QuietLeadInDoesNotFillTheWaveformStrip()
    {
        const int width = 640, height = 400;
        using var display = new ListenView(() => { });
        using var screen = new VgaSurface(new Size(width, height), 1);
        var area = new Rectangle(Point.Empty, screen.Size);
        var samples = new float[4800];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (float)(.00003 * Math.Sin(Math.Tau * 80 * i / 48000));
        display.AppendSweep(new SweepFrame("M1 L SUB1", false, 0, 9600,
            MemoryMarshal.AsBytes(samples.AsSpan()).ToArray()));
        display.Draw(screen, area);
        int middle = height - screen.CellHeight - height / 10;
        int x = display.Field.Width / 4;
        Assert.NotEqual(VgaSurface.Black, screen.Pixels[middle * width + x]);
        for (int y = middle - 36; y <= middle + 36; y++)
            if (Math.Abs(y - middle) > 1)
                Assert.Equal(VgaSurface.Black, screen.Pixels[y * width + x]);
    }

    [Theory]
    [InlineData(960, 560, 1)]
    [InlineData(576, 384, 2)]
    [InlineData(320, 144, 1)]
    public void LiveWaterfallAdvancesIntoBlankColumnsAndKeepsTheTimeBase(int width, int height, int scale)
    {
        const int length = 96000;
        using var display = new ListenView(() => { });
        using var screen = new VgaSurface(new Size(width, height), scale);
        var area = new Rectangle(Point.Empty, screen.Size);

        void Half(int offset, double hz)
        {
            float[] tone = new float[length / 2];
            for (int i = 0; i < tone.Length; i++)
                tone[i] = (float)(.004 * Math.Sin(Math.Tau * hz * i / 48000));
            display.AppendSweep(new SweepFrame("M1 L SUB1", true, offset, length,
                MemoryMarshal.AsBytes(tone.AsSpan()).ToArray()));
            for (int i = 0; i < 100; i++)
            {
                display.Draw(screen, area);
                if (!display.Animating) return;
            }
            Assert.Fail("Sweep did not settle");
        }

        int Brightest(int x)
        {
            var field = display.Field;
            return Enumerable.Range(field.Top, field.Height).MaxBy(y => screen.Pixels[y * width + x] & 255);
        }

        Half(0, 60);
        var field = display.Field;
        int a = field.Width / 4, b = 3 * field.Width / 4;
        Assert.Equal(0, display.FrameAt(field.Left));
        Assert.Equal(length, display.FrameAt(field.Right - 1));
        Assert.InRange(display.HzAt(Brightest(a)), 48, 72);
        Assert.Equal(VgaSurface.Black, screen.Pixels[Brightest(b) * width + b]);
        if (height >= 10 * screen.CellHeight)
        {
            int middle = height - screen.CellHeight - height / 10;
            Assert.NotEqual(VgaSurface.Black, screen.Pixels[middle * width + a]);
            Assert.Equal(VgaSurface.Black, screen.Pixels[middle * width + b]);
        }
        Half(length / 2, 175);
        Assert.Equal(field, display.Field);
        Assert.InRange(display.HzAt(Brightest(a)), 48, 72);
        Assert.InRange(display.HzAt(Brightest(b)), 158, 192);
    }
}
