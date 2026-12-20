using System.Numerics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NetworkMapTests
{
    // One light, three-link route competes with a heavy two-link route.
    // E is isolated. D has no group and cannot be an inter-group endpoint.
    private static readonly NetworkScene Routes = new([
        new("a", "A", "north", 1), new("b", "B", "north", 1),
        new("c", "C", "south", 1), new("d", "D", "", 1),
        new("e", "E", "south", 1), new("f", "F", "east", 1)
    ], [new(0, 1, .1f), new(1, 2, .1f), new(2, 3, .1f), new(0, 5, 9), new(3, 5, 9)]);

    [Fact]
    public void HopsMeasuresVisibleEdgesAndKeepsDisconnectedNodesOutsideTheRings()
    {
        var layout = new NetworkLayout();
        layout.Update(Routes);
        var hops = new NetworkMap(layout, NetworkMode.Hops, 2, "a");
        Assert.Equal(5, hops.Reachable);
        Assert.Equal(new[] { 0, 1, 2, 2, -1, 1 }, hops.Distance);
        Assert.Equal(5, hops.Parent[3]);
        Assert.Equal(0, hops.Parent[5]);
        Assert.Equal(0, hops.Positions[0].Length());
        Assert.Equal(.5f, hops.Positions[1].Length(), 4);
        Assert.Equal(1, hops.Positions[2].Length(), 4);
        Assert.True(hops.Positions[4].X > 1);

        layout.Groups.Single(g => g.Name == "north").Closed = true;
        var folded = new NetworkMap(layout, NetworkMode.Hops, 2, "b");
        Assert.Equal(folded.Index[0], folded.Index[1]);
        Assert.Equal(1, folded.Distance[folded.Index[2]]);
        Assert.Equal(2, folded.Distance[folded.Index[3]]);
        Assert.Equal(4, folded.Reachable);
        Assert.DoesNotContain(folded.Scene.Links, link => link.From == link.To);
        Assert.Equal(6, layout.Bodies.Length);
    }

    [Fact]
    public void BundleKeepsGroupsTogetherAndFiltersOnlyLinksBetweenTwoNamedGroups()
    {
        using var field = new NetworkView();
        using var vga = new VgaSurface(new Size(608, 336), 1);
        var bounds = new Rectangle(Point.Empty, vga.Size);
        var graph = Routes with { Layout = "bundle" };
        field.Draw(vga, bounds, graph, 0);
        Assert.Equal(NetworkMode.Bundle, field.Mode);
        var circle = field.Map!;
        Assert.All(circle.Positions, position => Assert.Equal(1, position.Length(), 4));
        Assert.Equal(3, circle.Sectors.Count);
        Assert.True(Vector2.Distance(circle.Positions[2], circle.Positions[4]) <
                    Vector2.Distance(circle.Positions[2], circle.Positions[3]));
        field.Key("X");
        field.Draw(vga, bounds, graph, .015);
        Assert.Equal(2, field.Crossings);
        field.Key("G");
        for (int i = 1; i < 12; i++) field.Draw(vga, bounds, graph, i * .06);
        Assert.Equal(2, field.Crossings);
        Assert.Equal(4, field.Map!.Positions.Length);
        Assert.False(field.Animating);
    }

    [Fact]
    public void SwitchingAndUpdatingKeepIdentityCameraAndPhysicalPositions()
    {
        using var field = new NetworkView();
        using var vga = new VgaSurface(new Size(608, 336), 1);
        var area = new Rectangle(Point.Empty, vga.Size);
        var click = new Point(137, 216);
        field.Draw(vga, area, Routes, 0);
        field.Wheel(click, 3);
        field.Key("SPACE");
        field.Key("RIGHT");
        var at = field.World(click);
        var old = field.Layout.Bodies[0].Position;
        double time = 0;
        void Draw(NetworkScene scene) => field.Draw(vga, area, scene, time += .04);
        field.Key("D2");
        Draw(Routes);
        Assert.True(field.Animating);
        field.Key("D3");
        Draw(Routes);
        var added = Routes with { Nodes = [.. Routes.Nodes, new("z", "Z", "south", 1)] };
        Draw(added);
        Assert.Equal(NetworkMode.Bundle, field.Mode);
        Assert.Equal(7, field.Map!.Positions.Length);
        field.Key("D4");
        Draw(added);
        Assert.Equal("a", field.Selected);
        Assert.Equal(0, field.Map!.Root);
        field.Key("RIGHT");
        field.Key("H");
        Draw(added);
        Assert.Equal(1, field.Map!.Root);
        field.Key("LEFT");
        field.Key("D1");
        Draw(added);
        Assert.Equal("a", field.Selected);
        Assert.Equal(old, field.Layout.Bodies[0].Position);
        Assert.True(Vector2.Distance(at, field.World(click)) < .001f);
        foreach (var key in new[] { "D4", "D2", "D3", "D1" })
        {
            field.Key(key);
            Draw(new([], []));
            Assert.Null(field.Selected);
        }
    }
}
