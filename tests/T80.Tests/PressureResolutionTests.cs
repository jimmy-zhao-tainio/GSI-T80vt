using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PressureResolutionTests
{
    private const string Free="""
        PLANES 8 Reference
        TONES 2000
        VOLUME 12
        DETAIL 3
        VIEW 480 320 320 3
        MIC 410 160 160 1 0 0 0
        DIFFRACTION 2
        PULSE 70 160 160 0 1 24
        """;

    [Fact]
    public void DenseBankUsesPhysicalCentresAndRetainsTheOriginalVolumeAndSection()
    {
        var study=PressureStudy.Read(Free);
        var c=study.Current;
        var grid=study.SelectGrid();
        var section=study.SelectDetail(c.Planes[2])!;
        study.Compile(c.Planes,default,grid,section);
        var original=grid.Snapshot(50,0,section);
        var dense=study.CreateDenseGrid(grid);
        Assert.Throws<OperationCanceledException>(()=>study.Compile([],new(true),grid,section,dense));
        Assert.False(dense.Available);
        Assert.Same(original,grid.Snapshot(50,0,section));

        study.Compile([],default,grid,section,dense);
        var full=dense.Snapshot(50,0,section);
        Assert.True(dense.Complete);
        Assert.Equal(18*12*12,dense.Completed);
        Assert.Equal((18,12,12),(full.Nx,full.Ny,full.Nz));
        Assert.Equal((12,8,8),(c.Nx,c.Ny,c.Nz));
        Assert.Same(grid,study.SelectGrid());
        Assert.Same(original,grid.Snapshot(50,0,section));
        Assert.Same(section,study.SelectDetail(c.Planes[2]));
        Assert.Equal(original.Slice,full.Slice);

        Assert.Contains(full.Cloud,p=>p>1);
        Assert.Contains(full.Cloud,p=>p< -1);
        var source=c.Scene.Field.Sources.Single();
        for(int z=0;z<12;z++)
        for(int y=0;y<12;y++)
        for(int x=0;x<18;x++)
        {
            var point=new Metres(.48*(x+.5)/18,.32*(y+.5)/12,.32*(z+.5)/12);
            double r=(point-source.Position).Length;
            double expected=source.Drive.At(50-48000*r/343)/r;
            Assert.Equal((float)expected,full.Cloud[x+18*(y+12*z)],5);
        }
    }

    [Fact]
    public void OnlyTheOptionalBankUsesTheLargerLimitAndItIncludesAllCases()
    {
        string plan=Free.Replace("PLANES 8","PLANES 24").Replace("VOLUME 12","VOLUME 36");
        PressureStudy Study(int n)=>PressureStudy.Read(string.Join("\n",Enumerable.Repeat(plan,n)));
        var study=Study(6);
        var grid=study.SelectGrid();
        var dense=study.CreateDenseGrid(grid);
        Assert.Equal((54,36,36),(dense.Nx,dense.Ny,dense.Nz));
        Assert.Equal(69984,dense.Count);
        Assert.Equal(0,dense.Completed);
        Assert.Throws<ArgumentException>(()=>study.CreateDenseGrid(dense));
        study.Index=1;
        Assert.Throws<ArgumentException>(()=>study.CreateDenseGrid(grid));

        // Two additional sets of sections fit the default bank alone.
        var large=Study(8);
        var regular=large.SelectGrid();
        Assert.Contains("512 MiB",Assert.Throws<IOException>(()=>large.CreateDenseGrid(regular)).Message);
        Assert.Same(regular,large.SelectGrid());
        Assert.Contains("192 MiB",Assert.Throws<IOException>(()=>Study(9)).Message);
    }
}
