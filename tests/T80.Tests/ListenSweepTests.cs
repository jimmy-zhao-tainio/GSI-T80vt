using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenSweepTests
{
    [Theory]
    [InlineData(48000, 20000)]
    [InlineData(44100, 19845)]
    [InlineData(8000, 3600)]
    public void DelayedAttenuatedCopyIsFlat(int rate, double high)
    {
        var sweep = new ListenSweep(rate);
        Assert.Equal(6 * rate, sweep.Signal.Length);
        Assert.Equal(high, sweep.High);
        Assert.Equal(0f, sweep.Signal[0]);
        Assert.Equal(0f, sweep.Signal[^1]);
        Assert.InRange(20 * Math.Log10(sweep.Signal.Max(Math.Abs)), -36.01, -35.999);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
            capture[i + rate + 31] = -.007f * sweep.Signal[i];
        var bands = sweep.Analyze(capture);
        Assert.Null(sweep.BassTailDb);
        Assert.All(sweep.Margins, margin => Assert.True(double.IsPositiveInfinity(margin)));
        Assert.Equal(5, sweep.Smoothed.Length);
        Assert.All(sweep.Smoothed, row => Assert.All(row, db => Assert.InRange(Math.Abs(db), 0, .02)));
        Assert.Equal(31, sweep.Decay.Length);
        Assert.All(sweep.Decay[0], db => Assert.Equal(0d, db));
        Assert.All(sweep.Decay.Skip(1), row => Assert.All(row, db => Assert.True(double.IsNaN(db))));
        Assert.Equal(61, sweep.WaterfallDb.Length);
        Assert.All(sweep.WaterfallDb, row => Assert.All(row, db => Assert.True(double.IsFinite(db))));
        Assert.Equal(20, bands[0].Hz);
        Assert.Equal(high, bands[^1].Hz);
        Assert.All(bands, b => Assert.InRange(Math.Abs(b.Db), 0, .02));
    }

    [Fact]
    public void FineWindowResolvesANotchLostToBroadSmoothing()
    {
        const int rate = 48000, delay = 216;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
        {
            capture[i + rate] += sweep.Signal[i];
            capture[i + rate + delay] += sweep.Signal[i];
        }
        var bands = sweep.Analyze(capture);
        int bin = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - 1000)));
        Assert.Equal(bands.Select(b => b.Db), sweep.Smoothed[2]);
        Assert.True(sweep.Smoothed[3][bin] < sweep.Smoothed[2][bin] - 4);
        Assert.True(sweep.Smoothed[3][bin] < sweep.Smoothed[0][bin] - 10);
        // H(f) = 1 + exp(-i 2 pi f delay). Average its exact power
        // over log frequency, independent of the FFT implementation.
        double centre = bands[bin].Hz;
        double[] widths = [1d / 3, 1d / 6, 1d / 12, 1d / 24, 1d / 12 + Math.Log2(centre / 250) / 16];
        for (int i = 0; i < widths.Length; i++)
        {
            double power = Enumerable.Range(0, 1024).Average(k =>
            {
                double hz = centre * Math.Pow(2, widths[i] * ((k + .5) / 1024 - .5));
                return 2 + 2 * Math.Cos(Math.Tau * hz * delay / rate);
            });
            double expected = 10 * Math.Log10(power) - sweep.MedianDb;
            Assert.InRange(Math.Abs(sweep.Smoothed[i][bin] - expected), 0, .1);
        }
        Assert.Equal(sweep.Smoothed[2][0], sweep.Smoothed[4][0]);
        Assert.Equal(sweep.Smoothed[0][^1], sweep.Smoothed[4][^1]);
    }

    [Fact]
    public void NarrowBandCanFailItsOwnNoiseGateEvenWhenFineCentreIsValid()
    {
        const int rate = 8000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        sweep.Signal.CopyTo(capture, rate);
        for (int i = 0; i < capture.Length; i++)
            capture[i] += .00042f * (float)Math.Sin(1000 * Math.Tau * i / rate);
        var bands = sweep.Analyze(capture);
        int bin = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - 1000)));
        Assert.InRange(sweep.Margins[bin], 10, 13);
        Assert.True(double.IsFinite(bands[bin].Db));
        Assert.True(double.IsNaN(sweep.Smoothed[3][bin]));
    }

    [Fact]
    public void FiveMillisecondEchoMakesNotchAt100HzAndPeakAt200Hz()
    {
        const int rate = 16000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
        {
            capture[i + rate] += sweep.Signal[i];
            capture[i + rate + rate / 200] += .5f * sweep.Signal[i];
        }
        var bands = sweep.Analyze(capture);
        double Gain(double hz) => bands.MinBy(b => Math.Abs(b.Hz - hz)).Db;
        Assert.InRange(Gain(200) - Gain(100), 9.40, 9.55);
        Assert.Equal(bands.Select(b => b.Db), sweep.WaterfallDb[0]);
        Assert.InRange(bands.Where(b => b.Hz < 200).MinBy(b => b.Db).Hz, 98, 102);
    }

    [Fact]
    public void SustainedHumLeavesAGapAtItsFrequency()
    {
        const int rate = 8000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        sweep.Signal.CopyTo(capture, rate);
        for (int i = 0; i < capture.Length; i++)
            capture[i] += .003f * (float)Math.Sin(60 * Math.Tau * i / rate);
        var bands = sweep.Analyze(capture);
        int hum = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - 60)));
        Assert.True(double.IsNaN(bands[hum].Db));
        Assert.All(sweep.Decay, row => Assert.True(double.IsNaN(row[hum])));
        Assert.All(sweep.WaterfallDb, row => Assert.True(double.IsNaN(row[hum])));
        Assert.All(sweep.Smoothed, row => Assert.True(double.IsNaN(row[hum])));
        Assert.True(sweep.Margins[hum] < 10);
        int next = Array.FindIndex(bands, hum, point => double.IsFinite(point.Db));
        Assert.True(sweep.Margins[next] > 10);
        Assert.True(double.IsFinite(sweep.Smoothed[0][next]));
        Assert.True(double.IsFinite(bands.MinBy(b => Math.Abs(b.Hz - 150)).Db));
    }

    [Theory]
    [InlineData(8000, .5)]
    [InlineData(48000, -.25)]
    public void LateEchoReportsEnergyRatioRegardlessOfPolarity(int rate, double gain)
    {
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
        {
            capture[i + rate] += sweep.Signal[i];
            capture[i + rate + 150 * rate / 1000] += (float)gain * sweep.Signal[i];
        }
        var bands = sweep.Analyze(capture);
        Assert.NotNull(sweep.BassTailDb);
        double expected = 20 * Math.Log10(Math.Abs(gain));
        Assert.InRange(sweep.BassTailDb.Value, expected - .2, expected + .2);
        foreach (int hz in new[] { 80, 320, 1000 })
        {
            int b = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - hz)));
            int peak = Enumerable.Range(1, 30).MaxBy(row => sweep.Decay[row][b]);
            Assert.Equal(15, peak);
            Assert.InRange(sweep.Decay[peak][b], expected - .2, expected + .2);
        }
        Assert.Throws<IOException>(() => sweep.Analyze([]));
        Assert.Empty(sweep.Decay);
        Assert.Empty(sweep.WaterfallDb);
        Assert.Empty(sweep.Smoothed);
        Assert.Empty(sweep.Margins);
        Assert.Null(sweep.BassTailDb);
    }

    [Fact]
    public void WaterfallKeepsALateEchoUntilTheMovingEdgePassesIt()
    {
        const int rate = 48000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        for (int i = 0; i < sweep.Signal.Length; i++)
        {
            int at = rate + 139 + i;
            capture[at] += .2f * sweep.Signal[i];
            capture[at + rate * 150 / 1000] += .05f * sweep.Signal[i];
        }
        var bands = sweep.Analyze(capture);
        int b = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - 1000)));
        double At(int ms) => sweep.WaterfallDb[ms / 5][b] + sweep.MedianDb;
        double echo = 20 * Math.Log10(.05);
        Assert.InRange(At(75), echo - .3, echo + .3);
        Assert.InRange(At(150), echo - .3, echo + .3);
        // Halfway through the 60 ms raised cosine, amplitude is halved.
        Assert.InRange(At(180), echo - 6.3, echo - 5.7);
        Assert.True(At(240) < echo - 50);
    }

    [Fact]
    public void NarrowResonanceDecaysAtTheInjectedRate()
    {
        const int rate = 16000, frequency = 90;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        // Add an exponential mode with a 100 ms amplitude time constant.
        double pole = Math.Exp(-10d / rate);
        double a = 2 * pole * Math.Cos(Math.Tau * frequency / rate);
        double recent = 0, prior = 0;
        for (int i = rate; i < capture.Length; i++)
        {
            double sample = i - rate < sweep.Signal.Length ? sweep.Signal[i - rate] : 0;
            double mode = a * recent - pole * pole * prior + .00008 * sample;
            capture[i] = (float)(sample + mode);
            prior = recent;
            recent = mode;
        }
        var bands = sweep.Analyze(capture);
        int b = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - frequency)));
        Assert.InRange(sweep.Decay[20][b] - sweep.Decay[10][b], -9, -8.4);
        Assert.InRange(sweep.Decay[30][b] - sweep.Decay[20][b], -9, -8.4);
    }

    private static MicCalibration Calibration(string text)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text);
            return MicCalibration.Read(path);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("20 1\n160 0")]
    [InlineData("21 1\n20000 0")]
    [InlineData("20 1\n20 2\n20000 0")]
    [InlineData("20 1\n500 2\n200 1\n20000 0")]
    [InlineData("20 61\n20000 0")]
    [InlineData("20 0,25\n20000 0")]
    [InlineData("20 NaN\n20000 0")]
    [InlineData("20 1 bad\n20000 0")]
    [InlineData("20 1 0 0\n20000 0")]
    public void InvalidOrPartialCalibrationIsRejected(string text) =>
        Assert.Throws<IOException>(() => Calibration(text));

    [Fact]
    public void MicCorrectionInterpolatesDbOnLogHzIgnoringSensitivityAndPhase()
    {
        var mic = Calibration("\"Sens Factor = -1.5dB, SERNO: 12345\"\n# test\n20, +6, 90\n2000\t-2\t-90\n20000 0");
        var spectrum = Enumerable.Repeat(System.Numerics.Complex.ImaginaryOne, 48000).ToArray();
        mic.Correct(spectrum, 48000, default);
        foreach (var (hz, db) in new[] { (20, 6), (200, 2), (2000, -2), (20000, 0) })
        {
            Assert.Equal(0, spectrum[hz].Real);
            Assert.Equal(-db, 20 * Math.Log10(spectrum[hz].Imaginary), 9);
            Assert.Equal(spectrum[hz], spectrum[^hz]);
        }
    }

    [Theory]
    [InlineData("20 6\n20000 0",6)]
    [InlineData("10 2\n20 6\n20000 0",2)]
    public void GuardUsesAvailableMicCalibrationAndHoldsTheFirstGain(string curve,int gain)
    {
        var spectrum = Enumerable.Repeat(System.Numerics.Complex.One, 48000).ToArray();
        Calibration(curve).Correct(spectrum, 48000, default, 10);
        Assert.Equal(1, spectrum[9].Real);
        Assert.Equal(-gain, 20 * Math.Log10(spectrum[10].Real), 9);
        Assert.Equal(spectrum[10], spectrum[^10]);
        Assert.Equal(-6, 20 * Math.Log10(spectrum[20].Real), 9);
    }

    [Fact]
    public void CalibratedTakeRestoresKnownFlatResponseWithoutAlteringAudio()
    {
        // Independent, zero-phase mic response from a symmetric three-tap
        // FIR. Tabulate its exact gain at closely spaced calibration points.
        const int rate = 48000;
        var curve = Enumerable.Range(1, 1000).Select(i =>
        {
            int hz = i * 20;
            double db = 20 * Math.Log10(.75 + .25 * Math.Cos(Math.Tau * hz / rate));
            return FormattableString.Invariant($"{hz} {db:F9}");
        });
        var mic = Calibration("Sens Factor = +2 dB\n" + string.Join('\n', curve));
        var raw = new ListenSweep(rate);
        var calibrated = new ListenSweep(rate, mic);
        Assert.Equal(raw.Signal, calibrated.Signal);
        var capture = new float[8 * rate];
        for (int i = 0; i < raw.Signal.Length; i++)
        {
            capture[i + rate - 1] += .125f * raw.Signal[i];
            capture[i + rate] += .75f * raw.Signal[i];
            capture[i + rate + 1] += .125f * raw.Signal[i];
        }
        var original = capture.ToArray();
        var measured = raw.Analyze(capture);
        Assert.True(measured[^1].Db < -5);
        var corrected = calibrated.Analyze(capture);
        Assert.All(corrected, point => Assert.InRange(Math.Abs(point.Db), 0, .002));
        Assert.Null(calibrated.BassTailDb);
        Assert.Equal(original, capture);
    }

    [Fact]
    public void CalibrationCorrectsTheImpulseUsedForBassAndDecay()
    {
        const int rate = 8000, spacing = rate / 400;
        var source = new ListenSweep(rate);
        var room = new float[8 * rate];
        // An early pulse, then a later pair that cancels at 200 Hz.
        for (int i = 0; i < source.Signal.Length; i++)
        {
            room[i + rate] += source.Signal[i];
            int late = i + rate + 150 * rate / 1000;
            room[late] += .25f * source.Signal[i];
            room[late + spacing] += .25f * source.Signal[i];
        }
        var observed = new float[room.Length];
        for (int i = spacing; i < room.Length - spacing; i++)
            observed[i] = .75f * room[i] + .125f * (room[i - spacing] + room[i + spacing]);
        var mic = Calibration(string.Join('\n', Enumerable.Range(1, 4000).Select(i =>
        {
            int hz = 5 * i;
            double db = 20 * Math.Log10(.75 + .25 * Math.Cos(Math.Tau * hz / 400));
            return FormattableString.Invariant($"{hz} {db:F9}");
        })));
        var raw = new ListenSweep(rate);
        var corrected = new ListenSweep(rate, mic);
        var bands = source.Analyze(room);
        raw.Analyze(observed);
        corrected.Analyze(observed);
        double expected = source.BassTailDb!.Value;
        Assert.True(Math.Abs(raw.BassTailDb!.Value - expected) > .5);
        Assert.InRange(Math.Abs(corrected.BassTailDb!.Value - expected), 0, .01);
        int column = Array.IndexOf(bands, bands.MinBy(b => Math.Abs(b.Hz - 170)));
        Assert.InRange(Math.Abs(corrected.Decay[15][column] - source.Decay[15][column]), 0, .01);
    }

    [Fact]
    public void BadTakesDoNotReturnACurve()
    {
        const int rate = 8000;
        var sweep = new ListenSweep(rate);
        var capture = new float[8 * rate];
        Assert.Throws<IOException>(() => sweep.Analyze(capture));
        var rng = new Random(11);
        for (int i = rate; i < 7 * rate; i++) capture[i] = .01f * (rng.NextSingle() - .5f);
        Assert.Throws<IOException>(() => sweep.Analyze(capture));
        sweep.Signal.CopyTo(capture, rate);
        capture[rate * 2] = -1;
        Assert.Throws<IOException>(() => sweep.Analyze(capture));
        Assert.Throws<OperationCanceledException>(() => sweep.Analyze(capture, new CancellationToken(true)));
    }
}
