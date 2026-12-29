using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class DiffractionPairTests
{
    // Coordinates in metres relative to the centre of VIEW.
    private static readonly Metres[] corners=[
        new(-1,-1,-1),new(1,-1,-1),new(1,1,-1),new(-1,1,-1),
        new(-1,-1,1),new(1,-1,1),new(1,1,1),new(-1,1,1)];
    private static readonly int[][] panels=[
        [0,1,2,3],[4,5,6,7],[0,1,5,4],[1,2,6,5],[2,3,7,6],[3,0,4,7]];
    private static readonly int[][] tetra=[[6,1,3],[6,1,4],[6,3,4],[1,3,4]];
    private static readonly Metres source=new(-3,0,0), receiver=new(3,0,0);

    private static string Scene(Metres s,Metres r,int order,int[][] faces,
        Func<Metres,Metres>? transform=null,int ms=40,int delay=0)
    {
        string Point(Metres p)
        {
            var v=(transform?.Invoke(p)??p)*1000+new Metres(5000,5000,5000);
            return FormattableString.Invariant($"{v.X:R} {v.Y:R} {v.Z:R}");
        }
        var rows=faces.Select(f=>"FACE "+string.Join(" ",f.Select(i=>Point(corners[i]))));
        return $"VIEW 10000 10000 10000 {ms}\nMIC {Point(r)} 1 0 0 0\n"+
               $"DIFFRACTION {order}\nSOURCE {Point(s)} {delay}\n"+string.Join("\n",rows);
    }

    private static double[] Response(string scene,int rate=48000) =>
        new StudioRecording(StudioScene.Read(scene,rate),null).Impulses[0].Left;

    private static double Pulse(double[] h,int i)
    {
        // Unit 120-interval Hann-windowed cycle at the input clock.
        double value=0;
        for(int j=0;j<=120;j++)
        {
            double a=Math.PI*j/120;
            value+=h[i-j]*8/(3*Math.Sqrt(3))*Math.Sin(a)*Math.Sin(a)*Math.Sin(2*a);
        }
        return value;
    }

    [Fact]
    public void FourShadowPathsMatchIndependentPhysicalHeightIntegrals()
    {
        // See docs/mist-double-diffraction.md for the reference integrals.
        var h=Response(Scene(source,receiver,2,panels));
        Assert.All(Response(Scene(source,receiver,1,panels)),x=>Assert.Equal(0,x));
        // (2+2 sqrt(5))/343 at 48 kHz is 905.72165 frames before
        // MIST's causal cubic basis, whose first tap is at floor(d)+1.
        Assert.Equal(906,Array.FindIndex(h,x=>x!=0));
        Assert.Equal(.16099047638025,h.Sum(),10);
        Assert.Equal(.014251510666,Pulse(h,930),9);
        Assert.Equal(.080356922718,Pulse(h,950),9);
        Assert.Equal(-.068761802636,Pulse(h,1000),9);
        Assert.Equal(-.014516764973,Pulse(h,1050),9);
        Assert.All(Response(Scene(source,receiver,2,panels,ms:18)),x=>Assert.Equal(0,x));
    }

    [Fact]
    public void MatchBothSidesOfTheFirstSwitchWithoutSamplingThePole()
    {
        // At this instant paths around the adjacent corners have yet to
        // arrive. The disappearing first-order edge has a 0.08036 Pa jump.
        double Read(double dy,int order) =>
            Pulse(Response(Scene(source,new(3,1+dy,0),order,panels,ms:20)),915);
        Assert.Equal(0,Read(-1e-6,1));
        Assert.Equal(.080358899328,Read(1e-6,1),9);
        Assert.Equal(.042082151755,Read(-1e-6,2),8);
        Assert.Equal(.042082236353,Read(1e-6,2),8);
    }

    [Fact]
    public void GrazingPeakMayLeaveTheSecondEdgeMidPanel()
    {
        // With R=(3,1+dy,1.387), the stationary point on Q is at
        // (zP+1.387)/2 in the limit. The switching term is exactly
        // minus the D1 integral restricted to -1 <= zP <= .613.
        static double Sum(double dy)
        {
            var p=new DiffractionPair.Leg(new(-1,1,-1),new(0,0,1),new(1,0,0),2,1.5*Math.PI,
                new(Math.Sqrt(5),1,Math.PI+Math.Atan(.5)));
            var q=new DiffractionPair.Leg(new(1,1,1),new(0,0,-1),new(-1,0,0),2,1.5*Math.PI,
                new(Math.Sqrt(4+dy*dy),-.387,Math.PI-Math.Atan(dy/2)));
            var h=new double[320];
            DiffractionPair.Deposit([new(p,q)],h,8000,0,default);
            return h.Sum();
        }
        Assert.InRange(Math.Abs(Sum(1e-8)-Sum(-1e-8)+.0761955410486),0,1e-9);
    }

    [Fact]
    public void AdjacentNonorthogonalEdgesAgreeWithVertexTransformedReference()
    {
        double[] Increment(Metres s,Metres r) =>
            Response(Scene(s,r,2,tetra)).Zip(Response(Scene(s,r,1,tetra)),(a,b)=>a-b).ToArray();
        var h=Increment(new(-1.5,-1.5,-1.5),new(-1,-1,-1));
        Assert.Equal(.073528686447,h.Sum(),9);
        Assert.Equal(.01800112831,Pulse(h,700),9);
        Assert.Equal(-.00300822359,Pulse(h,780),9);
        Assert.Equal(-.00092673860,Pulse(h,870),9);
        Assert.Equal(.00113151890650,Increment(new(-2,-2,-2),new(-2,2,2)).Sum(),9);
    }

    [Fact]
    public void InclinedRearPanelRotationReciprocityAndSeamsPreserveTheResponse()
    {
        Metres Shear(Metres p) => p.X==1 ? p with {X=1+p.Y/4} : p;
        Metres Rotate(Metres p)
        {
            var v=Shear(p);
            return new(.8*v.X-.6*v.Y,.6*v.X+.8*v.Y,v.Z);
        }
        var split=panels.Skip(1).Reverse().Select(f=>f.Reverse().ToArray())
            .Append([0,1,2]).Append([3,2,0]).ToArray();
        var h=Response(Scene(source,receiver,2,panels,Shear),8000);
        Assert.Equal(.16205387694948,h.Sum(),10);
        var other=Response(Scene(receiver,source,2,split,Rotate),8000);
        for(int i=0;i<h.Length;i++) Assert.InRange(Math.Abs(h[i]-other[i]),0,1e-8);
        var delayed=Response(Scene(source,receiver,2,panels,Shear,delay:125),8000);
        for(int i=1;i<h.Length;i++) Assert.InRange(Math.Abs(h[i-1]-delayed[i]),0,1e-12);
    }

    [Fact]
    public void SubdividedRimsAreOneWedgeAndOverlaidShellsAreRejected()
    {
        string plain=Scene(source,receiver,2,panels);
        string subdivided=plain.Replace("4000 4000 4000 6000 4000 4000",
            "4000 4000 4000 5000 4000 4000 6000 4000 4000");
        Assert.Equal(Response(plain,8000),Response(subdivided,8000));
        string extra=subdivided[subdivided.IndexOf("FACE",StringComparison.Ordinal)..];
        Assert.Throws<IOException>(()=>Response(plain+"\n"+extra,8000));
    }

    [Fact]
    public void EmptyControlAndRejectedInputsAreExplicit()
    {
        Assert.Equal(Response(Scene(source,receiver,1,[])),Response(Scene(source,receiver,2,[])));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,2,panels[1..])));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,2,[..panels,panels[0]])));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,2,panels,
            p=>p==corners[6]?default:p)));
        Assert.Throws<IOException>(()=>Response(Scene(default,receiver,2,panels)));
        Assert.Throws<IOException>(()=>Response(Scene(source,default,2,panels)));
        Assert.Throws<IOException>(()=>Response(Scene(source,new(3,1,0),2,panels)));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,2,panels)+"\nT60 1"));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,2,panels)+"\nREFLECT 1 .5"));
        Assert.Throws<IOException>(()=>Response(Scene(source,receiver,3,panels)));
        Assert.Throws<IOException>(()=>StudioScene.Read(Scene(source,receiver,2,panels)));
        var scene=StudioScene.Read(Scene(source,receiver,2,panels),48000);
        var s=scene.Field.Sources.Single();
        Assert.Throws<ArgumentException>(()=>scene.Field.Kernel(s,s.Position));
        Assert.Throws<OperationCanceledException>(()=>new StudioRecording(scene,null,new(true)));
        Assert.Throws<IOException>(()=>scene.Field.PressureAt(scene.Mic.Left,.02));
    }
}
