using T80.Acoustics;
using Xunit;

namespace T80.Tests;

// Independent reductions of the first-return surface integral. Neither
// reference traverses the patch, differentiates a kernel or uses a mesh.
public sealed class CurvedFieldTests
{
    private const double Hz=48000, C=343, R=1.2;

    [Fact]
    public void AxialCapEchoEqualsCrownAndRimTermsAtBothCapsules()
    {
        var scene=StudioScene.Read("""
            VIEW 4000 3000 3000 14
            MIC 2000 1500 1500 0 0 1 200
            PULSE 2000 1500 1200 137 1 144
            PITCH 8
            CAP 2000 1500 1200 0 0 1 1 0 0 1200 60
            """);
        var drive=Assert.Single(scene.Field.Sources).Drive;
        var take=scene.Capture(scene.Mic);

        // At axial offset d, source range is R, receiver range is r.
        // dS = 2 pi R r dr/d. Integrate the pulse derivative by parts:
        // the receiver cosine mu satisfies mu/r + d(mu)/dr = 1/R.
        // Only the endpoints and the time integral of the pulse remain.
        double Echo(double d,double frame)
        {
            double rim=Math.Sqrt(R*R+d*d-R*d); // cos(60 degrees) = 1/2
            double mu=(R-.5*d)/rim;
            double first=frame-Hz*(.000137+(2*R-d)/C);
            double last=frame-Hz*(.000137+(R+rim)/C);
            // Simpson is exact on each polynomial piece of the drive.
            double area=0;
            for(double a=last;a<first;)
            {
                double b=Math.Min(first,Math.Floor(a)+1);
                area+=(b-a)*(drive.At(a)+4*drive.At(.5*(a+b))+drive.At(b))/(6*Hz);
                a=b;
            }
            return (2*drive.At(first)-(1+mu)*drive.At(last)+2*C/R*area)/(2*d);
        }

        // A microphone one micrometre below the crown. Here the direct
        // pulse overlaps the return and the integrand peaks at the pole.
        const double close=R-1e-6;
        const double frame=210.25;
        double direct=drive.At(frame-Hz*(.000137+close/C))/close;
        double near=scene.Field.PressureAt(new(2,1.5,1.2+close),frame/Hz);
        Assert.InRange(Math.Abs(near-direct-Echo(close,frame)),0,1e-4);

        // The direct pulse has ended. The nearer right capsule is already
        // in the returning wave when the left capsule is still silent.
        Assert.InRange(Math.Abs(take.Left[300]),0,1e-10);
        Assert.True(take.Right[300]>.1);
        foreach(int i in new[]{300,318,336,355,377,400,429,442})
        {
            Assert.InRange(Math.Abs(take.Left[i]-Echo(.2,i)),0,1e-4);
            Assert.InRange(Math.Abs(take.Right[i]-Echo(.4,i)),0,1e-4);
        }
        foreach(double i in new[]{355.375,400.5})
        {
            Assert.InRange(Math.Abs(scene.Field.PressureAt(scene.Mic.Left,i/Hz)-Echo(.2,i)),0,1e-4);
            Assert.InRange(Math.Abs(scene.Field.PressureAt(scene.Mic.Right,i/Hz)-Echo(.4,i)),0,1e-4);
        }
    }

    [Fact]
    public void BarrelEchoMatchesOneDimensionalAxialIntegralWithSignedDelayedReflection()
    {
        var scene=StudioScene.Read("""
            VIEW 4000 3000 3000 14
            MIC 2000 2100 1200 1 0 0 0
            PULSE 2000 1500 1200 0 1 144
            PITCH 8
            VAULT 2000 1800 1200 0 0 1 0 1 0 1200 60 1000
            REFLECT 1 0 -0.5
            """);
        var drive=Assert.Single(scene.Field.Sources).Drive;
        var take=scene.Capture(scene.Mic);
        // Both points lie on the cylinder axis, so each strip of length
        // dy contributes equally over its entire 120-degree arc.
        double Echo(double frame)
        {
            const int strips=16384;
            const double h=1e-4;
            double sum=0;
            for(int i=0;i<strips;i++)
            {
                double y=(i+.5)/strips-.5;
                double s=Math.Sqrt(R*R+(y+.3)*(y+.3));
                double r=Math.Sqrt(R*R+(y-.3)*(y-.3));
                double u=frame-1-Hz*(s+r)/C;
                double slope=Hz*(drive.At(u+h)-drive.At(u-h))/(2*h);
                sum+=R*((1/(s*s)+1/(r*r))*drive.At(u)+(1/s+1/r)*slope/C)/(s*r);
            }
            return -.5*R*sum/(6*strips);
        }
        Assert.InRange(Math.Abs(take.Left[330]),0,1e-10);
        foreach(int i in new[]{365,393,430,449,479,494})
            Assert.InRange(Math.Abs(take.Left[i]-Echo(i)),0,1e-4);
        foreach(double i in new[]{393.25,430.375})
            Assert.InRange(Math.Abs(scene.Field.PressureAt(scene.Mic.Center,i/Hz)-Echo(i)),0,1e-4);
    }

    [Fact]
    public void AbsorbingCapStillOccludesTheDirectWave()
    {
        const string free="""
            VIEW 4000 3000 3000 10
            MIC 2000 1500 2800 1 0 0 180
            PULSE 2000 1500 1200 0 1 144
            """;
        var clear=StudioScene.Read(free);
        var blocked=StudioScene.Read(free+"\nPITCH 20\nCAP 2000 1500 1200 0 0 1 1 0 0 1200 60\nREFLECT 1 0");
        Assert.True(clear.Capture(clear.Mic).Peak>.6);
        Assert.Equal(0,blocked.Capture(blocked.Mic).Peak);
    }
}
