using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PlanarPropagationTests
{
    private static readonly Metres Box = new(6,4.4,2.6);
    private const int Hz=48000;

    [Fact]
    public void FullHeightDividerCannotLeakThroughAnExactFloorOrCeilingContact()
    {
        PlaneFace[] faces=[
            new([new(0,0,0),new(6,0,0),new(6,4.4,0),new(0,4.4,0)]),
            new([new(0,0,2.6),new(6,0,2.6),new(6,4.4,2.6),new(0,4.4,2.6)]),
            new([new(3,0,0),new(3,4.4,0),new(3,4.4,2.6),new(3,0,2.6)])];
        var s=new Radiator(new(1,2.2,1.3),0,new([1]));
        var f=new StudioField(Box,Hz,960,[s],faces);
        // Both candidate reflections land exactly on a seam of the divider.
        Assert.All(f.Kernel(s,new(5,2.2,1.3)),v=>Assert.Equal(0,v));
    }

    private static readonly PlaneFace[] Partition=[
        new([new(2,.5,.5),new(2,3.8,.5),new(2,3.8,2.4),new(2,.5,2.4)]),
        new([new(3.1,2.7,.1),new(4.5,4.1,.1),new(4.5,4.1,2.5),new(3.1,2.7,2.5)]),
        new([new(-1,4,0),new(7,4,0),new(7,4,3),new(-1,4,3)]),
        new([new(0,0,.2),new(5,0,.45),new(5,4,.45),new(0,4,.2)])];

    [Fact]
    public void CachedVolumeAndMovingSliceAreSamplesOfTheDirectSolution()
    {
        Radiator[] sources=[
            new(new(1,1,1),.0004,new(Enumerable.Repeat(.25,800).ToArray())),
            new(new(3,3,1),.0021,new(Enumerable.Repeat(-.4,410).ToArray()))];
        var f=new StudioField(Box,Hz,960,sources,Partition);
        var pair=new Capsules(new(3.5,2,1.4),new(1,.2,.1),.18);
        var take=f.Compile(pair).Render(sources.Select(s=>s.Drive).ToArray());
        var arrivals=f.World!.Beams(sources[0].Position,default);
        int checks=0;
        foreach (var (at,height,res) in new[]{(728,1.25,12),(796,1.25,12),(316,1.7,12),(959,.9,16),(728,1.25,12)})
        {
            var v=StudioVolume.Sample(f,at,height,res);
            void Compare(float[] samples,int nx,int ny,int nz)
            {
                for(int i=0;i<samples.Length;i+=7)
                {
                    var p=new Metres(Box.X*((i%nx)+.5)/nx,Box.Y*((i/nx%ny)+.5)/ny,
                        nz==1 ? height : Box.Z*(i/nx/ny+.5)/nz);
                    double expected=f.World.OnSurface(p) ? 0 : f.At(p,at/(double)Hz).Pressure;
                    Assert.InRange(Math.Abs(expected-samples[i]),0,1e-6);
                    if (Math.Abs(expected)>1e-5) checks++;
                }
            }
            Compare(v.Cloud,v.Nx,v.Ny,v.Nz);
            Compare(v.Slice,v.SectionWidth,v.SectionHeight,1);
        }
        Assert.True(checks>100);
        Assert.Same(arrivals,f.World.Beams(sources[0].Position,default));
        var after=f.Compile(pair).Render(sources.Select(s=>s.Drive).ToArray());
        Assert.Equal(take.Left,after.Left);
        Assert.Equal(take.Right,after.Right);
    }

    [Fact]
    public void ReversingAnObliquePathAndPolygonWindingsPreservesTheTransfer()
    {
        var reversed=Partition.Reverse().Select(p=>new PlaneFace(p.Vertices.Reverse().ToArray())).ToArray();
        var random=new Random(145);
        Metres Point()=>new(.5+random.NextDouble()*5,.5+random.NextDouble()*3,1+random.NextDouble()*1.2);
        double[] Kernel(PlaneFace[] faces,Metres a,Metres b)
        {
            var s=new Radiator(a,0,new([1]));
            return new StudioField(Box,Hz,960,[s],faces).Kernel(s,b);
        }
        int paths=0;
        for(int i=0;i<24;i++)
        {
            var a=Point(); var b=Point();
            var left=Kernel(Partition,a,b);
            var right=Kernel(reversed,b,a);
            Assert.InRange(left.Zip(right,(p,q)=>Math.Abs(p-q)).Max(),0,1e-10);
            if (left.Count(v=>Math.Abs(v)>1e-6)>4) paths++;
        }
        Assert.True(paths>5);
    }
}
