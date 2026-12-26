using T80.Stl;
using Xunit;

namespace T80.Stl.Tests;

public sealed class StlViewTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.stl");

    private const string Triangle = """
        solid test
          facet normal 0 0 0
            outer loop
              vertex +1.0e0 0 0
              vertex 0 1 0
              vertex 0 0 0
            endloop
          endfacet
        endsolid test
        """;

    public void Dispose() => File.Delete(path);

    [Fact]
    public void WheelKeepsModelCenterAndAcceptsFractionalSteps()
    {
        var navigation = new ModelNavigation();
        navigation.Pan(24, -18);
        navigation.Zoom(.25);
        navigation.Zoom(.75);
        navigation.Zoom(double.NaN);
        Assert.Equal(Math.Exp(.10), navigation.Scale, 12);
        Assert.Equal(new System.Numerics.Vector2(24, -18), navigation.Offset);
        navigation.Zoom(1000);
        Assert.Equal(64d, navigation.Scale);
        navigation.Zoom(-1000);
        Assert.Equal(.05, navigation.Scale);
        navigation.Reset();
        Assert.Equal(1d, navigation.Scale);
        Assert.Equal(System.Numerics.Vector2.Zero, navigation.Offset);
    }

    private StlView Read(string text = Triangle)
    {
        File.WriteAllText(path, text);
        return StlView.Load(path);
    }

    private void WriteBinary(float firstX = 1)
    {
        using var output = new BinaryWriter(File.Create(path));
        output.Write("solid binary"u8);
        output.Write(new byte[80 - "solid binary".Length]);
        output.Write(1u);
        foreach (float n in new float[] { 0, 0, 0, firstX, 0, 0, 0, 1, 0, 0, 0, 0 })
            output.Write(n);
        output.Write((ushort)0xFFFF);
    }

    [Fact]
    public void BinaryWithSolidHeaderMatchesAscii()
    {
        using var text = Read();
        WriteBinary();
        using var binary = StlView.Load(path);
        Assert.Equal(1, binary.TriangleCount);
        Assert.Equal(Render(text), Render(binary));
    }

    [Fact]
    public void RenderedFacetFollowsOriginalLightAndGammaDuringOrbit()
    {
        using var view = Read();
        foreach (int dy in new[] { 0, 160 })
        {
            view.Orbit(0, dy);
            // The test triangle faces +Z. Apply the reference camera tilt
            // and pitch analytically, independent of the renderer matrices.
            double tilt = .35 - dy * .008;
            double diffuse = Math.Abs(Math.Cos(tilt) + .35 * Math.Sin(tilt))
                             / Math.Sqrt(1 + .35 * .35 + .2 * .2);
            int expected = (int)Math.Round(255 * Math.Pow(.62 + .32 * diffuse, 1.10));
            int brightest = Render(view).Max(pixel => Color.FromArgb(pixel).R);
            Assert.InRange(brightest, expected - 1, expected + 1);
        }
    }

    [Fact]
    public void MultipleAsciiSolidsAndReversedWindingRenderTheSameSurface()
    {
        using var single = Read();
        string reversed = Triangle.Replace("vertex 0 0 0", "vertex 1 0 0")
            .Replace("vertex +1.0e0 0 0", "vertex 0 0 0");
        using var both = Read(Triangle + "\n" + Triangle.ToUpperInvariant());
        Assert.Equal(2, both.TriangleCount);
        Assert.Equal(Render(single), Render(both));
        using var back = Read(reversed);
        Assert.Equal(Render(single), Render(back));
    }

    [Fact]
    public void InvalidCoordinatesAndBrokenSyntaxAreRejected()
    {
        foreach (var bad in new[]
        {
            "", "solid empty\nendsolid", Triangle.Replace("endloop", ""),
            Triangle.Replace("+1.0e0", "NaN"), Triangle.Replace("+1.0e0", "1e90"),
            Triangle.Replace("+1.0e0", "0"), Triangle + "\ninvalid",
            Triangle.Replace("facet normal", new string('x', 8192))
        })
            Assert.Throws<InvalidDataException>(() => Read(bad));
    }

    [Fact]
    public void DepthWinsRegardlessOfFacetOrder()
    {
        string raised = Triangle.Replace("vertex +1.0e0 0 0", "vertex 1 0 0.1")
            .Replace("vertex 0 1 0", "vertex 0 1 0.3")
            .Replace("vertex 0 0 0", "vertex 0 0 0.1");
        using var backFirst = Read(Triangle + "\n" + raised);
        using var frontFirst = Read(raised + "\n" + Triangle);
        Assert.Equal(Render(backFirst), Render(frontFirst));
    }

    [Fact]
    public void CoordinatesNormalizeAcrossStlUnitScales()
    {
        using var ordinary = Read();
        foreach (var scale in new[] { "1e-30", "1e30" })
        {
            using var scaled = Read(Triangle.Replace("+1.0e0", scale)
                .Replace("vertex 0 1 0", $"vertex 0 {scale} 0"));
            Assert.Equal(Render(ordinary), Render(scaled));
        }
    }

    [Fact]
    public void BinaryMustBeCompleteAndFinite()
    {
        WriteBinary(float.PositiveInfinity);
        Assert.Throws<InvalidDataException>(() => StlView.Load(path));
        WriteBinary();
        using (var file = File.OpenWrite(path))
            file.SetLength(133);
        Assert.Throws<InvalidDataException>(() => StlView.Load(path));
    }

    [Fact]
    public void OversizedFilesAreRejectedBeforeParsing()
    {
        using (var file = File.Create(path))
            file.SetLength(128L * 1024 * 1024 + 1);
        Assert.Throws<InvalidDataException>(() => StlView.Load(path));
    }

    [Fact]
    public void RenderIsMonochromeAndCameraChangesAreReversible()
    {
        using var view = Read();
        int[] initial = Render(view);
        int covered = initial.Count(pixel => pixel != Color.Black.ToArgb());
        Assert.InRange(covered, 500, initial.Length - 500);
        foreach (int pixel in initial)
        {
            Color color = Color.FromArgb(pixel);
            Assert.Equal(255, color.A);
            Assert.Equal(color.R, color.G);
            Assert.Equal(color.G, color.B);
        }
        Assert.Equal(initial, Render(view));
        view.Orbit(20, 50);
        Assert.False(initial.SequenceEqual(Render(view)));
        view.Reset();
        view.Pan(-17, 0);
        Assert.False(initial.SequenceEqual(Render(view)));
        view.Reset();
        view.Zoom(-3);
        Assert.True(Render(view).Count(pixel => pixel != Color.Black.ToArgb()) < covered);
        view.Reset();
        Assert.Equal(initial, Render(view));
    }

    [Fact]
    public void PartiallyOffscreenDrawRespectsHostClipAndRestoresIt()
    {
        using var view = Read();
        int[] full = Render(view);
        using var bitmap = new Bitmap(100, 100);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Red);
        Rectangle clip = new(10, 5, 80, 85);
        Rectangle bounds = new(-30, 20, 96, 96);
        graphics.SetClip(clip);
        view.Draw(graphics, bounds);
        Assert.Equal((RectangleF)clip, graphics.ClipBounds);
        for (int y = 0; y < 100; y++)
        for (int x = 0; x < 100; x++)
        {
            int expected = clip.Contains(x, y) && bounds.Contains(x, y)
                ? full[(y - bounds.Top) * bounds.Width + x - bounds.Left]
                : Color.Red.ToArgb();
            Assert.Equal(expected, bitmap.GetPixel(x, y).ToArgb());
        }
    }

    [Fact]
    public void ResizingReframesTheMeshAndDisposeReleasesTheSurface()
    {
        using var view = Read();
        int[] initial = Render(view);
        using var wide = new Bitmap(160, 96);
        using var graphics = Graphics.FromImage(wide);
        Rectangle bounds = new(0, 0, wide.Width, wide.Height);
        view.Draw(graphics, bounds);
        for (int y = 0; y < 96; y++)
        for (int x = 0; x < 96; x++)
            Assert.Equal(initial[y * 96 + x], wide.GetPixel(x + 32, y).ToArgb());
        Assert.Equal(initial, Render(view));

        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.Draw(graphics, bounds));
    }

    private static int[] Render(StlView view)
    {
        using var bitmap = new Bitmap(96, 96);
        using var graphics = Graphics.FromImage(bitmap);
        view.Draw(graphics, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        int[] result = new int[bitmap.Width * bitmap.Height];
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            result[y * bitmap.Width + x] = bitmap.GetPixel(x, y).ToArgb();
        return result;
    }
}
