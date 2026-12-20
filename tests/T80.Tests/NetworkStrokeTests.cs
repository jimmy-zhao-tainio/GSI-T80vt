using System.Numerics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NetworkStrokeTests
{
    [Fact]
    public void ViewsKeepIndependentLinkStylesWhenTheNetworkChanges()
    {
        using var field = new NetworkView();
        using var vga = new VgaSurface(new Size(400, 256), 1);
        var bounds = new Rectangle(Point.Empty, vga.Size);
        NetworkScene scene = new([new("A", "", "", 1), new("B", "", "", 1)], [new(0, 1, 1)]);
        field.Draw(vga, bounds, scene, 0);
        Assert.True(field.Curved);
        field.Key("D2");
        Assert.False(field.Curved);
        field.Key("B");
        Assert.True(field.Curved);
        field.Key("D4");
        Assert.True(field.Curved);
        field.Key("B");
        Assert.False(field.Curved);
        field.Key("D3");
        Assert.False(field.Key("B"));
        field.Key("D1");
        Assert.True(field.Curved);

        scene = scene with { Nodes = [.. scene.Nodes, new("C", "", "", 1)] };
        field.Draw(vga, bounds, scene, .05);
        field.Key("D2");
        Assert.True(field.Curved);
        field.Key("D4");
        Assert.False(field.Curved);
        field.Draw(vga, bounds, scene with { Curved = true }, .1);
        Assert.True(field.Curved);
        field.Draw(vga, bounds, scene, .15);
        field.Key("D2");
        Assert.False(field.Curved);
    }

    [Fact]
    public void BendMovesOnlyTheLinkAndKeepsItsSideAcrossSnapshots()
    {
        using var field = new NetworkView();
        using var vga = new VgaSurface(new Size(400, 256), 1);
        using var image = new Bitmap(400, 256);
        using var graphics = Graphics.FromImage(image);
        NetworkScene scene = new([new("A", "", "", 1), new("B", "", "", 1)], [new(0, 1, 1)], Curved: false);
        double time = 0;
        // Put both stations on the horizontal centreline and read the link
        // halfway between them, independent of which renderer drew the frame.
        int Midpoint()
        {
            for (int i = 0; i < 6; i++)
                field.Draw(vga, new Rectangle(Point.Empty, vga.Size), scene, time += .05);
            vga.Present(graphics);
            return Enumerable.Range(0, 240).MaxBy(y => image.GetPixel(200, y).R);
        }
        field.Key("SPACE");
        field.Draw(vga, new Rectangle(Point.Empty, vga.Size), scene, 0);
        field.Layout.Bodies[0].Position = new(-100, 0);
        field.Layout.Bodies[1].Position = new(100, 0);
        field.Key("R");
        Assert.InRange(Midpoint(), 119, 120);
        Assert.True(field.Key("B"));
        int bent = Midpoint();
        Assert.True(Math.Abs(bent - 120) > 20);
        Assert.False(field.Animating);
        Assert.Equal(new Vector2(-100, 0), field.Layout.Bodies[0].Position);
        Assert.Equal(new Vector2(100, 0), field.Layout.Bodies[1].Position);

        scene = scene with { Nodes = [scene.Nodes[1], scene.Nodes[0]] };
        Assert.Equal(bent, Midpoint());
        field.Key("B");
        Assert.InRange(Midpoint(), 119, 120);
        scene = scene with { Curved = true };
        Assert.Equal(bent, Midpoint());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AdditiveSegmentsShareCoverageAtAnInteriorJoin(bool software)
    {
        using var renderer = new ScopeRenderer(software);
        ScopeSegment[] path = [
            new(1, 2.5f, 4.5f, 2.5f, .25f),
            new(4.5f, 2.5f, 7.24f, 2.5f, .25f),
            new(7.24f, 2.5f, 10, 2.5f, .25f)
        ];
        var frame = renderer.RenderNetwork(new Size(12, 6), [new(path, Matrix3x2.Identity, 1, 1, Additive: true)]);
        for (int x = 2; x < 9; x++) Assert.InRange(frame[2 * 12 + x], 63, 65);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiveEdgesAccumulateAndMoveWithinReusedStorage(bool software)
    {
        using var renderer = new ScopeRenderer(software);
        Size size = new(17, 9);
        ScopeSegment[] edges = [
            new(.5f, 2.5f, 15.5f, 2.5f, .25f),
            new(5.5f, .5f, 5.5f, 8.5f, .25f),
            new(.5f, 6.5f, 15.5f, 6.5f, 1)
        ];
        ScopeBatch[] layers = [
            new(edges, Matrix3x2.Identity, 1, 1, Additive: true, Count: 2),
            new([new(5.5f, 2.5f, 5.5f, 2.5f, .125f)], Matrix3x2.Identity, 1, 1)
        ];
        var frame = renderer.RenderNetwork(size, layers);
        Assert.InRange(frame[2 * 17 + 3], 63, 64);
        // The dim dot above the crossing must use peak blending.
        Assert.InRange(frame[2 * 17 + 5], 127, 128);
        Assert.Equal(0, frame[6 * 17 + 3]);

        edges[0] = new(.5f, 4.5f, 15.5f, 4.5f, .875f);
        Assert.Same(frame, renderer.RenderNetwork(size, layers));
        Assert.Equal(0, frame[2 * 17 + 3]);
        Assert.Equal(255, frame[4 * 17 + 5]);
        layers[0] = layers[0] with { Count = 0 };
        renderer.RenderNetwork(size, layers);
        Assert.Equal(0, frame[4 * 17 + 5]);
        Assert.InRange(frame[2 * 17 + 5], 31, 32);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStreamDoesNotLeaveStaticScopesInAdditiveMode(bool software)
    {
        using var renderer = new ScopeRenderer(software);
        Size size = new(8, 8);
        var panel = new T80.Lisp.Panel("scope", Width: 8, Height: 8,
            Layers: [new([2, .5f, .5f, .25f, 2, .5f, .5f, .25f], Width: 1)]);
        Assert.InRange(renderer.Render(panel, size, 0)[0], 63, 64);
        ScopeSegment dot = new(.5f, .5f, .5f, .5f, .25f);
        ScopeBatch[] layers = [new([dot, dot], Matrix3x2.Identity, 1, 1, Additive: true)];
        Assert.InRange(renderer.RenderNetwork(size, layers)[0], 127, 128);
        Assert.InRange(renderer.Render(panel, size, 1)[0], 63, 64);
    }
}
