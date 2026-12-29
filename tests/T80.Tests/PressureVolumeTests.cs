using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PressureVolumeTests
{
    private const string Free="""
        PLANES 24 Reference
        TONES 2000 5300
        VOLUME 36
        VIEW 480 320 320 3
        MIC 410 160 160 1 0 0 0
        DIFFRACTION 2
        PULSE 70 160 160 0 1 24
        """;

    [Fact]
    public void VolumeContainsIndependentOffSectionObservationsAndReusesEveryPreviewSample()
    {
        var study=PressureStudy.Read(Free);
        var c=study.Current;
        var grid=study.SelectGrid();
        var section=c.Planes[2];
        var preview=new ParallelOptions();
        grid.Compile(preview,true);
        Assert.True(grid.Preview);
        Assert.False(grid.Complete);
        var small=grid.Snapshot(50,0,section);
        Assert.Equal((12,8,8),(small.Nx,small.Ny,small.Nz));
        Assert.All(small.Slice,p=>Assert.True(float.IsNaN(p)));
        c.Excite(2);
        Assert.False(grid.Available); // 40 mm pitch undersamples this wavelength.
        Assert.All(grid.Snapshot(50,0,section).Cloud,p=>Assert.True(float.IsNaN(p)));
        c.Excite(0);
        study.Compile([section],default,grid);
        Assert.True(grid.Complete);
        Assert.Equal(grid.Count,grid.Completed);
        var full=grid.Snapshot(50,0,section);
        Assert.Equal((36,24,24),(full.Nx,full.Ny,full.Nz));
        for(int z=0;z<8;z++)
        for(int y=0;y<8;y++)
        for(int x=0;x<12;x++)
            Assert.Equal(small.Cloud[x+12*(y+8*z)],full.Cloud[(3*x+1)+36*((3*y+1)+24*(3*z+1))]);
        Assert.Contains(full.Cloud,p=>p>1);
        Assert.Contains(full.Cloud,p=>p< -1);
        // Probe far from all three section centres. Compare to the
        // continuously evaluated free-field drive, independently of IRs.
        int index=21+36*(4+24*3);
        var source=c.Scene.Field.Sources.Single();
        var point=new Metres(.48*21.5/36,.32*4.5/24,.32*3.5/24);
        double r=(point-source.Position).Length;
        double expected=source.Drive.At(50-48000*r/343)/r;
        Assert.True(Math.Abs(expected)>.1);
        Assert.Equal(expected,full.Cloud[index],5);
        Assert.Same(full,grid.Snapshot(50,0,section));
        c.Move(2,.12);
        var moved=grid.Snapshot(50,0,c.Planes[2]);
        Assert.Equal(full.Cloud,moved.Cloud);
        Assert.All(moved.Slice,p=>Assert.True(float.IsNaN(p)));
        Assert.Same(grid,study.SelectGrid());
        Assert.All(grid.Snapshot(50,2,c.Planes[2]).Cloud,p=>Assert.Equal(0,p));
    }

    [Fact]
    public void VolumeRejectsInvalidOrUnboundedRequests()
    {
        foreach(int n in new[]{3,97})
            Assert.Throws<IOException>(()=>PressureStudy.Read(Free.Replace("VOLUME 36",$"VOLUME {n}")));
        Assert.Throws<IOException>(()=>PressureStudy.Read(Free.Replace("VOLUME 36","VOLUME 96")));
    }

    [Fact]
    public void RayIntegrationShowsOffCentrePressureAndSuppressesMaskedSamples()
    {
        var camera=new StudioCamera(new(0,0,160,160),Rectangle.Empty,new(.48f),0,0,1,1);
        var data=new float[12*12*12];
        var v=new StudioVolume(0,12,12,12,data,[],1);
        var pixels=new byte[160*160];
        using var gl=new StudioGl(pressure:true);
        void Draw()=>gl.Render(v with {Cloud=(float[])data.Clone()},camera,new(160,160),pixels,PressureBody.Empty);
        Draw();
        Assert.All(pixels,x=>Assert.Equal(0,x));
        // With yaw and pitch zero the eye points down -Y.
        for(int z=1;z<4;z++)
        for(int y=8;y<11;y++)
        for(int x=8;x<11;x++) data[x+12*(y+12*z)]=1;
        Draw();
        Assert.Contains(pixels,x=>x>0);
        Array.Fill(data,float.NaN);
        Draw();
        Assert.All(pixels,x=>Assert.Equal(0,x));
    }
}
