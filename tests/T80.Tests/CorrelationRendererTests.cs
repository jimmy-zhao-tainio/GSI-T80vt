using T80.Correlation;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

public sealed class CorrelationRendererTests(ITestOutputHelper log)
{
    private const int Black = unchecked((int)0xff000000);

    [Fact]
    public void WeightedDiceIncludesHighBitsAndIgnoresAbsentChannels()
    {
        const ulong high = 1UL << 63;
        var a = new Fingerprint(high | 1, 7, 0, 0);
        var b = new Fingerprint(high | 6, 1, 0, 3);
        // 2/5 and 2/4, one absent pair, and an unmatched names channel.
        Assert.Equal(.14f, CorrelationRenderer.Score(a, b, new(1, 2, 3, 7)), 6);
        Assert.Equal(.4f, CorrelationRenderer.Score(a, b, new(1, 0, 0, 0)), 6);
        Assert.Equal(0f, CorrelationRenderer.Score(a, b, new(0, 0, 0, 5)));
        Assert.Equal(1f, CorrelationRenderer.Score(a, a, new(1, 1, 1, 1)));
        Assert.Equal(1f, CorrelationRenderer.Score(default, default, Weights.Structure));
    }

    [Fact]
    public void TableBinsAreOrderedRoundHalfUpAndCountAbsentPairsAsEqual()
    {
        var a = new Fingerprint(1, 1, 0, 1);
        var b = new Fingerprint(0x7fffffff, 2, 0, 3);
        // Dice*8 = (0.5, 0, 8, 16/3) maps to (1, 0, 8, 5).
        var table = new byte[6561];
        table[806] = 192;
        var recipe = new Weights(1, 3, 5, 7, table);
        Assert.Equal(192f / 255, CorrelationRenderer.Score(a, b, recipe));
        Assert.Equal(0, CorrelationRenderer.Score(a, a, recipe));
        using var renderer = new CorrelationRenderer();
        var result = new int[4];
        renderer.Render(result, new(2, 2), [a, b], [a, b], recipe, 0, 0, 1, 1);
        int hit = Black | (int)Math.Round(255 * Math.Pow(192d / 255, 1.7)) * 0x010101;
        Assert.Equal(new[] { Black, hit, hit, Black }, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ZoomPanResizeAndChangingCurvesMatchEveryPixel(bool software)
    {
        var random = new Random(3475);
        ulong Mask() => (ulong)random.NextInt64() | ((ulong)random.Next(2) << 63);
        Fingerprint[] Axis(int n) => Enumerable.Range(0, n).Select(i => i % 11 == 0 ? default :
            new Fingerprint(Mask(), Mask(), i % 4 == 1 ? 0 : Mask(), Mask())).ToArray();
        Fingerprint[] x = Axis(470), y = Axis(295);
        using var renderer = new CorrelationRenderer(software);
        var curve = new byte[6561];
        random.NextBytes(curve);
        var custom = new Weights(0, 0, 0, 0, curve);
        Check(new(31, 25), new(1, 4, 5, 6), -1.5, -2.01, .5, 2.5);
        Check(new(31, 25), custom, 1.5, 20.25, 2, .375);
        Array.Reverse(curve);
        Check(new(31, 25), custom, 1.5, 20.25, 2, .375);
        Check(new(371, 231), new(9, 2, 1, 4), 13, -2, 1.3125, 1.5);
        Check(new(1, 1), Weights.Structure, 0, 0, 1, 1);
        log.WriteLine(renderer.Accelerated ? "OpenGL" : renderer.FallbackReason!);
        if (software) Assert.False(renderer.Accelerated);

        void Check(Size size, Weights weights, double left, double top, double stepX, double stepY)
        {
            int[] pixels = new int[size.Width * size.Height + 1];
            renderer.Render(pixels, size, x, y, weights, left, top, stepX, stepY);
            Assert.Equal(0, pixels[^1]);
            for (int row = 0; row < size.Height; row++)
            for (int col = 0; col < size.Width; col++)
            {
                int i = (int)Math.Floor(left + (col + .5) * stepX);
                int j = (int)Math.Floor(top + (row + .5) * stepY);
                int actual = pixels[row * size.Width + col];
                if ((uint)i >= x.Length || (uint)j >= y.Length)
                {
                    Assert.Equal(Black, actual);
                    continue;
                }
                float score = CorrelationRenderer.Score(x[i], y[j], weights);
                int expected = (int)Math.Round(255 * Math.Pow(score, 1.7));
                int gray = actual & 255;
                Assert.Equal(Black | gray * 0x010101, actual);
                Assert.InRange(gray, expected - 1, expected + 1);
            }
        }
    }

    [Fact]
    public void LargeSourceAtDeepZoomPreservesPixelCentreBoundariesAndCallerMemory()
    {
        var x = new Fingerprint[250_003];
        x[^2] = new(0x8000000000000000, 0, 0, 0);
        using var renderer = new CorrelationRenderer();
        var pixels = new int[6];
        renderer.Render(pixels, new(3, 2), x, [x[^2]], Weights.Structure,
            250_000.9985, 0, .001, 1);
        Assert.Equal(new[] { Black, -1, -1, Black, Black, Black }, pixels);
        Assert.Throws<ArgumentException>(() => renderer.Render(pixels, new(4, 2), x, x,
            Weights.Structure, 0, 0, 1, 1));
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => renderer.Render(pixels, new(2, 2), x, x,
            Weights.Structure, 0, 0, 1, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GainCanRecoverSubByteDetailAndSaturateHighlightsWithoutChangingScores(bool software)
    {
        using var renderer = new CorrelationRenderer(software);
        Fingerprint reference = new(0xffffffff, 0, 0, 0);
        Fingerprint[] points = [new(0xffffffff00000000, 0, 0, 0), new(0xfffffffe00000001, 0, 0, 0),
            new(0xffff00000000ffff, 0, 0, 0), reference];
        var weights = new Weights(1, 0, 0, 0);
        var output = new int[4];
        int[] Frame(double db)
        {
            renderer.Render(output, new(4, 1), points, [reference], weights, 0, 0, 1, 1, db);
            return output.Select(p => p & 255).ToArray();
        }
        int[] baseline = Frame(0);
        Assert.Equal(0, baseline[0]);
        Assert.Equal(1, baseline[1]);
        Assert.InRange(baseline[2], 78, 79);
        Assert.Equal(255, baseline[3]);
        int[] high = Frame(20);
        Assert.Equal(0, high[0]);
        Assert.Equal((int)Math.Round(2550 * Math.Pow(1d / 32, 1.7)), high[1]);
        Assert.Equal(255, high[2]);
        Assert.Equal(255, high[3]);
        Assert.InRange(Frame(-20)[3], 25, 26);
        Assert.Equal(baseline, Frame(0));
        Assert.Equal(1f / 32, CorrelationRenderer.Score(points[1], reference, weights));
        log.WriteLine(renderer.Accelerated ? "OpenGL" : renderer.FallbackReason!);
    }
}
