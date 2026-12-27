using System.Runtime.InteropServices;
using T80.Audio;
using T80.Layout;
using T80.Lisp;
using T80.Screen;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ListenViewTests
{
    [Fact]
    public void RingWrapPreservesAbsoluteIndicesAndPadsBothEnds()
    {
        var tape = new SampleTape(100);
        float[] input = Enumerable.Range(1, 12345).Select(i => (float)i).ToArray();
        tape.Append(input.AsSpan(0, 110));
        tape.Append(input.AsSpan(110));
        Assert.Equal(6345, tape.First);
        Assert.Equal(12345, tape.End);
        Assert.Equal(input[^6000..], tape.Slice(0, 20000));
        var window = new float[4];
        tape.Read(tape.First - 2, window);
        Assert.Equal(new float[] { 0, 0, 6346, 6347 }, window);
        tape.Read(tape.End - 2, window);
        Assert.Equal(new float[] { 12344, 12345, 0, 0 }, window);
    }

    private sealed class TestInput(ListenSource expected) : IListenDevice
    {
        internal Action<float[]>? Receive;
        public int Start(ListenSource source, Action<float[]> receive, Action<string> error, string? endpointId = null)
        {
            Assert.Equal(expected, source);
            Receive = receive;
            return 48000;
        }

        public void Stop() => Receive = null;
        public void Dispose() => Stop();
        public void Play(float[] mono, int rate, Action<string?> ended, string? endpointId = null) => throw new InvalidOperationException();
        public void PlaySweep(float[] stereo, int rate, Action<string?> ended, string endpointId) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData(960, false)]
    [InlineData(400, false)]
    [InlineData(960, true)]
    [InlineData(400, true)]
    public void LiveSpectrumStaysOnTheSignalUntilHold(int width, bool mic)
    {
        var source = mic ? ListenSource.Mic : ListenSource.Playback;
        using var audio = new TestInput(source);
        using var view = new ListenView(() => { }, audio);
        using var screen = new VgaSurface(new Size(width, 432), 1);
        var bounds = new Rectangle(Point.Empty, screen.Size);
        view.Open(source);
        view.Draw(screen, bounds);
        var history = new Point(view.Field.Width / 2, view.Field.Top + 10);
        view.Probe(history);
        Assert.True(view.FrameAt(history.X) < 0);
        // The pointer is over unrecorded history. The current 1500 Hz
        // signal should still reach the right-hand trace.
        var signal = Enumerable.Range(0, 24000).Select(i => (float)(.5 * Math.Sin(Math.Tau * i / 32))).ToArray();
        audio.Receive!(signal);
        view.Draw(screen, bounds);
        bool Visible()
        {
            var trace = view.Spectrum;
            Assert.True(trace.Width > 0);
            for (int y = trace.Top; y < trace.Bottom; y++)
                if (Math.Abs(view.HzAt(y) - 1500) < 100)
                    for (int x = trace.Left + trace.Width / 2; x < trace.Right; x++)
                        if ((screen.Pixels[y * width + x] & 255) > 90) return true;
            return false;
        }
        Assert.True(Visible());
        view.Key(Keys.Space);
        Assert.Null(audio.Receive);
        Render(view, screen);
        Assert.False(Visible());
        view.Key(Keys.Space);
        audio.Receive!(signal);
        view.Draw(screen, bounds);
        Assert.True(Visible());
        var samples = Convert.FromBase64String(view.AudioInput().Samples);
        Assert.Equal(signal.Concat(signal), MemoryMarshal.Cast<byte, float>(samples).ToArray());
    }

    private static SampleTape Tone()
    {
        var tape = new SampleTape(8192);
        tape.Append(Enumerable.Range(0, 16384).Select(i => (float)(.5 * Math.Sin(Math.Tau * i / 16))).ToArray());
        return tape;
    }

    private static void Render(ListenView view, VgaSurface screen)
    {
        for (int i = 0; i < 100; i++)
        {
            view.Draw(screen, new(Point.Empty, screen.Size));
            if (!view.Animating) return;
        }
        Assert.Fail("Frozen spectrogram failed to settle");
    }

    [Theory]
    [InlineData(800, 432, 1)]
    [InlineData(472, 288, 2)]
    [InlineData(192, 96, 1)]
    public void TimeAndFrequencyFollowTheImageAtEverySize(int width, int height, int scale)
    {
        using var view = new ListenView(() => { });
        var tape = Tone();
        view.Load(tape);
        using var screen = new VgaSurface(new Size(width, height), scale);
        Render(view, screen);
        var field = view.Field;
        Assert.Equal(0, view.FrameAt(field.Left));
        Assert.Equal(tape.End, view.FrameAt(field.Right - 1));
        Assert.Equal(4096, view.HzAt(field.Top), 5);
        Assert.Equal(0, view.HzAt(field.Bottom - 1), 5);
        int x = field.Left + field.Width / 2;
        int y = Enumerable.Range(0, field.Height).MaxBy(i => screen.Pixels[i * width + x] & 255);
        Assert.InRange(Math.Abs(view.HzAt(y) - 512), 0, 3500d / field.Height);
        int before = screen.Pixels[y * width + x] & 255;
        Assert.True(before > 0);
        view.Key(Keys.OemOpenBrackets);
        Render(view, screen);
        Assert.True((screen.Pixels[y * width + x] & 255) < before);
        long frame = view.FrameAt(x);
        var hz = view.HzAt(y);
        view.Wheel(new(x, y), 3, false, Keys.None);
        Render(view, screen);
        Assert.Equal(8192, view.Span);
        Assert.InRange(Math.Abs(view.FrameAt(x) - frame), 0, 1);
        Assert.Equal(hz, view.HzAt(y), 5);
    }

    [Fact]
    public async Task SelectionSurvivesZoomAndViAndExportsExactlyTheChosenSamples()
    {
        using var image = new LispSession();
        using var flow = new Transcript(new TerminalScreen(120, 35));
        using var vi = new ViDesk(image, () => { }) { FocusLive = flow.FocusLive };
        var view = new ListenView(() => { });
        flow.InsertLive(view);
        var tape = Tone();
        view.Load(tape);
        using var screen = new VgaSurface(new Size(768, 368), 1);
        Render(view, screen);
        var left = new Point(75, 295);
        var right = new Point(379, 130);
        view.Press(right, false, false);
        view.Drag(left, right, false);
        view.Release(left, false);
        var expected = new Passage(view.FrameAt(left.X), view.FrameAt(right.X), view.HzAt(left.Y), view.HzAt(right.Y));
        Assert.Equal(expected, view.Selection);
        var data = view.AudioInput();
        Assert.Equal(expected.Low, data.LowHz);
        Assert.Equal(expected.High, data.HighHz);
        Assert.Equal(tape.Slice(expected.Start, expected.End),
            MemoryMarshal.Cast<byte, float>(Convert.FromBase64String(data.Samples)).ToArray());
        view.Key(Keys.Z);
        Assert.True(view.Span < tape.End);
        view.Key(Keys.H);
        Assert.True(view.Plan.Harmonics);
        Assert.Equal(expected, view.Selection);
        vi.Open(live: view);
        var doc = vi.Panes.Current.Document;
        Assert.Equal(view.Source, doc.Text.ToString());
        string source = $"(ear:listen :size 1024 :gain (if (= (ear:sample-count) {expected.End - expected.Start}) 9 -9) :speed 1/2)";
        doc.Replace(0, doc.Text.Length, source, 0, 0);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.False(vi.Visible, vi.Message);
        Assert.False(vi.Dirty);
        Assert.Equal(9, view.Plan.Gain);
        Assert.Equal(.5, view.Plan.Speed);
        Assert.Equal(1024, view.Plan.Size);
        Assert.Equal(expected, view.Selection);
        Assert.Same(view, flow.Focus!.Listen);
        Assert.Equal(source, view.Source);
        Render(view, screen);

        vi.Open(live: view);
        Assert.Same(doc, vi.Panes.Current.Document);
        doc.Replace(0, doc.Text.Length, "(ear:listen :size 1234)", 0, 0);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.True(vi.Visible);
        Assert.True(vi.Dirty);
        Assert.Equal(1024, view.Plan.Size);
        Assert.Equal(expected, view.Selection);
        Assert.Equal(source, view.Source);
    }
}
