using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PressureDetailTests
{
    private const string Free="""
        PLANES 8 Reference
        TONES 2000 5300
        VOLUME 12
        DETAIL 3
        VIEW 480 320 320 3
        MIC 410 160 160 1 0 0 0
        DIFFRACTION 2
        PULSE 70 160 160 0 1 24
        """;

    [Fact]
    public void DetailIsOptionalAndIncludedInTheMemoryLimit()
    {
        foreach(var mode in new[]{"","DETAIL 1"})
        {
            var study=PressureStudy.Read(Free.Replace("DETAIL 3",mode));
            Assert.Null(study.SelectDetail(study.Current.Planes[2]));
        }
        foreach(var invalid in new[]{"0","2","4","5","3 3"})
            Assert.Throws<IOException>(()=>PressureStudy.Read(Free.Replace("DETAIL 3","DETAIL "+invalid)));
        var large=Free.Replace("PLANES 8","PLANES 72");
        Assert.NotNull(PressureStudy.Read(large.Replace("DETAIL 3","")));
        Assert.Throws<IOException>(()=>PressureStudy.Read(large));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RefinedSectionContainsOriginalCentresAndNewPhysicalObservations(int axis)
    {
        var study=PressureStudy.Read(Free);
        var c=study.Current;
        var grid=study.SelectGrid();
        var plane=c.Planes[axis];
        var detail=study.SelectDetail(plane)!;
        Assert.Same(detail,study.SelectDetail(plane));
        Assert.Equal(24,detail.Size);
        Assert.Equal(0,detail.Completed);
        study.Compile(c.Planes,default,grid);
        var initial=grid.Snapshot(50,0,plane);
        Assert.Equal(64,initial.Slice.Length);
        Assert.Throws<OperationCanceledException>(()=>study.Compile([],new(true),grid,detail));
        Assert.False(detail.Complete);
        Assert.Same(initial,grid.Snapshot(50,0,plane));
        study.Compile([],default,grid,detail);
        Assert.True(detail.Complete);
        Assert.Equal(576,detail.Completed);
        var refined=grid.Snapshot(50,0,detail);
        Assert.Equal((24,24),(refined.SectionWidth,refined.SectionHeight));
        Assert.Equal(initial.Cloud,refined.Cloud);
        Assert.Same(refined,grid.Snapshot(50,0,detail));
        for(int i=0;i<plane.Count;i++)
        {
            int nested=3*(i%8)+1+24*(3*(i/8)+1);
            Assert.Equal(plane.Point(i),detail.Point(nested));
            Assert.Equal(initial.Slice[i],refined.Slice[nested]);
        }

        // Include non-nested points on both sides of any symmetry plane.
        var source=c.Scene.Field.Sources.Single();
        for(int i=0;i<detail.Count;i++)
        {
            double r=(detail.Point(i)-source.Position).Length;
            double expected=source.Drive.At(50-48000*r/343)/r;
            Assert.Equal((float)expected,refined.Slice[i],5);
        }
        c.Excite(1);
        Assert.Equal(grid.Count,grid.Completed);
        Assert.Same(detail,study.SelectDetail(plane));
        Assert.Contains(grid.Snapshot(65,0,detail).Slice,p=>p!=0);
        var geometric=grid.Snapshot(65,3,detail);
        Assert.Equal(168,geometric.SectionWidth);
        var incident=grid.Snapshot(65,1,detail);
        Assert.Equal(incident.Slice,geometric.Slice);
        for(int i=0;i<detail.Count;i++)
        {
            int j=7*(i%24)+3+168*(7*(i/24)+3);
            Assert.Equal(detail.Value(i,65,3),geometric.Slice[j],5);
        }
        Assert.All(grid.Snapshot(65,2,detail).Slice,p=>Assert.Equal(0,p));
        Assert.NotSame(detail,study.SelectDetail(c.Planes[(axis+1)%3]));
        Assert.NotSame(detail,study.SelectDetail(plane));
        Assert.True(c.Move(axis,.11));
        var moved=study.SelectDetail(c.Planes[axis])!;
        Assert.NotSame(detail,moved);
        Assert.False(moved.Complete);
        study.Compile(c.Planes,default,grid,moved);
        Assert.True(moved.Complete);
        var p=moved.Point(20);
        Assert.Equal(.11,axis==0 ? p.X : axis==1 ? p.Y : p.Z);
        c.Excite(0);
        Assert.Equal(initial.Cloud,grid.Snapshot(50,0,moved).Cloud);
    }
}
