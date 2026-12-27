using System.Numerics;
using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenWaterfallTests
{
    [Theory]
    [InlineData(8000)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void EmptySpaceDoesNotSustainTheFirstDisplayedBand(int rate)
    {
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        sweep.Signal.CopyTo(capture, 3 * rate / 5);
        var bands = sweep.Analyze(capture);
        Assert.Equal(20, bands[0].Hz);
        Assert.Equal(6 * rate, sweep.Signal.Length);
        double Drop(int ms) => sweep.WaterfallDb[ms / ListenSweep.WaterfallStepMs][0] - bands[0].Db;
        Assert.InRange(Drop(100), -32, -26);
        Assert.True(Drop(200) < -47);
        Assert.True(Drop(300) < -53);
    }

    [Fact]
    public void ReferenceStillReproducesTheOriginalReversal()
    {
        var sweep = new ListenSweep(48000);
        var capture = new float[8 * 48000];
        sweep.Signal.CopyTo(capture, 28800);
        sweep.Analyze(capture, inversion: ListenSweep.Inversion.ReferenceV1);
        double Drop(int row) => sweep.WaterfallDb[row][0] - sweep.WaterfallDb[0][0];
        Assert.InRange(Drop(20), -7.02, -7.01);
        Assert.InRange(Drop(40), -21.05, -21.04);
        Assert.InRange(Drop(60), -38.11, -38.10);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(10)]
    public void SingleEchoHasCombPeaksAndNoLongTail(int start)
    {
        // At 50 kHz, 17.54 ms is exactly 877 samples. No fractional delay.
        const int rate = 50000, lead = 30000;
        var sweep = new ListenSweep(rate, startHz: start);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
        {
            capture[lead + i] += sweep.Signal[i];
            capture[lead + i + 877] += .6f * sweep.Signal[i];
        }
        var bands = sweep.Analyze(capture);
        double Gain(double hz) => bands.MinBy(p => Math.Abs(p.Hz - hz)).Db;
        Assert.True(Gain(57) - Gain(28.5) > 10);
        Assert.True(sweep.WaterfallDb[40][0] - bands[0].Db < -45);
        Assert.True(sweep.WaterfallDb[60][0] - bands[0].Db < -52);
    }

    [Fact]
    public void RumbleBelowTheDisplayedRangeCanInvalidateDecayWithoutChangingResponse()
    {
        const int rate = 48000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        sweep.Signal.CopyTo(capture, 3 * rate / 5);
        var noise = capture.ToArray();
        for (int i = 0; i < noise.Length; i++)
            noise[i] += (float)(.0008 * Math.Sin(Math.Tau * 13 * i / rate));
        var reference = sweep.Analyze(noise, inversion: ListenSweep.Inversion.ReferenceV1);
        var tail = sweep.BassTailDb;
        var bands = sweep.Analyze(noise);
        Assert.Equal(reference, bands);
        Assert.Equal(tail, sweep.BassTailDb);
        Assert.True(sweep.Margins[0] > 40);
        Assert.True(sweep.LimitedDecay);
        int first = Array.FindIndex(bands, x => x.Hz >= 50);
        Assert.All(sweep.WaterfallDb, row =>
        {
            Assert.All(row[..first], x => Assert.True(double.IsNaN(x)));
            Assert.True(double.IsFinite(row[first]));
        });
        Assert.All(sweep.Decay, row => Assert.All(row[..first], x => Assert.True(double.IsNaN(x))));
        sweep.Analyze(capture);
        Assert.False(sweep.LimitedDecay);
        Assert.True(double.IsFinite(sweep.WaterfallDb[40][0]));
    }

    [Theory]
    [InlineData(20, 1)]
    [InlineData(20, -1)]
    [InlineData(10, 1)]
    [InlineData(10, -1)]
    public void SignedModeAgreesWithWindowedFieldAtLateTimes(int start, int sign)
    {
        const int rate = 48000, lead = 28800;
        var sweep = new ListenSweep(rate, startHz: start);
        var capture = new float[8 * rate];
        var pole = Complex.FromPolarCoordinates(Math.Exp(-10d / rate), Math.Tau * 20 / rate);
        Complex state = 0;
        for (int i = 0; i < capture.Length - lead; i++)
        {
            double sample = i < sweep.Signal.Length ? sweep.Signal[i] : 0;
            state = pole * state + sample;
            capture[i + lead] = (float)(sample + sign * (20d / rate) * state.Imaginary);
        }

        // Direct projection of the unfiltered analytical impulse, independent
        // of the inverse, sweep generation, FFT and normalization to row zero.
        int checkedRows = 0;
        void Inspect(int ms, int origin, ReadOnlySpan<double> pressure, ReadOnlySpan<Complex> spectrum)
        {
            if (ms < 60) return;
            Assert.Equal(32768, spectrum.Length);
            Assert.Equal(2880, origin);
            static double Rise(int i) => Math.Pow(Math.Sin(Math.PI / 2 * Math.Clamp(i / 2880d, 0, 1)), 2);
            Complex field = 0;
            for (int i = ms * 48 - origin; i < 24000; i++)
            {
                double t = (double)i / rate;
                double h = (i == 0 ? 1 : 0) + sign * (20d / rate) * Math.Exp(-10*t) * Math.Sin(Math.Tau*20*t);
                double window = Rise(i + origin - ms*48) * Rise(23999 - i);
                field += h * window * Complex.FromPolarCoordinates(1, -Math.Tau * 14 * (i+origin) / 32768);
            }
            double error = (spectrum[14] - field).Magnitude / field.Magnitude;
            Assert.InRange(error, 0, ms >= 200 ? .06 : .17);
            checkedRows++;
        }
        sweep.Analyze(capture, inspect: Inspect);
        Assert.Equal(49, checkedRows);
    }
}
