using System.Numerics;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class PressureGlTests
{
    private static StudioField Cube() => PressureStudy.Read("""
        PLANES 4 Cube
        TONES
        VIEW 480 480 480 3
        MIC 410 240 240 1 0 0 0
        DIFFRACTION 2
        PULSE 70 240 240 0 1 24
        FACE 180 180 180  180 300 180  300 300 180  300 180 180
        FACE 180 180 300  300 180 300  300 300 300  180 300 300
        FACE 180 180 180  300 180 180  300 180 300  180 180 300
        FACE 300 180 180  300 300 180  300 300 300  300 180 300
        FACE 300 300 180  180 300 180  180 300 300  300 300 300
        FACE 180 300 180  180 180 180  180 180 300  180 300 300
        """).Current.Scene.Field;

    [Fact]
    public void CubeSilhouetteMovesContinuouslyAtSubpixelOffsets()
    {
        using var gl=new StudioGl(pressure:true);
        var body=PressureBody.From(Cube());
        var frame=new Size(192,192);
        var camera=new StudioCamera(new(Point.Empty,frame),Rectangle.Empty,new(.48f),0,0,1,1);
        var v=new StudioVolume(0,4,4,4,new float[64],new float[16],1,1);
        var pixels=new byte[frame.Width*frame.Height];
        // Move the projected right edge through one pixel in 1/16-pixel steps.
        float edge=camera.Project(new(.3,.18,.24)).X;
        int x=(int)edge;
        var samples=new List<int>();
        for(int i=-16;i<=16;i++)
        {
            var f=camera with {Offset=new Vector2(x+.5f-edge+i/16f,0)};
            gl.Render(v,f,frame,pixels,body);
            samples.Add(pixels[frame.Width*96+x]);
        }
        Assert.Equal(0,samples[0]);
        Assert.True(samples.Max()>185);
        int jump=samples.Zip(samples.Skip(1),(a,b)=>Math.Abs(a-b)).Max();
        Assert.True(jump<48,$"A 1/16-pixel pan changed a rim pixel by {jump} gray levels");
    }

    [Fact]
    public void FrontFaceOccludesOnlyTheVolumeBehindIt()
    {
        using var gl=new StudioGl(pressure:true);
        var body=PressureBody.From(Cube());
        var frame=new Size(160,160);
        var camera=new StudioCamera(new(Point.Empty,frame),Rectangle.Empty,new(.48f),0,0,1,1);
        var pixels=new byte[160*160];
        var v=new StudioVolume(0,12,12,12,new float[12*12*12],new float[144],1,1);
        int Level(StudioVolume cloud,PressureBody shell)
        {
            gl.Render(cloud,camera,frame,pixels,shell);
            return pixels[80*160+80];
        }
        int face=Level(v,body);
        Assert.InRange(face,25,40);
        StudioVolume Layer(int y)
        {
            var data=new float[12*12*12];
            for(int z=0;z<12;z++)
            for(int x=0;x<12;x++)
                data[x+12*(y+12*z)]=1;
            return v with {Cloud=data};
        }
        var behind=Layer(10);
        Assert.Equal(face,Level(behind,body));
        Assert.True(Level(behind,PressureBody.Empty)>0);
        Assert.True(Level(Layer(1),body)>face);
        Assert.Equal(0,Level(v,PressureBody.Empty));
    }

    [Fact]
    public void IntegratesNarrowBandsBetweenRaySamples()
    {
        // Each interior cell interval sweeps linearly from -1 to 1 or back.
        // The two half-cells at the ends clamp to unit magnitude.
        const int n=16;
        var data=new float[4*n];
        for(int i=0;i<data.Length;i++) data[i]=(i/2%2==0?1:-1);
        var v=new StudioVolume(0,2,n,2,data,new float[2*n],1,1);
        var camera=new StudioCamera(new(0,0,64,64),Rectangle.Empty,new(.12f),0,0,1,1);
        using var gl=new StudioGl(pressure:true);
        var pixels=new byte[64*64];
        gl.Render(v,camera,new(64,64),pixels,PressureBody.Empty);
        static double Density(double p) =>
            .52*p*p+.42/Math.Pow(1+Math.Pow(38*(p-.36),2),2)+1.3/Math.Pow(1+Math.Pow(22*(p-.79),2),2);
        double mean=Enumerable.Range(0,10000).Average(i=>Density((i+.5)/10000));
        double expected=255*(1-Math.Exp(-1.2*((mean*(n-1)+Density(1))/n-Density(0))));
        Assert.InRange((double)pixels[32*64+32],expected-1,expected+1);
    }
}
