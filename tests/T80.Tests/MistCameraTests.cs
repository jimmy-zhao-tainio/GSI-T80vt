using System.Diagnostics;
using System.Numerics;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class MistCameraTests
{
    [Fact]
    public void OrbitPreservesTheScaleOfAVerticalRulerAtEveryAzimuth()
    {
        var port=new Rectangle(0,0,780,608);
        var camera=new StudioCamera(port,Rectangle.Empty,new(6,4.8f,3.5f),-.48f,.48f,1,1);
        var cube=new ViewFrame(port,Rectangle.Empty,-MathF.PI/4,-MathF.Asin(1/MathF.Sqrt(3)),
            1,new(.5f),Quantity.Pressure,new(1,6000,3000,0),0,1);
        static float Ruler(StudioCamera c) => c.Project(new(3,2,1)).Y-c.Project(new(3,2,2)).Y;
        static float Edge(ViewFrame c) => c.Project(Vector3.Zero).Y-c.Project(Vector3.UnitZ).Y;
        for(int i=0;i<32;i++)
        {
            float angle=MathF.Tau*i/32;
            Assert.Equal(Ruler(camera),Ruler(camera with {Yaw=angle}),3);
            Assert.Equal(Edge(cube),Edge(cube with {Yaw=angle}),3);
            Assert.Equal(camera.Scale,(camera with {Pitch=angle}).Scale);
            Assert.Equal(cube.Scale,(cube with {Pitch=angle}).Scale);
        }
        Assert.Equal(2*camera.Scale,(camera with {Zoom=2}).Scale);
        Assert.Equal(2*cube.Scale,(cube with {Zoom=2}).Scale);
    }

    [Fact]
    public void CubeRaysTranslateByTheSamePixelsAsTheOverlayAndLeaveTheSectionFixed()
    {
        var frame = new ViewFrame(new(0, 0, 180, 180), new(180, 0, 180, 180), .6f, .37f,
            1, new(.5f), Quantity.Pressure, new(1, 6000, 3000, 0), 0, 1);
        var moved = frame with { Offset = new(13, -7) };
        Assert.Equal(new PointF(103, 83), moved.Project(new(.5f)));
        var a = new byte[360 * 180];
        var b = new byte[a.Length];
        MistSoftware.Render(frame, new(360, 180), a);
        MistSoftware.Render(moved, new(360, 180), b);
        Assert.NotEqual(a, b);
        for (int y = 0; y < 180; y++)
        {
            if (y >= 7)
                Assert.True(a.AsSpan(y * 360, 167).SequenceEqual(b.AsSpan((y - 7) * 360 + 13, 167)));
            Assert.True(a.AsSpan(y * 360 + 180, 180).SequenceEqual(b.AsSpan(y * 360 + 180, 180)));
        }
    }

    [Fact]
    public void CubeRightDragOverVolumeKeepsProbeFixedAndSectionDragStillSetsHeight()
    {
        using var v = new MistView();
        using var screen = new VgaSurface(new(1056, 576), 1);
        v.Key(Keys.Space);
        v.Draw(screen, new(Point.Empty, screen.Size));
        v.Press(new(880, 150), false);
        var probe = v.Probe;
        v.Press(new(300, 180), false, true);
        v.Drag(new(340, 200), new(300, 180), true);
        v.Wheel(new(340, 200), 2);
        Assert.Equal(probe, v.Probe);
        v.Press(new(340, 200), true);
        Assert.Equal(probe, v.Probe);
        v.Press(new(920, 180), false, true);
        v.Drag(new(920, 210), new(920, 180), true);
        Assert.Equal(probe.X, v.Probe.X);
        Assert.Equal(probe.Y, v.Probe.Y);
        Assert.True(v.Probe.Z < probe.Z);
    }

    [Fact]
    public void StudioPanMovesTheRenderedVolumeWithoutRecomputingTheTakeOrTheField()
    {
        using var v = new StudioView(StudioRecipe.Pulse);
        v.ApplySource(v.Source, StudioRecipe.Pulse.Initial);
        v.Key(Keys.End);
        var timer = Stopwatch.StartNew();
        while (v.Animating && timer.Elapsed.TotalSeconds < 45)
        {
            v.Update();
            Thread.Sleep(2);
        }
        Assert.False(v.Animating);
        Assert.NotNull(v.Take);
        Assert.NotNull(v.Cloud);
        var take = v.Take;
        var cloud = v.Cloud;
        var mic = v.Microphone;
        using var screen = new VgaSurface(new(700, 384), 1);
        using var bitmap = new Bitmap(700, 384);
        byte[] Sample(int dx, int dy)
        {
            v.Draw(screen, new(Point.Empty, screen.Size));
            using (var g = Graphics.FromImage(bitmap)) screen.Present(g);
            var result = new List<byte>();
            for (int y = 20; y < 340; y += 4)
                for (int x = 20; x < 420; x += 4)
                    result.Add(bitmap.GetPixel(x + dx, y + dy).R);
            return result.ToArray();
        }
        var original = Sample(0, 0);
        v.Press(new(200, 200), false, true);
        v.Drag(new(216, 208), new(200, 200), true);
        var translated = Sample(16, 8);
        Assert.NotEqual(original, Sample(0, 0));
        Assert.True(original.Zip(translated, (a, b) => Math.Abs(a - b)).Average() < .5);
        v.Wheel(new(290, 240), 2.5);
        Assert.NotEqual(original, Sample(16, 8));
        v.Key(Keys.D0);
        Assert.Equal(original, Sample(0, 0));
        Assert.Equal(mic, v.Microphone);
        Assert.Same(take, v.Take);
        Assert.Same(cloud, v.Cloud);
        v.Press(new(610, 90), false, true);
        Assert.Equal(mic.Center, v.Microphone.Center);
        Assert.NotEqual(mic.Axis, v.Microphone.Axis);
    }
}
