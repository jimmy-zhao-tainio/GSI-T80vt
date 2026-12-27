using T80.Audio;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

// Only the two sample streams and their clock cross the inference boundary.
// Frequencies, damping, phase, arrival and even the number of modes stay here.
public sealed class ModeInferenceTests(ITestOutputHelper log)
{
    private readonly record struct Tone(double Hz, double Alpha, double Amplitude, double Phase);

    // Independent six-second log chirp with a 40 ms end taper and -36 dBFS peak.
    private static float[] Drive(int rate, int start)
    {
        var samples = new float[6 * rate];
        double ratio = Math.Min(20000, .45 * rate) / start;
        double scale = Math.Tau * start * 6 / Math.Log(ratio);
        for (int i = 0; i < samples.Length; i++)
        {
            double phase = scale * (Math.Pow(ratio, (double)i / samples.Length) - 1);
            double edge = Math.Min(i, samples.Length - 1 - i) / (.04 * rate);
            double window = Math.Sin(Math.PI / 2 * Math.Min(1, edge));
            samples[i] = (float)(Math.Pow(10, -1.8) * window * window * Math.Sin(phase));
        }
        return samples;
    }

    private ModeFit Measure(int rate, int start, int lead, double direct, Tone[] tones,
        double noiseRms = 0, (int Offset, double Gain)[]? echoes = null)
    {
        var input = Drive(rate, start);
        var pressure = new double[8 * rate];
        for (int i = 0; i < input.Length; i++)
            pressure[lead + i] = direct * input[i];
        if (echoes != null)
            foreach (var (delay, gain) in echoes)
                for (int i = 0; i < input.Length; i++)
                    pressure[lead + delay + i] += gain * input[i];

        // Real second-order recurrence for h[n] = (A/fs) exp(-alpha t)
        // sin(2 pi f t + phase), including the nonzero n=0 sample.
        foreach (var tone in tones)
        {
            double r = Math.Exp(-tone.Alpha / rate), angle = Math.Tau * tone.Hz / rate;
            double b0 = tone.Amplitude / rate * Math.Sin(tone.Phase);
            double b1 = tone.Amplitude / rate * r * Math.Sin(angle - tone.Phase);
            double a1 = 2 * r * Math.Cos(angle), a2 = -r * r;
            double previous = 0, older = 0, lastInput = 0;
            for (int i = 0; lead + i < pressure.Length; i++)
            {
                double x = i < input.Length ? input[i] : 0;
                double y = b0 * x + b1 * lastInput + a1 * previous + a2 * older;
                pressure[lead + i] += y;
                older = previous;
                previous = y;
                lastInput = x;
            }
        }

        var random = new Random(7103 + lead);
        var recording = new float[pressure.Length];
        for (int i = 0; i < pressure.Length; i++)
            recording[i] = (float)(pressure[i] + noiseRms * Math.Sqrt(12) * (random.NextDouble() - .5));

        var fit = ModeInference.Estimate(input, recording, rate);
        double delayError = fit.DelayMs * rate / 1000 - lead;
        log.WriteLine($"{rate} Hz, start {start} Hz, arrival {lead}, direct {direct:F4}, noise RMS {noiseRms:G3}");
        log.WriteLine($"{fit.Reason}  count {fit.Modes.Length}, residual {fit.ResidualDb:F2} dB, " +
            $"arrival error {delayError:G5} samples, direct error {fit.Direct - direct:G5}");
        if (fit.Conclusive && tones.Length != 0)
        {
            Assert.InRange(Math.Abs(delayError), 0, .1);
            Assert.InRange(Math.Abs(fit.Direct - direct), 0, .005);
        }
        return fit;
    }

    private void Check(ModeFit fit, Tone[] truth, double tolerance = 1)
    {
        Assert.True(fit.Conclusive, fit.Reason);
        Assert.Equal(truth.Length, fit.Modes.Length);
        foreach (var (target, observed) in truth.OrderBy(t => t.Hz).Zip(fit.Modes.OrderBy(m => m.Hz)))
        {
            double hz = observed.Hz - target.Hz, alpha = observed.Alpha - target.Alpha;
            double gain = observed.Amplitude / target.Amplitude - 1;
            double angle = Math.IEEERemainder(observed.Phase - target.Phase, Math.Tau);
            log.WriteLine($"Truth {target.Hz:F5} Hz, {target.Alpha:F5}/s, A {target.Amplitude:F4}, " +
                $"phase {target.Phase:F4} rad. Errors {hz:G5} Hz, {alpha:G5}/s, {gain:P4}, {angle:G5} rad");
            Assert.InRange(Math.Abs(hz), 0, .06 * tolerance);
            Assert.InRange(Math.Abs(alpha), 0, .5 * tolerance);
            Assert.InRange(Math.Abs(gain), 0, .05 * tolerance);
            Assert.InRange(Math.Abs(angle), 0, .08 * tolerance);
        }
    }

    [Theory]
    [InlineData(10, 1)]
    [InlineData(10, -1)]
    [InlineData(20, 1)]
    [InlineData(20, -1)]
    public void RecoversBothPolaritiesAtTheWaterfallBoundary(int start, int sign)
    {
        Tone[] truth = [new(20, 10, 20, sign > 0 ? 0 : Math.PI)];
        var fit = Measure(48000, start, 28800, 1, truth);
        Check(fit, truth);
        var mode = Assert.Single(fit.Modes);
        Assert.InRange(mode.TauMs, 99.99, 100.01);
        Assert.InRange(mode.DbPerSecond, -86.87, -86.85);
        Assert.InRange(mode.T60Ms, 690.77, 690.78);
        Assert.True(fit.ResidualDb < -90);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RecoversHiddenModesAcrossTheSearchBand(int index)
    {
        var rng = new Random(64519 + index);
        int rate = index % 2 == 0 ? 8000 : 16000;
        int lead = rng.Next(rate / 2, 7 * rate / 10);
        double direct = (.55 + .7 * rng.NextDouble()) * (index % 3 == 1 ? -1 : 1);
        double hz = index switch { 0 => 18, 6 => 180, _ => 18 + (index + rng.NextDouble()) * 162 / 7 };
        double alpha = index switch { 2 => 4, 5 => 35, _ => 4 + 31 * rng.NextDouble() };
        double strength = (.6 + 2.4 * rng.NextDouble()) * alpha;
        Tone[] truth = [new(hz, alpha, strength, Math.Tau * (rng.NextDouble() - .5))];
        Check(Measure(rate, index % 2 == 0 ? 10 : 20, lead, direct, truth), truth);
    }

    [Fact]
    public void RecoversAWeakerModeInBroadbandNoise()
    {
        Tone[] truth = [new(83.714, 11.6, 4.7, -1.14)];
        Check(Measure(16000, 10, 9143, .92, truth, noiseRms: .00003), truth, tolerance: 2);
    }

    [Fact]
    public void SeparatesTwoModesWithoutBeingGivenTheirCount()
    {
        Tone[] truth = [new(133.07, 23.7, 42, -2.32), new(37.39, 6.7, 10.1, .53)];
        Check(Measure(16000, 20, 10493, 1.07, truth), truth);
    }

    [Fact]
    public void CloseOpposingModesMustNotBecomeOneConfidentEstimate()
    {
        // Within one linewidth, with distinct residues and a visible beat.
        Tone[] truth = [new(63.05, 10, 21, .26), new(64.12, 11, 19, -2.74)];
        var fit = Measure(16000, 10, 9171, 1, truth, noiseRms: .00003);
        if (fit.Conclusive) Check(fit, truth, tolerance: 2);
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(fit.Reason));
            Assert.Empty(fit.Modes);
        }
    }

    [Fact]
    public void NoisyClosePairCanPassTheGlobalNoiseBudgetAsASingleMode()
    {
        // A single pole near 38.47 Hz passes the overall residual budget.
        // Splitting that pole predicts unseen signed residuals better.
        Tone[] truth = [new(38.12844, 28.95984, 37.42429, 2.96647),
                        new(39.36323, 31.56810, 23.21437, -2.81590)];
        var fit = Measure(8000, 20, 5340, -.8523274, truth, noiseRms: .000058);
        Assert.False(fit.Conclusive);
        Assert.Empty(fit.Modes);
    }

    [Fact]
    public void AThirdStrongModeIsOutsideTheModel()
    {
        Tone[] truth = [new(24.8, 8, 8, .53), new(82.01, 20, 21, .3), new(106, 19, 30, -1.6)];
        var fit = Measure(16000, 10, 8500, .66, truth);
        Assert.False(fit.Conclusive);
        Assert.Empty(fit.Modes);
        Assert.NotEmpty(fit.Bins);
        Assert.All(fit.Bins, b => Assert.InRange((b.Predicted - fit.Direct).Magnitude, 0, 1e-12));
    }

    [Fact]
    public void SilenceClippingAndCancellationStayDistinctFromEmptySpace()
    {
        var input = Drive(8000, 20);
        var silent = new float[64000];
        var fit = ModeInference.Estimate(input, silent, 8000);
        Assert.False(fit.Conclusive);
        Assert.Equal("NO ARRIVAL", fit.Reason);
        silent[30] = 1;
        Assert.Equal("CLIPPING", ModeInference.Estimate(input, silent, 8000).Reason);
        Assert.Throws<OperationCanceledException>(() =>
            ModeInference.Estimate(input, silent, 8000, token: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(1.0, false)]
    [InlineData(-.78, false)]
    [InlineData(.91, true)]
    public void ADirectPathAndDiscreteEchoesHaveNoDampedModes(double direct, bool reflections)
    {
        var fit = Measure(8000, 10, 4651, direct, [],
            echoes: reflections ? [(337, .31), (709, -.18)] : null);
        Assert.Empty(fit.Modes);
        Assert.Equal(!reflections, fit.Conclusive);
        if (!reflections)
        {
            Assert.InRange(Math.Abs(fit.Direct - direct), 0, 1e-6);
            Assert.InRange(Math.Abs(fit.DelayMs * 8 - 4651), 0, .001);
        }
    }
}
