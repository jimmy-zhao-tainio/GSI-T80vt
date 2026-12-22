using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class SpectralTests
{
    private const int Rate = 48000;

    private static float[] Tone(int n, double hz, double peak = 1) =>
        Enumerable.Range(0, n).Select(i => (float)(peak * Math.Sin(Math.Tau * hz * i / Rate))).ToArray();

    [Theory]
    [InlineData(256)]
    [InlineData(2048)]
    [InlineData(16384)]
    public void OneSidedDbfsUsesPeakAmplitudeAndDoesNotDoubleEndpoints(int n)
    {
        var db = new float[n / 2 + 1];
        Spectral.Analyze(Tone(n, 1500, .5), db);
        Assert.Equal(-6.0206, db[n / 32], 3);
        Assert.Equal(-12.0412, db[n / 32 + 1], 3);
        Assert.Equal(1500, Spectral.Fundamental(db, Rate), 3);
        var signal = Enumerable.Range(0, n).Select(i => i % 2 == 0 ? .75f : .25f).ToArray();
        Spectral.Analyze(signal, db);
        Assert.Equal(-6.0206, db[0], 3);
        Assert.Equal(-12.0412, db[^1], 3);
        Spectral.Analyze(new float[n], db);
        Assert.All(db, value => Assert.Equal(-144f, value));
        Assert.Equal(0, Spectral.Fundamental(db, Rate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.15)]
    public void StrongSecondAndThirdHarmonicsIdentifyThePitch(double first)
    {
        const int n = 4096;
        var a = Tone(n, 220, first);
        var b = Tone(n, 440, .4);
        var c = Tone(n, 660, .35);
        for (int i = 0; i < n; i++) a[i] += b[i] + c[i];
        var db = new float[n / 2 + 1];
        Spectral.Analyze(a, db);
        Assert.InRange(Spectral.Fundamental(db, Rate), 219.5, 220.5);
    }

    [Fact]
    public void FullBandReconstructsTheSelectionExceptForShortEdgeFades()
    {
        var random = new Random(24);
        var input = Enumerable.Range(0, 12011).Select(_ => random.NextSingle() - .5f).ToArray();
        var output = Spectral.Extract(input, Rate, 2048, 0, Rate / 2, 1);
        Assert.Equal(input.Length, output.Length);
        Assert.Equal(0, output[0]);
        Assert.Equal(0, output[^1]);
        for (int i = 240; i < input.Length - 240; i++)
            Assert.InRange(Math.Abs(input[i] - output[i]), 0, 1e-6f);
    }

    [Theory]
    [InlineData(.5)]
    [InlineData(1)]
    [InlineData(2)]
    public void TimeStretchKeepsAnOffBinToneAndRejectsAnUnselectedOne(double speed)
    {
        const int n = 32000;
        const double wanted = 443, rejected = 1770;
        var input = Tone(n, wanted, .4);
        var other = Tone(n, rejected, .5);
        for (int i = 0; i < n; i++) input[i] += other[i];
        var output = Spectral.Extract(input, Rate, 2048, 300, 600, speed);
        Assert.Equal((int)(n / speed), output.Length);

        // Independent synchronous detector on the middle half. A pitch
        // change or repeated phase discontinuities reduce its output.
        double Amplitude(double hz)
        {
            double x = 0, y = 0;
            for (int i = output.Length / 4; i < 3 * output.Length / 4; i++)
            {
                var (sin, cos) = Math.SinCos(Math.Tau * hz * i / Rate);
                x += output[i] * sin;
                y += output[i] * cos;
            }
            return 4 * Math.Sqrt(x * x + y * y) / output.Length;
        }

        Assert.InRange(Amplitude(wanted), .39, .41);
        Assert.InRange(Amplitude(rejected), 0, .002);
    }

    [Fact]
    public void InvalidSelectionsAndCancellationDoNotStartProcessing()
    {
        var data = new float[8192];
        Assert.Throws<ArgumentOutOfRangeException>(() => Spectral.Analyze(data.AsSpan(0, 5120), new float[2561]));
        Assert.Throws<ArgumentException>(() => Spectral.Analyze(data, new float[4096]));
        Assert.Throws<ArgumentException>(() => Spectral.Extract(data, Rate, 2048, 700, 500, 1));
        Assert.Throws<OperationCanceledException>(() =>
            Spectral.Extract(data, Rate, 2048, 0, 2000, .5, new CancellationToken(canceled: true)));
    }
}
