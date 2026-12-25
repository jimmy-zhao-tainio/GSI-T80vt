using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class DiffractionFieldTests
{
    // Independent physical-length quadrature, split at retarded cubic
    // knots. The velocity reference used the five-point gradient of
    // the integrated pressure at 10 and 20 micrometre steps.
    private const string Screen="""
        VIEW 6000 6000 5000 12
        MIC 1910 3100 2120 1 0 0 0
        DIFFRACTION 1
        PULSE 1924 2400 1668 0 1 120
        FACE 3300 2000 2100 3300 3200 2100 2580 3200 3060 2580 2000 3060
        """;

    [Fact]
    public void TiltedPlateLitAndShadowSidesAgreeWithPhysicalEdgeIntegrals()
    {
        var scene=StudioScene.Read(Screen);
        // The midpoint between the two probes lies in the plate. Make
        // separate coincident-capsule captures on its opposite sides.
        var left=scene.Capture(scene.Mic).Left;
        var other=new Capsules(new(3.67,3.10,3.44),new(1,0,0),0);
        var right=scene.Capture(other).Right;
        var field=scene.Field;
        Assert.Equal(0,field.WithDiffraction(false).PressureAt(other.Right,435d/48000));
        Assert.Equal(-.559499060700,left[435],8);
        Assert.Equal( .254493222775,right[435],8);
        Assert.Equal( .004368887023,left[470],8);
        Assert.Equal(-.052130422220,right[470],8);
        var l=field.At(scene.Mic.Left,435d/48000);
        var r=field.At(other.Right,435d/48000);
        Assert.InRange((l.Velocity-new Metres(.00106158312695,-.00021799521303,.00068137105684)).Length,0,1e-9);
        Assert.InRange((r.Velocity-new Metres(.00049387188394,.00003458093793,.00036403576957)).Length,0,1e-9);
        for (int i=0;i<right.Length;i+=11)
            Assert.InRange(Math.Abs(right[i]-field.PressureAt(other.Right,i/48000d)),0,1e-9);
    }

    [Fact]
    public void Rigid135DegreeJunctionHasItsOwnWedgeIndex()
    {
        var scene=StudioScene.Read("""
            VIEW 10000 10000 10000 12
            MIC 4900 4150 5220 1 0 0 0
            PULSE 6100 4600 4790 0 1 120
            DIFFRACTION 1
            FACE 5000 3000 1000 9500 3000 1000 9500 3000 9000 5000 3000 9000
            FACE 5000 3000 1000 1000 7000 1000 1000 7000 9000 5000 3000 9000
            """);
        var r=scene.Field.At(scene.Mic.Center,470d/48000);
        Assert.Equal(-.069445016599,r.Pressure,8);
        Assert.InRange((r.Velocity-new Metres(-.00075565617470,-.00003603833961,-.00002659028678)).Length,0,1e-9);
        Assert.Equal(-.162721674086,scene.Capture(scene.Mic).Right[485],8);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(3.0)]
    public void DirectAndReflectedBoundariesIncludeTheExactSymmetricLimit(double x)
    {
        var scene=StudioScene.Read("""
            VIEW 5000 5000 5000 12
            MIC 3000 3000 2000 1 0 0 0
            DIFFRACTION 1
            PULSE 1000 1000 2000 0 1 120
            FACE 2000 2000 0 2000 4500 0 2000 4500 4000 2000 2000 4000
            """);
        double t=Math.Sqrt(8)/343+42d/48000;
        double Read(double offset)=>scene.Field.PressureAt(new(x,3+offset,2),t);
        Assert.InRange(Math.Abs(Read(-1e-6)-Read(1e-6)),0,1e-5);
        Assert.InRange(Math.Abs(Read(0)-.5*(Read(-1e-6)+Read(1e-6))),0,1e-8);
    }
}
