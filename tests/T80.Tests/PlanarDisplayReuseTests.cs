using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PlanarDisplayReuseTests
{
    private const string Panel="""
        VIEW 1000 750 500 3
        MIC 800 375 250 1 0 0 0
        PULSE 187.5 312.5 187.5 0 1 24
        PULSE 156.25 281.25 250 0 -0.5 24
        FACE 500 125 0 500 625 0 500 625 500 500 125 500
        """;

    [Fact]
    public void SteppingPastCachedVisibilityFindsLaterArrivalsAndKeepsEarlierFrames()
    {
        // A delayed second source begins after the first visibility window.
        var field=StudioScene.Read(Panel.Replace("VIEW 1000 750 500 3","VIEW 1000 750 500 40")
            .Replace("187.5 0 1 24","187.5 0 1 960")
            .Replace("250 0 -0.5 24","250 12000 -0.5 480")).Field;
        var early=StudioVolume.Sample(field,240,.25,8);
        var later=StudioVolume.Sample(field,675,.25,8);
        Assert.Contains(later.Cloud,x=>x!=0);
        for(int i=0;i<later.Cloud.Length;i++)
        {
            var p=new Metres((i%8+.5)/8,(i/8%6+.5)/8,(i/48+.5)/8);
            if (field.Sources.Any(s=>s.Position==p)) continue;
            Assert.Equal((float)field.PressureAt(p,675d/48000),later.Cloud[i]);
        }
        var again=StudioVolume.Sample(field,240,.25,8);
        Assert.Equal(early.Cloud,again.Cloud);
        Assert.Equal(early.Slice,again.Slice);
    }

    [Theory]
    [InlineData("DIFFRACTION 1")]
    [InlineData("REFLECT 1 -0.5")]
    public void MovingTheCutReusesOneCompletedCloudAndSamplesTheNewHeight(string mode)
    {
        var field=StudioScene.Read(Panel+"\n"+mode).Field;
        const int frame=45;
        var first=StudioVolume.Sample(field,frame,.125,8);
        var original=first.Cloud.ToArray();
        Assert.Contains(original,x=>x!=0);
        Assert.Throws<OperationCanceledException>(()=>StudioVolume.Sample(field,frame,.25,8,new(true)));
        var moved=StudioVolume.Sample(field,frame,.25,8);
        Assert.Same(first.Cloud,moved.Cloud);
        Assert.False(first.Slice.SequenceEqual(moved.Slice));
        // One source lies on a volume centre and the other on the new cut.
        Assert.Equal(0,moved.Cloud[1+8*(2+6)]);
        Assert.Equal(0,moved.Slice[2+16*4]);
        for(int i=0;i<moved.Slice.Length;i++)
        {
            var p=new Metres((i%16+.5)/16,.75*(i/16+.5)/12,.25);
            if (p==field.Sources[1].Position) continue;
            Assert.Equal((float)field.PressureAt(p,frame/(double)field.Rate),moved.Slice[i]);
        }

        var next=StudioVolume.Sample(field,frame+1,.25,8);
        Assert.NotSame(first.Cloud,next.Cloud);
        Assert.False(original.SequenceEqual(next.Cloud));
        var back=StudioVolume.Sample(field,frame,.125,8);
        Assert.NotSame(first.Cloud,back.Cloud);
        Assert.Equal(original,back.Cloud);
        var finer=StudioVolume.Sample(field,frame,.125,12);
        Assert.NotSame(back.Cloud,finer.Cloud);
        Assert.Equal(12*9*6,finer.Cloud.Length);
        Assert.Equal(original,first.Cloud);
    }

    [Fact]
    public void CompilingAMovieStillPopulatesEveryCloudTrace()
    {
        var field=StudioScene.Read(Panel+"\nREFLECT 1 -0.5").Field;
        var direct=StudioVolume.Sample(field,45,.125,8);
        var buffered=StudioVolume.Sample(field,45,.125,8,buffer:true);
        Assert.NotSame(direct.Cloud,buffered.Cloud);
        var later=StudioVolume.Sample(field,55,.125,8);
        var moved=StudioVolume.Sample(field,55,.25,8);
        Assert.NotSame(later.Cloud,moved.Cloud);
        Assert.Contains(moved.Cloud,x=>x!=0);
        Assert.InRange(later.Cloud.Zip(moved.Cloud,(a,b)=>Math.Abs(a-b)).Max(),0,1e-5);
        Assert.Same(moved.Cloud,StudioVolume.Sample(field,55,.375,8).Cloud);
    }
}
