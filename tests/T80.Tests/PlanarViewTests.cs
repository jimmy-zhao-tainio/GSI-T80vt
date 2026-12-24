using System.Diagnostics;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PlanarViewTests
{
    [Fact]
    public void SectionKeepsDoorwayOpenAndShowsSlopingCeilingAndCoplanarShelf()
    {
        Metres[] doorway=[new(2,0,0),new(2,1,0),new(2,1,2),new(2,3,2),
            new(2,3,0),new(2,4,0),new(2,4,3),new(2,0,3)];
        var wall=new PlanarOutline([doorway,doorway.Reverse().ToArray()]);
        Assert.Equal(8,wall.Edges.Length);
        var below=wall.Section(1);
        Assert.Equal(2,below.Length);
        Assert.Contains(new PlanarOutline.Segment(new(2,0,1),new(2,1,1)),below);
        Assert.Contains(new PlanarOutline.Segment(new(2,3,1),new(2,4,1)),below);
        var above=Assert.Single(wall.Section(2.5));
        Assert.Equal(4,(above.A-above.B).Length,10);

        var ceiling=new PlanarOutline([[new(0,0,1),new(2,0,3),new(2,3,3),new(0,3,1)]]);
        var at=Assert.Single(ceiling.Section(1.75));
        Assert.Equal(.75,at.A.X,10);
        Assert.Equal(.75,at.B.X,10);
        Assert.Equal(3,(at.A-at.B).Length,10);
        var shelf=new PlanarOutline([[new(0,0,1),new(0,2,1),new(1,2,1),new(1,0,1)]]);
        Assert.Empty(shelf.Section(.999));
        Assert.Equal(4,shelf.Section(1).Length);
        Assert.Empty(shelf.Section(1.001));
    }

    [Fact]
    public void MovingMicChangesOnlyItsOwnSectionAndCaptureAndResetIsExact()
    {
        const string scene="""
            VIEW 3000 2000 2000 3
            MIC 1700 1000 1000 1 0 0 80
            FACE 1000 500 0 1000 1500 0 1000 1500 2000 1000 500 2000
            PULSE 2400 1000 1000 0 1 120
            """;
        using var v=new StudioView(StudioRecipe.Pulse);
        void Wait()
        {
            var sw=Stopwatch.StartNew();
            while (v.Animating && sw.Elapsed.TotalSeconds<30) { v.Update(); Thread.Sleep(2); }
            Assert.False(v.Animating);
            Assert.Equal("",v.Status);
            Assert.NotNull(v.Take);
            Assert.NotNull(v.Cloud);
        }
        v.ApplySource("demo",scene);
        v.Key(Keys.End);
        Wait();
        var first=v.Cloud!;
        var pair=v.Microphone;
        var take=v.Take!;
        Assert.Equal(143,first.Frame);
        v.MovePair(1.04,1); // Left capsule lands on the wall.
        Assert.NotEmpty(v.Status);
        Assert.Equal(pair,v.Microphone);
        Assert.Same(take,v.Take);
        v.Key(Keys.I);
        using var screen=new VgaSurface(new(1200,624),1);
        v.Draw(screen,new(Point.Empty,screen.Size));
        v.Key(Keys.L);
        Wait();
        Assert.Same(first,v.Cloud);
        Assert.Equal(1.701,v.Microphone.Center.X,10);
        v.Key(Keys.PageUp);
        Assert.Null(v.Cloud);
        Assert.Null(v.Take);
        v.Key(Keys.Up);
        v.Key(Keys.Subtract);
        Wait();
        Assert.Equal(1.549,v.Microphone.Center.Z,10);
        Assert.Equal(first.Frame,v.Cloud!.Frame);
        Assert.Equal(first.Cloud,v.Cloud.Cloud);
        Assert.False(first.Slice.SequenceEqual(v.Cloud.Slice));
        Assert.False(take.Left.SequenceEqual(v.Take!.Left));
        v.Draw(screen,new(0,0,800,400));
        v.Key(Keys.F);
        Wait();
        Assert.Equal(pair,v.Microphone);
        Assert.Equal(first.Slice,v.Cloud!.Slice);
        Assert.Equal(take.Left,v.Take!.Left);
        Assert.Equal(take.Right,v.Take.Right);
    }
}
