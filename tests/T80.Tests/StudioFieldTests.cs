using System.Diagnostics;
using MistVoice;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioFieldTests
{
    private static readonly Metres Box = new(6,4.4,2.6);
    private static readonly Capsules Pair = new(new(3,2.7,1.3),new(1,0,0),.18);
    private static readonly Radiator First = new(new(1.5,1.1,1.25),.000137,new([.1,.2,-.4,.1]));
    private static readonly Radiator Last = new(new(4.5,1.1,1.25),.000137,new([-.1,-.2,.4,-.1]));

    private static StudioField Chamber(int frames,params Radiator[] sources) =>
        new(Box,48000,frames,sources,MistFixtures.BoxFaces(Box));

    [Fact]
    public void DirectPressureHasTheSpecifiedTravelTimeAndAbsoluteAmplitude()
    {
        var field = Chamber(2000,First);
        var at = First.Position + new Metres(.75,0,0);
        double arrival = First.Delay+.75/343;
        Assert.Equal(0,field.At(at,arrival-1e-8).Pressure);
        Assert.Equal(.2/.75,field.At(at,arrival+3d/48000).Pressure,12);
        Assert.Throws<ArgumentException>(() => field.At(First.Position,.003));
        Assert.Throws<IOException>(() => field.Check(new(First.Position,new(1,0,0),0)));
        Assert.Throws<IOException>(() => field.Check(Pair with { Axis = default }));
    }

    [Fact]
    public void RigidWallsAndNodalPlaneHaveDifferentZeroQuantities()
    {
        var field = Chamber(1500,First,Last);
        var reference = new ChamberReference(Box,field.Rate,field.Length,field.Sources);
        double maxSpeed = 0, wallPressure = 0;
        var center = Pair.Center;
        for (int i=0; i<1400; i++)
        {
            double t = (i+.27)/48000;
            var plane = field.At(center,t);
            Assert.True(Math.Abs(plane.Pressure)<1e-11);
            maxSpeed = Math.Max(maxSpeed,Math.Abs(plane.Velocity.X));
            for (int j=0; j<3; j++)
            {
                var n = j switch { 0 => new Metres(1,0,0), 1 => new(0,1,0), _ => new(0,0,1) };
                foreach (double offset in new[] {0,n.Dot(Box)})
                {
                    // Finite polygons exclude receivers on their surface.
                    // Check the exact wall limit in the independent image series.
                    var wall = Pair.Left + n*(offset-n.Dot(Pair.Left));
                    if (i==0) Assert.Throws<ArgumentException>(()=>field.At(wall,t));
                    var r = reference.At(wall,t);
                    Assert.True(Math.Abs(n.Dot(r.Velocity))<1e-12);
                    Assert.True(Math.Abs(r.Flux(n))<1e-12);
                    wallPressure = Math.Max(wallPressure,Math.Abs(r.Pressure));

                    // Compare the actual polygon field 1 mm inside each face.
                    var inside=wall+n*(offset==0 ? .001 : -.001);
                    var actual=field.At(inside,t);
                    var expected=reference.At(inside,t);
                    Assert.InRange(Math.Abs(actual.Pressure-expected.Pressure),0,2e-10);
                    Assert.InRange((actual.Velocity-expected.Velocity).Length,0,2e-12);
                }
            }
        }
        Assert.True(maxSpeed>1e-5 && wallPressure>.01);
    }

    [Fact]
    public void ReusableKernelPreservesAbsolutePressureAndDoesNotAssumeSymmetry()
    {
        var field = Chamber(1200,First,Last);
        var pair = Pair with { Axis = new(1,1,2) };
        var h = field.Compile(pair);
        var take = h.Render([First.Drive,Last.Drive]);
        var one = h.Render([First.Drive,new([0])]);
        Assert.True(one.Peak>0 && take.Peak>0);
        var single = Chamber(1200,First);
        for (int i=0; i<field.Length; i++)
        {
            double t = (double)i/field.Rate;
            Assert.Equal(field.At(pair.Left,t).Pressure,take.Left[i],10);
            Assert.Equal(field.At(pair.Right,t).Pressure,take.Right[i],10);
            Assert.Equal(single.At(pair.Right,t).Pressure,one.Right[i],10);
        }
    }

    [Fact]
    public void CurvedSurfacePowerUsesOrientationAndSphericalNearField()
    {
        var s = new Radiator(First.Position,0,new([1]));
        var field = Chamber(200,s);
        const double r=.25;
        double t = r/StudioField.C+2d/48000;
        // The middle of the unit cardinal pulse is one. Its integral so
        // far is half a sample by symmetry.
        double expected = 4*Math.PI*(1/StudioField.C+0.5/(r*48000))/StudioField.Rho;
        foreach (int sign in new[] {-1,1})
        {
            double watts=field.Power(t,(u,v)=>{
                double z=2*v-1, a=Math.Sqrt(1-z*z);
                var n=new Metres(a*Math.Cos(Math.Tau*u),a*Math.Sin(Math.Tau*u),z);
                return (s.Position+n*r, n*(sign*4*Math.PI*r*r));
            },9,7);
            Assert.Equal(sign*expected,watts,11);
        }
    }

    [Fact]
    public void ReferenceExperiment()
    {
        if (Environment.GetEnvironmentVariable("T80_STUDIO_OUT") is not { } dir) return;
        var recipe = new StudioRecipe(Environment.GetEnvironmentVariable("T80_STUDIO_IR")!,12000,1000);
        var scene = StudioScene.Read(recipe.Initial);
        var field = scene.Field;
        Assert.Equal(4800,field.Length);
        Assert.Equal(Pair,scene.Mic);
        foreach (bool moved in new[] {false,true})
        {
            var pair = moved ? Pair with { Center = new(3.05,2.7,1.3) } : Pair;
            var take = scene.Capture(pair);
            double sum = take.Left.Zip(take.Right,(l,r)=>Math.Abs(l+r)).Max();
            Assert.True(take.Peak>.001 && (moved ? sum>.001 : sum<1e-11));
            StudioAudio.Save(Path.Combine(dir,moved?"moved.wav":"center.wav"),field.Rate,take.Left,take.Right);
        }
        // Retain the historical image-count benchmark for the reference.
        var signals = field.Sources.Select(s=>s.Drive).ToArray();
        var rows = new List<string>{"ms,images_per_source,kernels_ms,both_channels_ms,peak"};
        foreach (int ms in new[]{10,25,50,100,200,500})
        {
            var f = new ChamberReference(Box,field.Rate,ms*48,field.Sources);
            double Median(Func<object> op)
            {
                op();
                return Enumerable.Range(0,7).Select(_ => {
                    var sw = Stopwatch.StartNew(); op(); return sw.Elapsed.TotalMilliseconds;
                }).Order().ElementAt(3);
            }
            var h = f.Compile(Pair);
            double compile = Median(()=>f.Compile(Pair)), render = Median(()=>h.Render(signals));
            rows.Add(FormattableString.Invariant($"{ms},{f.Images(field.Sources[0],f.Duration).Count()},{compile:F5},{render:F5},{h.Render(signals).Peak:G8}"));
        }
        File.WriteAllLines(Path.Combine(dir,"stereo-cost.csv"),rows);
    }
}
