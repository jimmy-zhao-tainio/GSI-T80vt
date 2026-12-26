using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class MistMaterialTests
{
    [Fact]
    public void ObliqueCornerMatchesFourManualImagesAtBothCapsulesAndBetweenSamples()
    {
        var scene = StudioScene.Read("""
            VIEW 3500 3000 2200 14
            MIC 2000 1500 1000 1 0 0 200
            PULSE 1000 1000 1000 137 1 24
            FACE 0 0 0 0 3000 0 0 3000 2200 0 0 2200
            REFLECT 0 0.1 0.5
            REFLECT 0.8 -0.5 0.1
            REFLECT 1 -0.3 0.3
            FACE 0 0 0 3500 0 0 3500 0 2200 0 0 2200
            REFLECT 1 0.6 -0.2
            """);
        var drive = Assert.Single(scene.Field.Sources).Drive;
        var take = scene.Capture(scene.Mic);
        Check(1.9, take.Left);
        Check(2.1, take.Right);

        void Check(double x, double[] channel)
        {
            // Mirror (1,1,1) in x=0 and y=0. Only these four images exist.
            double Distance(double dx,double dy) => Math.Sqrt(dx*dx+dy*dy);
            double direct=Distance(x-1,.5), a=Distance(x+1,.5);
            double b=Distance(x-1,2.5), ab=Distance(x+1,2.5);
            // The one- and two-bounce paths sample opposite sides of the
            // angular knot. Interpolate the x-wall taps by hand in each interval.
            double high=(x+1)/a-.8, low=(x+1)/ab;
            Assert.True(high>0 && low<.8);
            double a0=-.5+high, a1=.1+high;
            double c0=.1-.75*low, c1=.5-.5*low;
            double Expected(double frame)
            {
                double P(double r,int lag) => drive.At(frame-48000*(.000137+r/343)-lag)/r;
                return P(direct,0) + a0*P(a,0) + a1*P(a,1)
                    + .6*P(b,0) - .2*P(b,1)
                    + .6*c0*P(ab,0) + (.6*c1-.2*c0)*P(ab,1) - .2*c1*P(ab,2);
            }
            for (int i=0;i<channel.Length;i++)
            {
                Assert.Equal(Expected(i),channel[i],10);
                double between=scene.Field.PressureAt(new(x,1.5,1),(i+.37)/48000);
                Assert.Equal(Expected(i+.37),between,10);
            }
        }
    }

    [Fact]
    public void MistCloudShowsTheDelayedPolarityReversedReflection()
    {
        var scene = StudioScene.Read("""
            VIEW 4000 4000 4000 12
            MIC 1800 1700 1000 1 0 0 180
            PULSE 875 1125 1125 0 1 120
            FACE 0 0 0 0 4000 0 0 4000 4000 0 0 4000
            REFLECT 1 0 -0.75
            """);
        // Cell (6,4,4) at (1.625,1.125,1.125) is 2.5 m from the image.
        // The direct pulse has completely passed at this instant.
        var volume=StudioVolume.Sample(scene.Field,393,1.125,16);
        double expected=-.75*scene.Field.Sources[0].Drive.At(393-1-48000*2.5/343)/2.5;
        Assert.True(expected<-.29);
        Assert.InRange(Math.Abs(volume.Cloud[(4*16+4)*16+6]-expected),0,1e-6);
    }
}
