using System.Diagnostics;
using MistVoice;
using T80.Acoustics;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

public sealed class PlanarFieldTests(ITestOutputHelper log)
{
    private const int Hz=48000;
    private static readonly Metres Room=new(6,4.4,2.6);
    private static readonly Metres Window=new(8,8,8);
    private static readonly Metres Speaker=new(1.5,1.1,1.25);
    private static readonly Metres[] Axes=[new(.8,.6,0),new(-.48,.64,.6),new(.36,-.48,.8)];

    private static Metres Rotate(Metres p) => Axes[0]*p.X+Axes[1]*p.Y+Axes[2]*p.Z;
    private static Metres Translate(Metres p) => new Metres(4,3,2)+Rotate(p);

    private static PlaneFace[] Chamber(bool tilted=false)
    {
        Metres x=new(Room.X,0,0), y=new(0,Room.Y,0), z=new(0,0,Room.Z);
        PlaneFace Wall(Metres p, Metres u, Metres v)
        {
            Metres[] corners=[p,p+u,p+u+v,p+v];
            return new(tilted ? Array.ConvertAll(corners,Translate) : corners);
        }
        // Opposite faces deliberately share their winding.
        return [Wall(default,x,y),Wall(z,x,y),Wall(default,z,x),Wall(y,z,x),Wall(default,y,z),Wall(x,y,z)];
    }

    private static PlaneFace Panel(double x, double lo, double hi, double bottom=.25, double top=2) =>
        new([new(x,lo,bottom),new(x,hi,bottom),new(x,hi,top),new(x,lo,top)]);

    private static double PeakTime(double distance, double delay=0) => delay+distance/343+2d/Hz;

    private static double MaxError(double[] a, double[] b)
    {
        Assert.Equal(a.Length,b.Length);
        return a.Zip(b,(x,y)=>Math.Abs(x-y)).Max();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FortyMillisecondsAgreeWithIndependentRectangularSolver(bool tilted)
    {
        // For the left capsule the first seventh-order path is 38.942 ms long.
        // Two distinct images arrive at 33.763 ms. Check every signed sample.
        var s=new Radiator(Speaker,0,new([-.5,1,-.5]));
        var mic=new Capsules(new(3,2.7,1.3),new(1,0,0),.18);
        var box=new ChamberReference(Room,Hz,1920,[s]);
        var clock=Stopwatch.StartNew();
        var reference=box.Compile(mic).Render([s.Drive]);
        double baseline=clock.Elapsed.TotalMilliseconds;
        var source=tilted ? s with { Position=Translate(s.Position) } : s;
        var moved=tilted ? mic with { Center=Translate(mic.Center),Axis=Rotate(mic.Axis) } : mic;
        var faces=Chamber(tilted);
        clock.Restart();
        var general=new StudioField(tilted ? new(12,12,12) : Room,Hz,box.Length,[source],faces);
        var transfer=general.Compile(moved);
        double compiled=clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var result=transfer.Render([source.Drive]);
        double render=clock.Elapsed.TotalMilliseconds;
        double peak=Math.Max(MaxError(reference.Left,result.Left),MaxError(reference.Right,result.Right));
        double rms=Math.Sqrt(reference.Left.Concat(reference.Right)
            .Zip(result.Left.Concat(result.Right),(a,b)=>(a-b)*(a-b)).Average());
        log.WriteLine($"Stereo 40 ms, tilted {tilted}, rectangular {baseline:F3} ms, "+
            $"general compile {compiled:F3} ms, render {render:F3} ms, peak error {peak:G6} Pa, RMS {rms:G6} Pa");
        Assert.True(reference.Peak>.1);
        Assert.InRange(peak,0,2e-10);

        // Independent, real-valued observation times, including wavefront overlap.
        double maxP=0,maxV=0,maxI=0;
        foreach (double ms in new[]{6.21928145,9.69167427,33.76272044,38.94182})
        {
            double t=ms*.001+2.375/Hz;
            var expected=box.At(mic.Left,t);
            var actual=general.At(moved.Left,t);
            Metres Direction(Metres v) => tilted ? Rotate(v) : v;
            maxP=Math.Max(maxP,Math.Abs(expected.Pressure-actual.Pressure));
            maxV=Math.Max(maxV,(Direction(expected.Velocity)-actual.Velocity).Length);
            maxI=Math.Max(maxI,(Direction(expected.Intensity)-actual.Intensity).Length);
        }
        log.WriteLine($"Continuous probes, max errors {maxP:G6} Pa, {maxV:G6} m/s, {maxI:G6} W/m2");
        Assert.InRange(maxP,0,2e-10);
        Assert.InRange(maxV,0,2e-12);
        Assert.InRange(maxI,0,2e-12);
    }

    [Fact]
    public void OrthogonalEdgeAndCornerEachContributeOnce()
    {
        var s=new Radiator(Speaker,0,new([1]));
        var box=new ChamberReference(Room,Hz,960,[s]);
        var general=new StudioField(Room,Hz,960,[s],Chamber());
        // The ray to twice the source coordinates hits the origin. All six
        // permutations of the three low planes represent the same reflection.
        foreach (var x in new[]{Speaker*2,new Metres(3,2.2,1.3),new Metres(3,2.2-1e-6,1.3),new Metres(3,2.2+1e-6,1.3)})
            Assert.InRange(MaxError(box.Kernel(s,x),general.Kernel(s,x)),0,2e-10);
    }

    [Fact]
    public void ObliqueTriangleReturnsSignedPressureVelocityAndFluxOnTheOutgoingRay()
    {
        // x+y+z=6 mirrors (1,1,1) to (3,3,3). The crest reaches the
        // observation point along (-2,-1,-1), with spreading 1/sqrt(6).
        var face=new PlaneFace([new(6,0,0),new(0,6,0),new(0,0,6)]);
        var s=new Radiator(new(1,1,1),.000137,new([-1,0,1]));
        var field=new StudioField(Window,Hz,480,[s],[face]);
        Metres image=new(3,3,3), x=new(1,2,2);
        double r=Math.Sqrt(6),t=PeakTime(r,s.Delay);
        var reading=field.At(x,t);
        double pressure=-1/r;
        // The direct bipolar pulse has zero time integral. At the reflected
        // negative peak, half a negative sample has passed the receiver.
        double speed=pressure*(1d/343+.5/(r*Hz))/1.2;
        var direction=(x-image)*(1/r);
        Assert.Equal(pressure,reading.Pressure,10);
        Assert.InRange((reading.Velocity-direction*speed).Length,0,1e-12);
        Assert.InRange((reading.Intensity-direction*(pressure*speed)).Length,0,1e-12);

        // Spherical patch centred at the virtual source. dΩ = dφ d(cos θ).
        double power=field.Power(t,(u,v)=>{
            double z=-.5+.2*v, a=Math.Sqrt(1-z*z), phi=3.4+.4*u;
            var n=new Metres(a*Math.Cos(phi),a*Math.Sin(phi),z);
            return (image+n*r,n*(r*r*.4*.2));
        },5,4);
        Assert.Equal(r*r*.4*.2*pressure*speed,power,12);
    }

    [Fact]
    public void DistinctPathsAtTheSameDelayAddEvenWhenTheirNormalVelocitiesCancel()
    {
        var s=new Radiator(new(3,1,1),0,new([1,0,-1]));
        var field=new StudioField(Window,Hz,650,[s],[Panel(1,0,4),Panel(5,0,4)]);
        double r=Math.Sqrt(17);
        var v=field.At(new(3,2,1),PeakTime(r));
        Assert.Equal(2/r,v.Pressure,10);
        Assert.Equal(0,v.Velocity.X,12);
        Assert.Equal(2/(r*r)*(1d/343+.5/(r*Hz))/1.2,v.Velocity.Y,12);
    }

    [Fact]
    public void FiniteEdgesAreClosedAndSplittingAtTheHitDoesNotDoublePressure()
    {
        var s=new Radiator(new(2,1,1),0,new([1]));
        var lower=Panel(1,0,2);
        var half=new StudioField(Window,Hz,480,[s],[lower]);
        var split=new StudioField(Window,Hz,480,[s],[lower,Panel(1,2,4)]);
        var whole=new StudioField(Window,Hz,480,[s],[Panel(1,0,4)]);
        foreach (double dy in new[]{-1e-6,0,1e-6})
        {
            Metres x=new(2,3+dy,1);
            double r=Math.Sqrt(4+(2+dy)*(2+dy));
            Assert.Equal(dy<=0 ? 1/r : 0,half.At(x,PeakTime(r)).Pressure,10);
            Assert.InRange(MaxError(whole.Kernel(s,x),split.Kernel(s,x)),0,2e-10);
        }
    }

    [Fact]
    public void BlockerOnEitherPhysicalLegSuppressesTheReflectionButNotTheDirectPath()
    {
        // The incident and reflected legs cross x=2 at y=1.5 and 2.5.
        // The direct segment stays at x=3 and cannot touch the blocker.
        var mirror=Panel(1,0,4);
        var blocker=Panel(2,1.4,1.6);
        foreach (bool reverse in new[]{false,true})
        {
            var s=new Radiator(new(3,reverse?3:1,1),0,new([1]));
            Metres receiver=new(3,reverse?1:3,1);
            var clear=new StudioField(Window,Hz,680,[s],[mirror]);
            var blocked=new StudioField(Window,Hz,680,[s],[mirror,blocker]);
            double r=Math.Sqrt(20);
            Assert.Equal(1/r,clear.At(receiver,PeakTime(r)).Pressure,10);
            Assert.Equal(0,blocked.At(receiver,PeakTime(r)).Pressure,10);
            Assert.Equal(.5,blocked.At(receiver,PeakTime(2)).Pressure,10);
        }
    }

    [Fact]
    public void OccludedDirectAndFirstOrderPathsDoNotRuleOutTheSecondBounce()
    {
        // At y=1.25 the direct ray crosses x=3. Single reflections cross
        // x=2.5 and 3.5. Double reflections cross x=2 and 4. Leave only
        // the route via x=1 then x=5 open. The final image is (11,1,1).
        var mask=new PlaneFace([new(2.4,1.25,.25),new(4.2,1.25,.25),
            new(4.2,1.25,2),new(2.4,1.25,2)]);
        var s=new Radiator(new(3,1,1),0,new([1]));
        var field=new StudioField(Window,Hz,1200,[s],[Panel(1,0,4),Panel(5,0,4),mask]);
        Metres x=new(3,3,1);
        double r=Math.Sqrt(68);
        double[] kernel=field.Kernel(s,x);
        Assert.All(kernel.Take((int)(Hz*r/343)),v=>Assert.Equal(0,v));
        Assert.Equal(1/r,kernel.Sum(),10);
        Assert.Equal(1/r,field.At(x,PeakTime(r)).Pressure,10);
    }

    [Fact]
    public void ConcaveOpeningMatchesThreePanelsWithAnEmptyDoorway()
    {
        var entrance=new PlaneFace([new(2,0,0),new(2,1,0),new(2,1,1.6),new(2,2,1.6),
            new(2,2,0),new(2,4,0),new(2,4,3),new(2,0,3)]);
        var s=new Radiator(new(1,1.5,1),0,new([1]));
        var wall=new StudioField(Window,Hz,480,[s],[entrance]);
        var parts=new StudioField(Window,Hz,480,[s],[Panel(2,0,1,0,3),Panel(2,2,4,0,3),Panel(2,1,2,1.6,3)]);
        foreach (var x in new[]{new Metres(3,1.5,1),new Metres(3,2.5,1),new Metres(3,3,1),new Metres(3,1.5,2.6)})
        {
            double r=(x-s.Position).Length;
            double expected=x.Y==1.5 && x.Z==1 ? .5 : 0;
            Assert.Equal(expected,wall.At(x,PeakTime(r)).Pressure,10);
            Assert.InRange(MaxError(wall.Kernel(s,x),parts.Kernel(s,x)),0,2e-10);
        }
    }

    [Fact]
    public void InvalidSurfaceGeometryIsReported()
    {
        Assert.Throws<IOException>(()=>new PlaneFace([new(0,0,0),new(1,0,1),new(2,0,2)]));
        Assert.Throws<IOException>(()=>new PlaneFace([new(0,0,0),new(2,0,0),new(2,2,0),new(0,2,.1)]));
        Assert.Throws<IOException>(()=>new PlaneFace([new(0,0,0),new(2,2,0),new(0,2,0),new(2,0,0)]));
    }
}
