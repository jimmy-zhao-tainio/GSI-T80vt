using T80.Lisp;
using Xunit;
using Panel = T80.Lisp.Panel;

namespace T80.Tests;

public sealed class ScopeRendererTests
{
    private static Panel Scope(params ScopeLayer[] layers) =>
        new("scope", Width: 32, Height: 16, Name: "beam", Layers: layers);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SubpixelTraceKeepsItsWidthAndIntensityAcrossResizes(bool software)
    {
        using var renderer = new ScopeRenderer(software);
        var scene = Scope(new ScopeLayer([1, 0, 3.25f, 32, 3.25f, 1], Intensity: .8f, Width: 1));
        var pixels = renderer.Render(scene, new Size(32, 16), 0);
        // Pixel centers 2.5 and 3.5 have 25% and 75% coverage respectively.
        Assert.InRange(pixels[2 * 32 + 10], 108, 110);
        Assert.InRange(pixels[3 * 32 + 10], 178, 180);
        Assert.Equal(0, pixels[4 * 32 + 10]);
        var strokes = renderer.Batches[0].Segments;
        int uploads = renderer.Uploads;
        Assert.Same(pixels, renderer.Render(scene, new Size(32, 16), 10));
        Assert.Equal(1, renderer.Frames);

        pixels = renderer.Render(scene, new Size(64, 32), 11);
        Assert.Equal(2, renderer.Frames);
        Assert.Equal(1, Enumerable.Range(0, 32).Count(y => pixels[y * 64 + 17] != 0));
        Assert.InRange(pixels[6 * 64 + 17], 203, 205);
        Assert.Same(strokes, renderer.Batches[0].Segments);
        Assert.Equal(uploads, renderer.Uploads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovingFieldRecomputesRaysOverFixedSourceAndLeavesOverlayAlone(bool software)
    {
        // At x=18.5 the offset from x=10.5 is 8. Strength 8 shifts the
        // sample one pixel left. A half turn takes the pole to x=26.5.
        var sky = new ScopeLayer([2, 17.5f, 8.5f, 1], Width: 1,
            Deflect: [new(10.5f, 8.5f, 8, MathF.PI, 18.5f, 8.5f)]);
        var mark = new ScopeLayer([2, 11.5f, 8.5f, 1], Width: 1);
        using var renderer = new ScopeRenderer(software);
        var scene = Scope(sky, mark);
        var frame = renderer.Render(scene, new(32, 16), 0);
        const int row = 8 * 32;
        Assert.True(renderer.Animated);
        Assert.InRange(frame[row + 18], 200, 255);
        Assert.Equal(0, frame[row + 10]);
        Assert.Equal(255, frame[row + 11]);
        int uploads = renderer.Uploads;
        frame = renderer.Render(scene, new(32, 16), 1);
        Assert.InRange(frame[row + 18], 0, 20);
        Assert.Equal(255, frame[row + 11]);
        Assert.Equal(uploads, renderer.Uploads);
        frame = renderer.Render(Scope(sky with { Intensity = 0 }), new(32, 16), 0);
        Assert.All(frame, pixel => Assert.Equal(0, pixel));
        frame = renderer.Render(Scope(sky with { Deflect = null }), new(32, 16), 0);
        Assert.False(renderer.Animated);
        Assert.Equal(255, frame[row + 17]);
    }

    [Fact]
    public void HairlinesKeepTheirLinearLightOutputBetweenPixelCenters()
    {
        using var renderer = new ScopeRenderer();
        foreach (float y in new[] { 4f, 4.125f, 4.25f, 4.5f, 4.875f })
        {
            var scene = Scope(new ScopeLayer([1, 0, y, 32, y, 1], Width: .25f));
            var pixels = renderer.Render(scene, new Size(32, 16), 0);
            double light = Enumerable.Range(0, 16).Sum(i => Math.Pow(pixels[i * 32 + 10] / 255.0, 2.2));
            Assert.InRange(light, .245, .255);
        }
    }

    [Fact]
    public void LayerChangesAndMotionPreserveStoredGeometryAndLeaveOtherLayersAlone()
    {
        var fixedDot = new ScopeLayer([2, .5f, .5f, .75f], Width: 1);
        var hand = new ScopeLayer([1, 0, 0, 6, 0, 1], Width: 1, Transform: [1, 0, 0, 1, 10.5f, 8.5f],
            Spin: MathF.PI / 2, PivotX: 10.5f, PivotY: 8.5f);
        using var renderer = new ScopeRenderer();
        var panel = Scope(fixedDot, hand);
        var frame = renderer.Render(panel, new(32, 16), 0);
        Assert.True(renderer.Animated);
        Assert.InRange(frame[0], 190, 192);
        Assert.Equal(255, frame[8 * 32 + 16]);
        var path = renderer.Batches[1].Segments;
        int transfers = renderer.Uploads;

        frame = renderer.Render(panel, new(32, 16), 1);
        Assert.InRange(frame[0], 190, 192);
        Assert.Equal(0, frame[8 * 32 + 16]);
        Assert.Equal(255, frame[14 * 32 + 10]);
        var dim = hand with { Commands = hand.Commands.ToArray(), Spin = 0, Intensity = .5f, Width = 3 };
        frame = renderer.Render(Scope(fixedDot, dim), new(32, 16), 2);
        Assert.False(renderer.Animated);
        Assert.InRange(frame[7 * 32 + 14], 127, 128);
        Assert.Same(path, renderer.Batches[1].Segments);
        Assert.Equal(transfers, renderer.Uploads);

        var changed = dim with { Commands = [2, 1, 2, 1] };
        renderer.Render(Scope(fixedDot, changed), new(32, 16), 2);
        Assert.NotSame(path, renderer.Batches[1].Segments);
        if (renderer.FallbackReason == null) Assert.Equal(3, renderer.Uploads);
    }

    [Fact]
    public void CurvesRefineAtDisplayResolutionAndMeetAtTheirSpecifiedEndpoints()
    {
        var panel = Scope(new ScopeLayer([
            3, 10, 8, 6, 0, MathF.PI / 2, 1,
            4, 10, 14, 8, 12, 4, 0, 1, 8, .5f
        ]));
        using var renderer = new ScopeRenderer(software: true);
        renderer.Render(panel, new(32, 16), 0);
        var initial = renderer.Batches[0].Segments;
        renderer.Render(panel, new(512, 256), 0);
        var large = renderer.Batches[0].Segments;
        Assert.True(large.Length > initial.Length);
        Assert.Equal((16f, 8f), (large[0].X0, large[0].Y0));
        Assert.Equal((1f, 8f), (large[^1].X1, large[^1].Y1));
        for (int i = 1; i < large.Length; i++)
        {
            Assert.Equal(large[i - 1].X1, large[i].X0, 4);
            Assert.Equal(large[i - 1].Y1, large[i].Y0, 4);
        }
        foreach (var s in large.Where(s => s.Ink == 1))
        {
            double x = .5 * (s.X0 + s.X1) - 10, y = .5 * (s.Y0 + s.Y1) - 8;
            Assert.InRange(Math.Abs(6 - Math.Sqrt(x * x + y * y)) * 16, 0, .125);
        }
    }

    [Fact]
    public void DiagonalsDotsAndOverlapsMatchTheSoftwareReferenceOnAnOddStride()
    {
        var panel = Scope(
            new ScopeLayer([1, -7, 17, 26.75f, .25f, 1, 2, 10, 6, .75f, 2, 10, 6, .25f], Width: 1.5f),
            new ScopeLayer([1, 8, -20, 7, 70, .8f, 1, 4, 3, 4, 3, 1],
                Transform: [1, .2f, -.15f, 1, 5, 1], Spin: -.3f, Width: 2));
        using var reference = new ScopeRenderer(software: true);
        using var actual = new ScopeRenderer();
        var a = reference.Render(panel, new(157, 83), .5);
        var b = actual.Render(panel, new(157, 83), .5);
        Assert.Contains(a, x => x == 255);
        for (int i = 0; i < a.Length; i++) Assert.InRange(Math.Abs(a[i] - b[i]), 0, 2);
    }

    [Fact]
    public void BoxLayoutRetainsVgaLabelsAndReturnsLogicalScopeCoordinates()
    {
        var chart = Scope(new ScopeLayer([2, 16.25f, 8.25f, 1], Width: 1));
        var root = new Panel("stack", Children: [new("text", ["█"]), chart]);
        using var view = new InstrumentView();
        using var surface = new VgaSurface(new Size(96, 48), 1);
        view.Draw(surface, new Rectangle(0, 0, 96, 48), root);
        Assert.Null(view.PreferredRows(root));
        Assert.Equal(("beam", 16, 8), view.Hit(new(48, 32)));
        Assert.Equal(("", 0, 0), view.Hit(new(15, 32)));
        using var bitmap = new Bitmap(96, 48);
        using (var g = Graphics.FromImage(bitmap)) surface.Present(g);
        Assert.Equal(Color.White.ToArgb(), bitmap.GetPixel(3, 7).ToArgb());
        Assert.Equal(Color.White.ToArgb(), bitmap.GetPixel(48, 32).ToArgb());
        Assert.Equal(Color.Black.ToArgb(), bitmap.GetPixel(47, 32).ToArgb());
    }
}
