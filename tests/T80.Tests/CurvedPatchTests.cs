using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class CurvedPatchTests
{
    private static readonly Metres Z=new(0,0,1), Y=new(0,1,0);
    private static CurvedPatch Arch(double length=4) =>
        new(default,Z*2,Y+Z,2,Math.PI/3,length);

    [Fact]
    public void BarrelUsesAxialDistanceAndArcLength()
    {
        var arch=Arch();
        var (p,n,area)=arch.Sample(0,0);
        Assert.Equal(-Math.Sqrt(3),p.X,12);
        Assert.Equal(-2,p.Y,12);
        Assert.Equal(1,p.Z,12);
        Assert.InRange((p+n*2+Y*2).Length,0,1e-12);
        Assert.Equal(4*Math.PI/3,arch.SpanU,12);
        Assert.Equal(4,arch.SpanV);
        Assert.Equal(16*Math.PI/3,area,12);
        Assert.True(arch.OnSurface(p));
        Assert.False(arch.OnSurface(new(0,2.1,2)));
        Assert.False(arch.OnSurface(new(0,0,-2)));
    }

    [Fact]
    public void SphericalAreaIntegratesToTwoPiRTimesCapHeight()
    {
        var cap=Arch(0);
        const int steps=4096;
        double area=0;
        for(int i=0;i<steps;i++)
        {
            var (point,normal,jacobian)=cap.Sample((i+.5)/steps,(i%31)/31d);
            Assert.True(cap.OnSurface(point));
            Assert.InRange((point+normal*2).Length,0,1e-12);
            area+=jacobian/steps;
        }
        Assert.Equal(4*Math.PI,area,6);
        Assert.Equal(2*Math.PI*Math.Sqrt(3),cap.SpanV,12);
        Assert.Equal(0,cap.Sample(0,.3).Jacobian);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void CrossingsAreTwoSidedAndLeaveBothContactsOpen(double length)
    {
        var patch=Arch(length);
        var centre=patch.Sample(.5,.5).Point;
        Assert.False(patch.Blocks(default,centre));
        Assert.False(patch.Blocks(centre,default));
        Assert.False(patch.Blocks(default,Z*(2+5e-9)));
        Assert.True(patch.Blocks(default,Z*(2+2e-8)));
        Assert.True(patch.Blocks(Z*3,Z*(-3))); // one root is outside the patch
        Assert.True(patch.Blocks(Z*(-3),Z*3));
        Assert.False(patch.Blocks(new(-3,0,2),new(3,0,2))); // tangent
        Assert.False(patch.Blocks(new(-3,0,.99),new(3,0,.99))); // below rim
        Assert.True(patch.Blocks(new(-3,0,1),new(3,0,1))); // exactly on rim
        Assert.True(patch.Blocks(new(-3,0,1.2),new(1.6,0,1.2))); // far end is on sheet
        Assert.False(patch.Blocks(new(-1.6,0,1.2),new(1.6,0,1.2)));
        Assert.False(patch.Blocks(new(0,3,3),new(0,3,0)));
    }

    [Fact]
    public void HorizontalSectionsKeepBothGeneratorsAndClipRotatedRims()
    {
        var arch=Arch();
        var lines=arch.Outline(1.6).ToArray();
        Assert.Equal(2,lines.Length);
        Assert.Contains(lines,l=>l.A.X<0);
        Assert.Contains(lines,l=>l.A.X>0);
        foreach (var (a,b) in lines)
        {
            Assert.Equal(1.2,Math.Abs(a.X),12);
            Assert.Equal(a.X,b.X);
            Assert.Equal(4,(b-a).Length,12);
        }
        Assert.Single(arch.Outline(2));
        Assert.Empty(arch.Outline(.95));

        var tilted=new CurvedPatch(default,new(0,-.8,.6),new(0,.6,.8),2,Math.PI/2,1);
        var split=tilted.Outline(.4).ToArray();
        Assert.Contains(split,l=>l.A.X<0);
        Assert.Contains(split,l=>l.A.X>0);
        foreach (var (a,b) in split)
        {
            Assert.True(a.X*b.X>0);
            Assert.True(tilted.OnSurface(a) && tilted.OnSurface(b));
            Assert.Equal(.4,a.Z,12);
        }

        var cap=new CurvedPatch(default,new(1,0,0),Y,2,Math.PI/3,0);
        var rim=cap.Outline(0).ToArray();
        Assert.Equal(1,rim[0].A.X,12);
        Assert.Equal(1,rim[^1].B.X,12);
        Assert.All(rim,s=>Assert.True(cap.OnSurface(s.A) && cap.OnSurface(s.B)));
    }

    [Fact]
    public void DegenerateFramesAndInvalidExtentsAreRejected()
    {
        Assert.Throws<IOException>(()=>new CurvedPatch(default,Z,Z,2,1,0));
        Assert.Throws<IOException>(()=>new CurvedPatch(default,Z,Y,2,0,1));
        Assert.Throws<IOException>(()=>new CurvedPatch(default,Z,Y,2,Math.PI,0));
        Assert.Throws<IOException>(()=>new CurvedPatch(default,Z,Y,2,1,-1));
        Assert.Throws<IOException>(()=>new CurvedPatch(default,Z,Y,double.NaN,1,0));
    }
}
