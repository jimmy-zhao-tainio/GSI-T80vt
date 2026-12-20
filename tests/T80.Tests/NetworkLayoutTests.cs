using System.Numerics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NetworkLayoutTests
{
    private static readonly NetworkNode A = new("A", "A", "AB", 1);
    private static readonly NetworkNode B = new("B", "B", "AB", 1);
    private static readonly NetworkNode C = new("C", "C", "", 1);
    private static readonly NetworkScene First = new([A, B], [new(0, 1, 1)]);

    [Fact]
    public void ReorderedRowsKeepPositionsAndNewBodiesEnterBesideAnExistingEndpoint()
    {
        var layout = new NetworkLayout();
        layout.Update(First);
        layout.Advance(.05, false, -1);
        var a = layout.Bodies[0].Position;
        var b = layout.Bodies[1].Position;
        layout.Update(new([C, B, A], [new(0, 2, 1), new(1, 2, 1)]));
        Assert.Equal(a, layout.Bodies[2].Position);
        Assert.Equal(b, layout.Bodies[1].Position);
        Assert.InRange(Vector2.Distance(a, layout.Bodies[0].Position), 0, 21);
        Assert.Equal(0f, layout.Bodies[0].Light);
        Assert.Equal(2, layout.Bodies[2].Degree);
        layout.Update(new([], []));
        Assert.Empty(layout.Bodies);
        Assert.Equal(-1, layout.IndexOf("B"));
        Assert.False(layout.Moving);
    }

    [Fact]
    public void MovingAFoldedGroupPreservesOffsetsEvenOnHold()
    {
        var layout = new NetworkLayout();
        layout.Update(First);
        var group = Assert.Single(layout.Groups);
        var (a, b) = (layout.Bodies[0], layout.Bodies[1]);
        var delta = new Vector2(18, -70);
        var origin = a.Position;
        var offset = b.Position - a.Position;
        group.Closed = true;
        layout.Advance(.03, true, -1);
        Assert.InRange(group.Fold, .01f, .99f);
        for (int i = 0; i < 10; i++) layout.Advance(.06, true, -1);
        Assert.Equal(a.Projected, b.Projected);
        layout.Move(0, delta);
        group.Closed = false;
        for (int i = 0; i < 10; i++) layout.Advance(.06, true, -1);
        Assert.Equal(origin + delta, a.Projected);
        Assert.True(Vector2.Distance(offset, b.Projected - a.Projected) < .001f);
    }

    [Fact]
    public void CameraAnchorsWheelAndKeepsSelectionByIdentityAfterAnUpdate()
    {
        using var field = new NetworkView();
        using var vga = new VgaSurface(new Size(608, 336), 1);
        var bounds = new Rectangle(Point.Empty, vga.Size);
        NetworkScene one = new([A], []);
        field.Draw(vga, bounds, one, 0);
        field.Press(new Point(304, 160), false, false);
        Assert.Equal("A", field.Selected);
        field.Drag(new Point(340, 170));
        field.Release();
        var cursor = new Point(175, 216);
        var anchor = field.World(cursor);
        field.Wheel(cursor, 3.25);
        Assert.True(Vector2.Distance(anchor, field.World(cursor)) < .001f);
        field.Draw(vga, bounds, new([B, A], [new(0, 1, 1)]), .02);
        Assert.Equal("A", field.Selected);
        Assert.True(Vector2.Distance(anchor, field.World(cursor)) < .001f);
        field.Draw(vga, bounds, new([B], []), .04);
        Assert.Null(field.Selected);
        field.Draw(vga, bounds, new([], []), .06);
        Assert.False(field.Animating);
    }

    [Fact]
    public void LargeLayoutSettlesAndDragRestartsTheSimulation()
    {
        var layout = new NetworkLayout();
        var nodes = Enumerable.Range(0, 256).Select(i => new NetworkNode(i.ToString(), "", "", 1)).ToArray();
        layout.Update(new(nodes, Enumerable.Range(1, 255).Select(i => new NetworkLink(0, i, 1)).ToArray()));
        for (int i = 0; i < 220; i++) layout.Advance(.0667, false, -1);
        Assert.False(layout.Moving);
        Assert.All(layout.Bodies, b => Assert.True(float.IsFinite(b.Position.Length())));
        layout.Move(0, new(110, 30));
        var at = layout.Bodies[0].Position;
        Assert.True(layout.Advance(.04, false, 0));
        Assert.Equal(at, layout.Bodies[0].Position);
        layout.Advance(.04, false, -1);
        Assert.NotEqual(at, layout.Bodies[0].Position);
    }
}
