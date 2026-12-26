using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class SurfacePathTests
{
    private static PlaneFace X(double x,double from=0,double to=6) =>
        new([new(x,from,0),new(x,to,0),new(x,to,6),new(x,from,6)]);

    private static readonly PlaneFace Y=new([new(0,0,0),new(0,0,6),new(6,0,6),new(6,0,0)]);
    private static readonly PlaneFace Z=new([new(0,0,0),new(6,0,0),new(6,6,0),new(0,6,0)]);

    [Fact]
    public void DeepReceiverSearchPreservesAllArrivalsBetweenParallelMirrors()
    {
        var source=new Radiator(new(.04,3,3),0,new([1]));
        var receiver=new Metres(.07,3,3);
        // Unfolding the 10 cm cavity gives two independent image lattices.
        const double seconds=.060;
        var world=new PlanarWorld([X(0),X(.1)],seconds,[source]);
        var expected=Enumerable.Range(-110,221)
            .SelectMany(i=>new[]{.2*i+.04,.2*i-.04})
            .Where(x=>Math.Abs(x-.07)<343*seconds).Order().ToArray();
        var paths=world.ReceiverPaths(source,receiver,seconds,null,default).ToArray();
        Assert.True(paths.Max(p=>p.Hits.Length)>200);
        Assert.Equal(expected,paths.Select(p=>p.Image.X).Order(),(a,b)=>Math.Abs(a-b)<1e-10);
        Assert.Throws<OperationCanceledException>(()=>
            world.ReceiverPaths(source,receiver,seconds,null,new(true)).ToArray());
    }

    [Fact]
    public void ReceiverPruningAgreesWithFieldThroughAnObliqueOpening()
    {
        var source=new Radiator(new(1.7,1.3,1.1),.001,new([1]));
        PlaneFace angle=new([new(5,0,0),new(4,5,0),new(4,5,6),new(5,0,6)]);
        var world=new PlanarWorld([X(0),Y,Z,angle,X(2,0,1.7),X(2,2.4,6)],.040,[source]);
        foreach(var y in new[]{1.9,2.3,3.8})
        {
            var receiver=new Metres(3.2,y,1.5);
            var expected=world.SurfacePaths(source,receiver,.040,default).ToArray();
            var actual=world.ReceiverPaths(source,receiver,.040,null,default).ToArray();
            Assert.Contains(expected,p=>p.Hits.Length>=3);
            Assert.Equal(expected.Select(p=>p.Image),actual.Select(p=>p.Image));
            for(int i=0;i<expected.Length;i++) Assert.Equal(expected[i].Hits,actual[i].Hits);
        }
    }

    [Fact]
    public void EmptySpaceBetweenCoplanarPanelsDoesNotLaunchAnotherBeam()
    {
        static PlaneFace Strip(double z,double a,double b) =>
            new([new(a,-.2,z),new(b,-.2,z),new(b,.2,z),new(a,.2,z)]);
        var source=new Radiator(new(0,0,1),0,new([1]));
        PlanarWorld Scene(double left) => new([Strip(0,-.15,.15),
            Strip(.5,-2,-1),Strip(.5,left,2)],.006,[source]);
        // The small mirror illuminates only x in [-.225,.225] at z=.5.
        // The two large panels share a plane, with a gap in that footprint.
        var empty=Scene(1);
        Assert.DoesNotContain(empty.Beams(source.Position,default),b=>
            b.Parent?.Wall?.Id==0 && b.Wall?.Id==1);
        // Pull one edge into the footprint. The two real hits are
        // at x=.2/1.75 and x=.3/1.75. Keep them in both directions.
        var overlap=Scene(.1);
        var receiver=new Metres(.2,0,.25);
        var path=Assert.Single(overlap.SurfacePaths(source,receiver,.006,default),
            p=>p.Hits.Select(h=>h.FaceIndex).SequenceEqual([0,2]));
        var reverse=new Radiator(receiver,0,new([1]));
        var other=Assert.Single(overlap.SurfacePaths(reverse,source.Position,.006,default),
            p=>p.Hits.Select(h=>h.FaceIndex).SequenceEqual([2,0]));
        Assert.Equal(Math.Sqrt(.2*.2+1.75*1.75),(receiver-path.Image).Length,12);
        Assert.Equal((receiver-path.Image).Length,(source.Position-other.Image).Length,12);
    }

    [Theory]
    [InlineData(-.5,0)]
    [InlineData(0,0)]
    [InlineData(.5,2)]
    public void CoplanarSeamsAndOverlapsHaveOneOriginalFaceOwner(double offset,int face)
    {
        var source=new Radiator(new(1,2,1),0,new([1]));
        var receiver=new Metres(2,2+3*offset,1);
        // A separate plane between the panels in declaration order makes
        // mirror IDs different from face IDs. The last panel overlaps both.
        var world=new PlanarWorld([X(0,0,2),X(9),X(0,6,2),X(0)],.020,[source]);
        var paths=world.SurfacePaths(source,receiver,.020,default).ToArray();
        Assert.Equal(2,paths.Length);
        Assert.Empty(paths[0].Hits);
        var hit=Assert.Single(paths[1].Hits);
        Assert.Equal(face,hit.FaceIndex);
        Assert.Equal(1/Math.Sqrt(1+offset*offset),hit.Cosine,12);
    }

    [Fact]
    public void ReciprocalTwoBouncePathsReverseBothFaceAndIncidenceOrder()
    {
        var a=new Metres(1,2,1);
        var b=new Metres(3,1,1);
        SurfaceHit[] From(Metres start,Metres end)
        {
            var s=new Radiator(start,0,new([1]));
            var world=new PlanarWorld([X(0),Y],.020,[s]);
            return Assert.Single(world.SurfacePaths(s,end,.020,default),p=>p.Hits.Length==2).Hits;
        }
        // Unfolded displacement (4,3,0) crosses x=0 then y=0.
        var forward=From(a,b);
        var reverse=From(b,a);
        Assert.Equal(0,forward[0].FaceIndex);
        Assert.Equal(1,forward[1].FaceIndex);
        Assert.Equal(.8,forward[0].Cosine,12);
        Assert.Equal(.6,forward[1].Cosine,12);
        for(int i=0;i<2;i++)
        {
            Assert.Equal(forward[i].FaceIndex,reverse[1-i].FaceIndex);
            Assert.Equal(forward[i].Cosine,reverse[1-i].Cosine,12);
        }
    }

    [Fact]
    public void OrthogonalCornerHasThreeFiniteCosinesAndOneOwner()
    {
        var source=new Radiator(new(1,2,2),0,new([1]));
        var receiver=source.Position*2;
        var world=new PlanarWorld([X(0),Y,Z],.030,[source]);
        var paths=world.SurfacePaths(source,receiver,.030,default).ToArray();
        Assert.Equal(8,paths.Length);
        Assert.Equal(world.Images(source,receiver,.030,default),paths.Select(p=>p.Image));
        var corner=Assert.Single(paths,p=>p.Hits.Length==3);
        for(int i=0;i<3;i++)
        {
            Assert.Equal(i,corner.Hits[i].FaceIndex);
            Assert.Equal(i==0 ? 1d/3 : 2d/3,corner.Hits[i].Cosine,12);
        }
    }

    [Fact]
    public void DelayedReflectionRequiresBothTimeAndAnUnobstructedFirstLeg()
    {
        var s=new Radiator(new(2,1,1),.003,new([1]));
        var receiver=new Metres(2,4,1);
        var world=new PlanarWorld([X(0)],.020,[s]);
        double arrival=s.Delay+5d/343;
        Assert.Single(world.SurfacePaths(s,receiver,arrival-.0001,default));
        Assert.Equal(2,world.SurfacePaths(s,receiver,arrival+.0001,default).Count());
        // The small panel blocks the leg from the source to (0,2.5,1).
        var blocked=new PlanarWorld([X(0),X(1,1.6,1.9)],.020,[s]);
        Assert.Empty(Assert.Single(blocked.SurfacePaths(s,receiver,.020,default)).Hits);
    }
}
