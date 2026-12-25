using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class DiffractionEdgeTests
{
    private static readonly Metres X=new(1,0,0), Y=new(0,1,0), Z=new(0,0,1);
    private static PlaneFace Panel(Metres p,Metres u,Metres v) => new([p,p+u,p+u+v,p+v]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TiltedJointHasTwoComplementaryAirSectors(bool reverse)
    {
        Metres origin=new(4,3,2),x=new(.8,.6,0),y=new(-.48,.64,.6),z=new(.36,-.48,.8);
        var first=Panel(origin,z,x);
        var other=Panel(origin,y-x,z);
        var edges=DiffractionEdge.Build(reverse ? [other,new(first.Vertices.Reverse().ToArray())] : [first,other]);
        Assert.Equal(6,edges.Count(e=>e.Angle==Math.Tau));
        var sectors=edges.Where(e=>e.Angle<Math.Tau).OrderBy(e=>e.Angle).ToArray();
        Assert.Equal(2,sectors.Length);
        Assert.Equal(3*Math.PI/4,sectors[0].Angle,12);
        Assert.Equal(5*Math.PI/4,sectors[1].Angle,12);
        foreach(var e in sectors)
        {
            var axis=e.B-e.A;
            Assert.InRange(((e.A+e.B)*.5-origin-z*.5).Length,0,1e-12);
            Assert.InRange((axis.Cross(e.Radial)-e.Normal).Length,0,1e-12);
            Assert.Equal(1,e.Normal.Length,12);
            var toward=e.Angle<Math.PI ? y : y*(-1);
            double angle=Math.Atan2(toward.Dot(e.Normal),toward.Dot(e.Radial));
            if (angle<0) angle+=Math.Tau;
            Assert.InRange(angle,.01,e.Angle-.01);
        }
    }

    [Fact]
    public void ShelfWithAnOverhangDiffractsOnlyOnItsExposedRim()
    {
        var wall=Panel(default,X*2,Z*2);
        var shelf=Panel(Z,X*3,Y);
        var edges=DiffractionEdge.Build([wall,shelf]);
        // The middle joint has two right angles and one flat angle.
        Assert.All(edges,e=>Assert.Equal(Math.Tau,e.Angle));
        Assert.Equal(8+8-2,edges.Sum(e=>(e.B-e.A).Length),12);
        var free=Assert.Single(edges,e=>Math.Abs(e.A.Y)+Math.Abs(e.B.Y)<1e-12 &&
            Math.Abs(e.A.Z-1)+Math.Abs(e.B.Z-1)<1e-12);
        Assert.Equal(2,Math.Min(free.A.X,free.B.X),12);
        Assert.Equal(3,Math.Max(free.A.X,free.B.X),12);
        Assert.Equal(Y,free.Radial);
    }

    [Fact]
    public void ObliqueTeeUsesBothHalvesOfSupportingPanel()
    {
        var wall=Panel(default,X*3,Z*3);
        var plate=Panel(X+Z,X,Y+Z);
        var edge=Assert.Single(DiffractionEdge.Build([wall,plate]),e=>e.Angle<Math.Tau);
        // pi and pi/4 have zero edge terms. The remaining sector faces down.
        Assert.Equal(3*Math.PI/4,edge.Angle,12);
        var middle=edge.Radial*Math.Cos(edge.Angle/2)+edge.Normal*Math.Sin(edge.Angle/2);
        Assert.True(middle.Y>0 && middle.Z<0);
    }

    [Fact]
    public void ConcaveDoorwayAndSplitPanelsHaveTheSameAperture()
    {
        var arch=new PlaneFace([default,X,X+Z*2,X*2+Z*2,X*2,X*3,X*3+Z*3,Z*3]);
        var left=Panel(default,X,Z*3);
        var right=Panel(X*2,X,Z*3);
        var lintel=Panel(X+Z*2,Z,X);
        foreach(var edges in new[]{DiffractionEdge.Build([arch]),DiffractionEdge.Build([left,right,lintel])})
        {
            Assert.All(edges,e=>Assert.Equal(Math.Tau,e.Angle));
            Assert.Equal(16,edges.Sum(e=>(e.B-e.A).Length),12);
            var opening=edges.Where(e=>{
                var p=(e.A+e.B)*.5;
                return p.X>0 && p.X<3 && p.Z>0 && p.Z<3;
            }).ToArray();
            Assert.Equal(3,opening.Length);
            Assert.Equal(5,opening.Sum(e=>(e.B-e.A).Length),12);
            Assert.Contains(opening,e=>e.Radial==Z);
            Assert.Contains(opening,e=>e.Radial==X);
            Assert.Contains(opening,e=>e.Radial==X*(-1));
        }
    }

    [Fact]
    public void CoplanarOverlapsContributeOnlyTheUnionBoundary()
    {
        var a=Panel(default,X*3,Y*2);
        var b=Panel(X+Y,X*2,Y*2);
        var duplicate=new PlaneFace(a.Vertices.Reverse().ToArray());
        var edges=DiffractionEdge.Build([a,b,duplicate]);
        Assert.All(edges,e=>Assert.Equal(Math.Tau,e.Angle));
        Assert.Equal(12,edges.Sum(e=>(e.B-e.A).Length),12);
        Assert.DoesNotContain(edges,e=>{
            var p=(e.A+e.B)*.5;
            return p.X>1 && p.X<3 && p.Y>0 && p.Y<3;
        });
    }

    [Fact]
    public void ThroughIntersectionRequiresAnExplicitRim()
    {
        var a=Panel(default,X*2,Z*2);
        var b=Panel(X-Y,Y*2,Z*2);
        var error=Assert.Throws<IOException>(()=>DiffractionEdge.Build([a,b]));
        Assert.Contains("split FACE",error.Message);
        var edges=DiffractionEdge.Build([a,Panel(X-Y,Y,Z*2),Panel(X,Y,Z*2)]);
        Assert.Equal(16,edges.Sum(e=>(e.B-e.A).Length),12);
    }

    [Fact]
    public void EmptyAndCancelledBuilds()
    {
        Assert.Empty(DiffractionEdge.Build([]));
        Assert.Throws<OperationCanceledException>(()=>DiffractionEdge.Build([],new(true)));
    }
}
