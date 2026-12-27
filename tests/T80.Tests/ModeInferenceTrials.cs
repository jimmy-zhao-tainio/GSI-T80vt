using System.Numerics;
using T80.Audio;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

// Seed 812022 was used to develop the split challenge. 58231097 is a
// separate set at twice the rate. Keep generator order stable for replay.
public sealed class ModeInferenceTrials(ITestOutputHelper log)
{
    private enum Case { Free, Echo, Single, NoisySingle, Separated, Overlap, Three }

    [Theory]
    [InlineData(812022, 8000, 40, .0001)]
    [InlineData(58231097, 16000, 24, .00022)]
    public void BlindTrials(int seed, int rate, int trials, double noise)
    {
        bool full = Environment.GetEnvironmentVariable("T80_INFERENCE_TRIALS") == "full";
        var random = new Random(seed);
        double Draw(double low, double high) => low + (high - low) * random.NextDouble();
        foreach (var kind in Enum.GetValues<Case>())
        {
            var counts = new Dictionary<string, int>();
            for (int k = 0; k < trials; k++)
            {
                int delay = random.Next(3 * rate / 10, rate == 8000 ? 6400 : 11500);
                var drive = SweepSignal.Create(rate, out _, random.Next(2) == 1 ? 20 : 10);
                double direct = Draw(.22, 1.3) * (random.Next(2) == 0 ? -1 : 1);
                var pressure = new double[8 * rate];
                var truth = new List<(double Hz, double Alpha)>();
                for (int i = 0; i < drive.Length; i++) pressure[delay + i] = direct * drive[i];
                int n = kind switch
                {
                    Case.Single or Case.NoisySingle => 1,
                    Case.Separated or Case.Overlap => 2,
                    Case.Three => 3,
                    _ => 0
                };
                for (int m = 0; m < n; m++)
                {
                    double f = Draw(16, 199);
                    if (m > 0 && kind == Case.Overlap) f = truth[0].Hz + Draw(.5, 1.3);
                    else while (truth.Any(x => Math.Abs(x.Hz - f) < 20)) f = Draw(16, 199);
                    double alpha = Draw(5, 32), amplitude = Draw(.5, 2.1) * alpha, phase = Draw(-Math.PI, Math.PI);
                    truth.Add((f, alpha));
                    var p = Complex.FromPolarCoordinates(Math.Exp(-alpha / rate), Math.Tau * f / rate);
                    var residue = Complex.FromPolarCoordinates(amplitude / rate, phase);
                    Complex state = 0;
                    for (int i = delay; i < pressure.Length; i++)
                    {
                        state = p * state + (i - delay < drive.Length ? residue * drive[i - delay] : 0);
                        pressure[i] += state.Imaginary;
                    }
                }
                if (kind == Case.Echo)
                {
                    double echo = Draw(.02, .4);
                    int gap = random.Next(8, 1000);
                    for (int i = 0; i < drive.Length; i++) pressure[delay + gap + i] += drive[i] * echo;
                }
                var tape = Array.ConvertAll(pressure, v => (float)(v + (kind == Case.Single ? 0 : Draw(-noise, noise))));
                if (!full && k != 0) continue; // One example per class on an ordinary test run.

                var fit = ModeInference.Estimate(drive, tape, rate);
                counts[fit.Reason] = counts.GetValueOrDefault(fit.Reason) + 1;
                bool expected = kind is Case.Free or Case.Single or Case.NoisySingle or Case.Separated;
                Assert.True(fit.Conclusive == expected, $"{seed} {kind} {k} returned {fit.Reason}");
                Assert.Equal(expected ? n : 0, fit.Modes.Length);
                foreach (var (found, actual) in fit.Modes.Zip(truth.OrderBy(x => x.Hz)))
                {
                    Assert.InRange(Math.Abs(found.Hz - actual.Hz), 0, .2);
                    Assert.InRange(Math.Abs(found.Alpha / actual.Alpha - 1), 0, .15);
                }
            }
            log.WriteLine($"{kind} {string.Join(" ", counts)}");
        }
    }
}
