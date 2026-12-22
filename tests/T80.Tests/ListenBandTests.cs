using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenBandTests : IDisposable
{
    private readonly ListenView view = new(() => { });
    private readonly VgaSurface screen = new(new Size(608, 336), 1);

    public ListenBandTests()
    {
        // Silence prevents automatic pitch detection from drawing a harmonic.
        var tape = new SampleTape(8192);
        tape.Append(new float[16384]);
        view.Load(tape);
        Render();
    }

    public void Dispose()
    {
        view.Dispose();
        screen.Dispose();
    }

    private void Render()
    {
        for (int i = 0; i < 100; i++)
        {
            view.Draw(screen, new(Point.Empty, screen.Size));
            if (!view.Animating) return;
        }
        Assert.Fail("Frozen spectrogram failed to settle");
    }

    private (long Start, long End) Frames =>
        (view.FrameAt(view.Field.Left), view.FrameAt(view.Field.Right - 1));

    private void CheckBand(double low, double high)
    {
        Assert.Equal(low, view.HzAt(view.Field.Bottom - 1), 6);
        Assert.Equal(high, view.HzAt(view.Field.Top), 6);
    }

    private Passage MarkAfterPan()
    {
        var f = view.Field;
        view.Wheel(new(f.Left + f.Width / 2, f.Top + f.Height / 2), 3, false, Keys.Control);
        view.Key(Keys.Right);
        Render();
        Assert.Equal(8192, view.Span);
        Assert.True(Frames.Start > 0 && Frames.End < 16384);
        var a = new Point(f.Left + f.Width / 4, f.Top + f.Height / 3);
        var b = new Point(f.Left + f.Width / 2, f.Top + 2 * f.Height / 3);
        view.Press(a, false, false);
        view.Drag(b, a, false);
        view.Release(b, false);
        return Assert.IsType<Passage>(view.Selection);
    }

    private void EnterBand(string text, Keys finish = Keys.Enter)
    {
        view.Key(Keys.B);
        Assert.True(view.EnteringBand);
        foreach (char c in text) view.TypeBand(c);
        view.Key(finish);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DraggingSpectrumUsesBothEndpointFrequenciesAndKeepsThePassage(bool upward)
    {
        var passage = MarkAfterPan();
        var frames = Frames;
        var s = view.Spectrum;
        Assert.True(s.Width > 0);
        int x = s.Left + s.Width / 2;
        var top = new Point(x, s.Top + s.Height / 5);
        var bottom = new Point(x, s.Top + s.Height * 4 / 5);
        var a = upward ? bottom : top;
        var b = upward ? top : bottom;
        double low = view.HzAt(bottom.Y), high = view.HzAt(top.Y);
        view.Press(a, false, false);
        var middle = new Point(x, s.Top + s.Height / 2);
        view.Drag(middle, a, false);
        view.Drag(b, middle, false);
        view.Release(b, false);
        Render();
        CheckBand(low, high);
        Assert.Equal(frames, Frames);
        Assert.Equal(passage, view.Selection);
        Assert.False(view.Plan.Harmonics);
    }

    [Fact]
    public void SpectrumClickPinsTheHarmonicOnlyOnRelease()
    {
        var s = view.Spectrum;
        var p = new Point(s.Left + s.Width / 2, s.Top + s.Height / 3);
        int pixel = p.Y * screen.Size.Width + view.Field.Left + view.Field.Width / 2;
        int before = screen.Pixels[pixel] & 255;
        view.Press(p, false, false);
        Assert.False(view.Plan.Harmonics);
        view.Release(p, false);
        Render();
        Assert.True(view.Plan.Harmonics);
        Assert.True((screen.Pixels[pixel] & 255) > before);
        CheckBand(0, 4096);
        Assert.Null(view.Selection);
    }

    [Theory]
    [InlineData(false, Keys.None)]
    [InlineData(false, Keys.Shift)]
    [InlineData(true, Keys.None)]
    public void ZoomFromBassKeepsTheZeroFrequencyEdge(bool right, Keys modifiers)
    {
        var panel = right ? view.Spectrum : view.Field;
        int y = Enumerable.Range(panel.Top, panel.Height).MinBy(i => Math.Abs(view.HzAt(i) - 95));
        var point = new Point(panel.Left + panel.Width / 2, y);
        Assert.InRange(view.HzAt(y), 90, 100);
        for (int i = 0; i < 16; i++)
        {
            view.Wheel(point, .75, false, modifiers);
            Assert.Equal(0, view.HzAt(panel.Bottom - 1), 6);
        }
        Assert.InRange(view.HzAt(panel.Top), 1, 100);
        view.Wheel(point, -12, false, modifiers);
        CheckBand(0, 4096);
    }

    [Fact]
    public void ShiftWheelKeepsTimeFixedAndFrequencyUnderThePointer()
    {
        var passage = MarkAfterPan();
        var frames = Frames;
        var f = view.Field;
        var point = new Point(f.Left + f.Width / 4, f.Top + f.Height / 3);
        double anchor = view.HzAt(point.Y);
        view.Wheel(point, 3, false, Keys.Shift);
        Render();
        Assert.True(view.HzAt(f.Top) < 4096 && view.HzAt(f.Bottom - 1) > 0);
        Assert.Equal(anchor, view.HzAt(point.Y), 6);
        Assert.Equal(frames, Frames);
        Assert.Equal(passage, view.Selection);
    }

    [Fact]
    public void NumericBandsAndEmptyResetLeaveTheTimeWindowAndPassageAlone()
    {
        var passage = MarkAfterPan();
        var frames = Frames;
        EnterBand("300-3.4k");
        Assert.False(view.EnteringBand);
        Render();
        CheckBand(300, 3400);
        Assert.Equal(frames, Frames);
        EnterBand("400 700");
        Assert.False(view.EnteringBand);
        Render();
        CheckBand(400, 700);
        Assert.Equal(frames, Frames);
        Assert.Equal(passage, view.Selection);
        EnterBand("");
        Assert.False(view.EnteringBand);
        Render();
        CheckBand(0, 4096);
        Assert.Equal(frames, Frames);
        Assert.Equal(passage, view.Selection);
    }

    [Fact]
    public void EscapeAndInvalidLimitsPreserveThePreviousBand()
    {
        EnterBand("400 700");
        EnterBand("300-3.4k", Keys.Escape);
        Assert.False(view.EnteringBand);
        CheckBand(400, 700);
        foreach (string invalid in new[] { "800 500", "600 600", "300 5000" })
        {
            EnterBand(invalid);
            Assert.True(view.EnteringBand, invalid);
            CheckBand(400, 700);
            view.Key(Keys.Escape);
            Assert.False(view.EnteringBand);
        }
    }
}
