using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioAxialTests
{
    private static PlaneFace X(double x,double from=0,double to=4) =>
        new([new(x,from,0),new(x,to,0),new(x,to,4),new(x,from,4)]);

    [Fact]
    public void FullWindowBetweenTwoPanelsAgreesWithImageLattice()
    {
        const string text="""
            VIEW 4200 4000 4000 520
            MIC 2990 2100 1950 0 1 0 100
            SOURCE 860 1730 1800 57
            FACE 100 0 0 100 4000 0 100 4000 4000 100 0 4000
            FACE 4100 0 0 4100 4000 0 4100 4000 4000 4100 0 4000
            """;
        var scene=StudioScene.Read(text,48000);
        var actual=Assert.Single(new StudioRecording(scene,null).Impulses);
        Assert.Equal(24960,actual.Left.Length);
        foreach(var (mic,h) in new[]{(scene.Mic.Left,actual.Left),(scene.Mic.Right,actual.Right)})
        {
            // The two image families are ±0.76 + 8n relative to x = 0.1.
            var expected=new double[h.Length];
            for(int n=-25;n<=25;n++)
                foreach(double sign in new[]{-1d,1d})
                {
                    var p=new Metres(.1+sign*.76+8*n,1.73,1.8);
                    double d=(mic-p).Length;
                    StudioField.Deposit(expected,(.000057+d/343)*48000,1/d);
                }
            Assert.Contains(h.Skip(23040),v=>Math.Abs(v)>1e-4);
            Assert.InRange(h.Zip(expected,(a,b)=>Math.Abs(a-b)).Max(),0,1e-11);
        }
        Assert.Throws<IOException>(()=>StudioScene.Read(text.Replace("SOURCE 860 1730 1800 57","PULSE 860 1730 1800 57 1 120")));
        Assert.Throws<IOException>(()=>StudioScene.Read(text.Replace("4000 520","4000 3001"),48000));
    }

    [Fact]
    public void ThreeWayTiesAndCoincidentArrivalsSurviveAngularSplits()
    {
        PlaneFace y=new([new(0,0,0),new(4,0,0),new(4,0,4),new(0,0,4)]);
        PlaneFace z=new([new(0,0,0),new(4,0,0),new(4,4,0),new(0,4,0)]);
        var sources=new Radiator[]{new(new(1,1,1),0,new([1])),new(new(2,1,2),.001,new([1]))};
        var world=new StudioField(new(4,4,4),48000,1440,sources,[z,X(0),y]);
        var mic=new Metres(2,2,2);
        var search=Assert.IsType<AxialPaths>(AxialPaths.Create(world));
        var keys=search.Search(mic,default);
        var paths=search.Fold(keys[0],sources[0],mic,world.Duration,default).ToArray();
        Assert.Equal(8,paths.Length);
        Assert.Equal(3,paths.Count(p=>p.Hits.Length==1));
        Assert.Single(paths,p=>p.Hits.Length==3);
        Compare(world,mic);
        Assert.Throws<OperationCanceledException>(()=>search.Search(mic,new(true)));
    }

    [Fact]
    public void OcclusionGapsAngledBlockersAndSignedMaterialTailsAgreeWithForwardSearch()
    {
        var scene=StudioScene.Read("""
            VIEW 4200 4000 4000 30
            MIC 2970 2110 1300 0 1 0 180
            SOURCE 610 1440 905 21
            SOURCE 610 2420 905 0
            FACE 100 0 0 100 4000 0 100 4000 4000 100 0 4000
            REFLECT 0 0.32 -0.3
            REFLECT 1 0.9
            FACE 4100 0 0 4100 4000 0 4100 4000 4000 4100 0 4000
            FACE 2000 0 0 2000 1650 0 2000 1650 4000 2000 0 4000
            FACE 2000 2180 0 2000 4000 0 2000 4000 4000 2000 2180 4000
            REFLECT 1 -0.45
            FACE 0 0 0 4200 0 0 4200 4000 0 0 4000 0
            FACE 1700 1200 440 2500 1400 440 2700 2200 440 1600 2410 440
            FACE 1230 1700 0 1520 2450 0 1520 2450 1800 1230 1700 1800
            REFLECT 1 0
            """,48000);
        Compare(scene.Field,scene.Mic.Left);
        Compare(scene.Field,scene.Mic.Right);
        var takes=new StudioRecording(scene,null).Impulses;
        for(int i=0;i<takes.Length;i++)
        {
            Assert.Equal(scene.Field.Kernel(scene.Field.Sources[i],scene.Mic.Left),takes[i].Left);
            Assert.Equal(scene.Field.Kernel(scene.Field.Sources[i],scene.Mic.Right),takes[i].Right);
        }
    }

    private static void Compare(StudioField f,Metres mic)
    {
        var search=Assert.IsType<AxialPaths>(AxialPaths.Create(f));
        var keys=search.Search(mic,default);
        for(int i=0;i<f.Sources.Length;i++)
        {
            var s=f.Sources[i];
            var paths=search.Fold(keys[i],s,mic,f.Duration,default).ToArray();
            var expected=f.World!.ReceiverPaths(s,mic,f.Duration,f.Materials,default).ToArray();
            Assert.Equal(expected.Select(p=>p.Image),paths.Select(p=>p.Image));
            for(int j=0;j<paths.Length;j++) Assert.Equal(expected[j].Hits,paths[j].Hits);
        }
    }

    [Fact]
    public void ObliqueAndConcaveMirrorsKeepTheGeneralSolver()
    {
        PlaneFace oblique=new([new(1,0,0),new(2,4,0),new(2,4,4),new(1,0,4)]);
        PlaneFace concave=new([new(0,0,0),new(3,0,0),new(1,1,0),new(3,4,0),new(0,4,0)]);
        var s=new Radiator(new(.5,2,2),0,new([1]));
        foreach(var mirror in new[]{oblique,concave})
            Assert.Null(AxialPaths.Create(new(new(4,4,4),48000,480,[s],[mirror])));
    }
}
