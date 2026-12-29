using System.Diagnostics;
using System.Numerics;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class MistCameraTests
{
    [Fact]
    public void VolumeDragFollowsThePointerInScreenSpaceAfterTilting()
    {
        var recipe=MistFixtures.Pulse;
        using var view=new StudioView(recipe);
        view.ApplySource(view.Source,recipe.Initial);
        var field=StudioScene.Read(recipe.Initial).Field;
        var port=new Rectangle(0,0,640,480);
        MistProjection Lens()=>view.Camera(field,port,Rectangle.Empty).Lens;
        var start=new Point(300,200);
        void Drag(int x,int y)
        {
            view.Press(start,false);
            view.Drag(new(start.X+x,start.Y+y),start,false);
        }

        // A feature on the near side moves with the mouse. The opposite
        // feature must move against it, not translate along with it.
        void CheckHorizontal(int dx)
        {
            var before=Lens();
            var near=before.Eye*(.2f*before.Distance);
            Drag(dx,0);
            var after=Lens();
            var front=after.Project(near)-before.Center;
            var back=after.Project(-near)-before.Center;
            Assert.True(dx*front.X>0 && dx*back.X<0);
            Assert.InRange(Math.Abs(front.Y),0,.001f);
            float a=dx*.008f;
            float expected=before.Scale*near.Length()*MathF.Sin(a)/(1-.2f*MathF.Cos(a));
            Assert.InRange(Math.Abs(front.X-expected),0,.001f);
        }

        var opening=Lens();
        CheckHorizontal(45);
        var tilted=Lens();
        Drag(0,125);
        Assert.True(Lens().Project(tilted.Eye*.2f).Y>tilted.Center.Y);
        CheckHorizontal(-52);
        Drag(0,126);
        CheckHorizontal(20);
        view.Key(Keys.D0);
        Assert.Equal(opening,Lens());
    }

    [Fact]
    public void PerspectiveHasOneEyeAndAFixedFocalLengthDuringOrbit()
    {
        var port=new Rectangle(0,0,780,608);
        var camera=new StudioCamera(port,Rectangle.Empty,new(6,4.8f,3.5f),-.48f,.48f,1,1);
        for(int i=0;i<32;i++)
        {
            float angle=MathF.Tau*i/32;
            var a=camera with {Yaw=angle,Pitch=.75f*MathF.Sin(angle)};
            Assert.Equal(camera.Scale,a.Scale);
            float Ruler(float depth)
            {
                var p=a.Box*.5f+Vector3.Cross(a.Right,a.Up)*depth;
                var q=p+a.Up;
                return a.Project(new(p.X,p.Y,p.Z)).Y-a.Project(new(q.X,q.Y,q.Z)).Y;
            }
            // Equal rulers on the centre plane have equal image size.
            // Front and rear must follow the pinhole law at every yaw.
            Assert.InRange(Math.Abs(a.Scale-Ruler(0)),0,.0005f);
            Assert.True(Ruler(.6f)>Ruler(-.6f));
            Assert.InRange(Math.Abs((a.Distance+.6f)/(a.Distance-.6f)-Ruler(.6f)/Ruler(-.6f)),0,.00005f);
        }
        Assert.Equal(2*camera.Scale,(camera with {Zoom=2}).Scale);
    }

    [Fact]
    public void OpeningProjectionFitsTheWindowAndNearAndFarEdgesConverge()
    {
        var camera=new StudioCamera(new(0,0,756,608),Rectangle.Empty,new(.48f,.32f,.32f),
            StudioCamera.InitialYaw,StudioCamera.InitialPitch,1,1);
        for(int i=0;i<8;i++)
        {
            var p=camera.Project(new(.48*(i&1),.32*((i>>1)&1),.32*((i>>2)&1)));
            Assert.InRange(p.X,0,camera.Port.Width);
            Assert.InRange(p.Y,0,camera.Port.Height);
        }
        var front=camera with {Yaw=0,Pitch=0};
        Assert.True(front.Project(new(.48,0,.16)).X>front.Project(new(.48,.32,.16)).X);
        Assert.True(front.Project(new(0,0,.16)).X<front.Project(new(0,.32,.16)).X);
    }

    private const string ExternalSolid="""
        DIFFRACTION 2
        FACE 240 -1000 160  260 -960 140  220 -960 140
        FACE 240 -1000 160  240 -960 180  260 -960 140
        FACE 240 -1000 160  220 -960 140  240 -960 180
        FACE 220 -960 140   260 -960 140  240 -960 180
        """;

    [Theory]
    [InlineData(ExternalSolid)]
    [InlineData("CAP 240 160 160 0 -1 0 0 0 1 1160 10")]
    [InlineData("VAULT 240 160 160 0 -1 0 0 0 1 1160 10 60")]
    public void ExternalSurfacesStayInFrontOfTheEyeWhileTheWindowKeepsItsFrame(string geometry)
    {
        const string scene="""
            VIEW 480 320 320 3
            MIC 410 160 160 1 0 0 0
            PULSE 70 160 160 0 1 24
            """;
        var field=StudioScene.Read(scene+"\n"+geometry,planes:true).Field;
        var camera=StudioCamera.ForField(new(0,0,756,608),Rectangle.Empty,field,0,0,1,1);
        // All three surfaces reach y = -1 m, 1.16 m towards the eye.
        // VIEW alone places the eye between this point and the box.
        Assert.True(camera.Distance>1.16f);
        float ruler=camera.Project(new(.25,-1,.16)).X-camera.Center.X;
        float expected=.01f*camera.Scale*camera.Distance/(camera.Distance-1.16f);
        Assert.InRange(Math.Abs(ruler-expected),0,.001f);
        var opening=camera with {Yaw=StudioCamera.InitialYaw,Pitch=StudioCamera.InitialPitch};
        float extent=0;
        for(int i=0;i<8;i++)
        {
            var p=opening.Project(new(.48*(i&1),.32*((i>>1)&1),.32*((i>>2)&1)));
            extent=Math.Max(extent,Math.Max(Math.Abs(p.X/opening.Center.X-1),Math.Abs(p.Y/opening.Center.Y-1)));
        }
        Assert.InRange(extent,.94999f,.95001f);
    }

    [Fact]
    public void StudioPanMovesTheRenderedVolumeWithoutRecomputingTheTakeOrTheField()
    {
        using var v = new StudioView(MistFixtures.Pulse);
        v.ApplySource(v.Source, MistFixtures.Pulse.Initial);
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
        var originalPixels = screen.Pixels.ToArray();
        void CheckSection()
        {
            // The right-hand section stays fixed as the volume moves.
            for (int y = 8; y < 185; y++)
            {
                int start = y * screen.Size.Width + 459;
                Assert.True(originalPixels.AsSpan(start, 241).SequenceEqual(screen.Pixels.Slice(start, 241)));
            }
        }
        v.Press(new(200, 200), false, true);
        v.Drag(new(216, 208), new(200, 200), true);
        var translated = Sample(16, 8);
        CheckSection();
        Assert.NotEqual(original, Sample(0, 0));
        Assert.True(original.Zip(translated, (a, b) => Math.Abs(a - b)).Average() < .5);
        v.Wheel(new(290, 240), 2.5);
        Assert.NotEqual(original, Sample(16, 8));
        CheckSection();
        v.Press(new(290, 240), true);
        Assert.Equal(original, Sample(0, 0));
        Assert.Equal(mic, v.Microphone);
        Assert.Same(take, v.Take);
        Assert.Same(cloud, v.Cloud);
        v.Press(new(610, 90), false, true);
        Assert.Equal(mic.Center, v.Microphone.Center);
        Assert.NotEqual(mic.Axis, v.Microphone.Axis);
        var axis = v.Microphone.Axis;
        v.Drag(new(610, 120), new(610, 90), true);
        Assert.Equal(mic.Center, v.Microphone.Center);
        Assert.NotEqual(axis, v.Microphone.Axis);
    }
}
