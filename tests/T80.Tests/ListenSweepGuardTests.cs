using System.Numerics;
using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenSweepGuardTests
{
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void GuardMovesRingingAwayFromFirstWaterfallBand(int rate)
    {
        var sweep = new ListenSweep(rate, startHz: 10);
        Assert.Equal(6 * rate, sweep.Signal.Length);
        Assert.InRange(sweep.Signal.Max(Math.Abs), .01584f, (float)Math.Pow(10, -36 / 20d));
        // Check the emitted chirp itself, independently of the analysis reference.
        double slope = Math.Log(sweep.High / 10) / 6;
        double phase = Math.Tau * 10 / slope * (Math.Exp(slope * .25) - 1);
        Assert.InRange(Math.Abs(sweep.Signal[rate / 4] - Math.Pow(10, -1.8) * Math.Sin(phase)), 0, 1e-8);
        var capture = new float[8 * rate];
        sweep.Signal.CopyTo(capture, rate * 3 / 5);
        var bands = sweep.Analyze(capture);
        Assert.Equal(20, bands[0].Hz);
        Assert.All(bands, x => Assert.InRange(Math.Abs(x.Db), 0, .001));
        Assert.Null(sweep.BassTailDb);
        double Drop(int row) => sweep.WaterfallDb[row][0] - sweep.WaterfallDb[0][0];
        Assert.InRange(Drop(20), -31, -27);
        Assert.InRange(Drop(40), -54, -48);
        Assert.InRange(Drop(60), -62, -55);
    }

    [Theory]
    [InlineData(44100, 0)]
    [InlineData(44100, 1)]
    [InlineData(48000, 2)]
    [InlineData(48000, 3)]
    public void MeasuredTwentyHertzModeTracksIndependentlyWindowedPressure(int rate, int quadrant)
    {
        // Unit feedthrough plus a damped 20 Hz mode with 100 ms time constant.
        // Generate the recording by oscillator recurrence, without FFT convolution.
        var sweep = new ListenSweep(rate, startHz: 10);
        var capture = new float[8 * rate];
        var pole = Complex.FromPolarCoordinates(Math.Exp(-10d / rate), Math.Tau * 20 / rate);
        var gain = Complex.FromPolarCoordinates(20d / rate, quadrant * Math.PI / 2);
        Complex state = 0;
        int lead = 3 * rate / 5;
        for (int i = 0; i + lead < capture.Length; i++)
        {
            double sample = i < sweep.Signal.Length ? sweep.Signal[i] : 0;
            state = pole * state + gain * sample;
            capture[i + lead] = (float)(sample + state.Real);
        }
        sweep.Analyze(capture);

        // Direct quadrature on the known unfiltered impulse. At these rates
        // LISTEN uses a 32768-point DFT. Integrate the partial bins at 20 Hz.
        const int n = 32768;
        int ramp = 60 * rate / 1000, end = rate / 2;
        double from = 20d * n / rate, to = from * Math.Pow(2, 1d / 24);
        double Fade(int i) => i >= ramp ? 1 : .5 - .5 * Math.Cos(Math.PI * i / ramp);
        double Power(int ms)
        {
            double power = 0;
            int first = (int)Math.Round(ms * rate / 1000d) - ramp;
            for (int k = (int)Math.Floor(from + .5); k < to + .5; k++)
            {
                Complex sum = 0;
                for (int i = Math.Max(first, 0); i < end; i++)
                {
                    double t = (double)i / rate;
                    double h = (i == 0 ? 1 : 0) + 20d / rate * Math.Exp(-10*t) *
                        Math.Cos(Math.Tau * 20*t + quadrant * Math.PI / 2);
                    sum += h * Fade(i-first) * Fade(end-1-i) *
                        Complex.FromPolarCoordinates(1, -Math.Tau * k*i / n);
                }
                double width = Math.Min(k+.5, to) - Math.Max(k-.5, from);
                power += width * sum.Magnitude * sum.Magnitude / k;
            }
            return power;
        }
        double initial = Power(0);
        for (int ms = 60; ms <= 300; ms += 5)
        {
            double observed = sweep.WaterfallDb[ms / 5][0] - sweep.WaterfallDb[0][0];
            double reference = 10 * Math.Log10(Power(ms) / initial);
            Assert.InRange(Math.Abs(observed - reference), 0, 1.6);
        }
    }
}
