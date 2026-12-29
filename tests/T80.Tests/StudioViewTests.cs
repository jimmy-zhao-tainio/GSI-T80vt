using System.Diagnostics;
using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class StudioViewTests
{
    [Fact]
    public async Task FromShellThroughLispAndBack()
    {
        using var packet=new MemoryStream();
        var w=new BinaryWriter(packet);
        w.Write((byte)'M'); w.Write(3);
        foreach (var word in new[]{@"C:\Alice's (IR) #1\A~b.wav","31","2"})
        {
            var bytes=System.Text.Encoding.UTF8.GetBytes(word);
            w.Write(bytes.Length); w.Write(bytes);
        }
        packet.Position=0;
        var request=await ViewPipe.ReadRequest(packet, CancellationToken.None);
        Assert.True(request.Mist);
        var recipe=Assert.IsType<StudioRecipe>(request.Stereo);
        Assert.False(recipe.NeedsLisp);
        Assert.Equal(("""
            VIEW 6000 4400 2600 100
            MIC 3000 2700 1300 1 0 0 180
            POINT 1500 1100 1250 0 2 31 0 1 C:\Alice's (IR) #1\A~b.wav
            POINT 4500 1100 1250 0 -2 31 0 1 C:\Alice's (IR) #1\A~b.wav
            """ + "\n" + MistFixtures.SixFaces).ReplaceLineEndings(),recipe.Initial.ReplaceLineEndings());
        using var image=new LispSession();
        var result=await image.Ask(new("mist",recipe.Lisp)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(result.Error);
        Assert.Equal(recipe.Initial.Replace("\\","/").ReplaceLineEndings(),result.Value.ReplaceLineEndings());
    }

    [Fact]
    public async Task OnlyAnExplicitSceneLoadsAnEditableLispProgram()
    {
        static async Task<ViewRequest> Read(char kind,params string[] items)
        {
            using var packet=new MemoryStream();
            using var writer=new BinaryWriter(packet);
            writer.Write((byte)kind);
            writer.Write(items.Length);
            foreach(var item in items)
            {
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(item);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
            packet.Position=0;
            return await ViewPipe.ReadRequest(packet,default);
        }
        var dir=Directory.CreateTempSubdirectory("mist-scene-");
        try
        {
            var path=Path.Combine(dir.FullName,"Alice's [a] #1.LISP");
            string source="""
                (mist:preview (mist:scene '(2000 2000 2000)
                    (mist:microphone '(1000 1000 1000))
                    (list (mist:source '(500 500 500))) :horizon-ms 5))
                """;
            File.WriteAllText(path,source);
            var plain=await Read((char)0,path);
            Assert.False(plain.Mist);
            Assert.False(plain.RunLisp);
            await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',path));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',"scene","test.lisp"));
            foreach (var unsafeName in new[] { "..", @"..\other", "x/y", "x:y", "-bad", "ab*cd", "x\0y", "x\ny" })
                await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',"scene",unsafeName));
            var future=await Read('M',"scene","My_Study-42");
            Assert.Equal(MistFixtures.FileName("my_study-42"),Assert.Single(future.Paths));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',"unknown",path));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',"scene",path+".wav"));
            await Assert.ThrowsAsync<InvalidDataException>(()=>Read('M',path,"0","1"));

            var request=await Read('M',"scene",path);
            Assert.True(request.Mist);
            Assert.False(request.RunLisp);
            var recipe=StudioRecipe.Script(LispDesk.ReadSource(Assert.Single(request.Paths)));
            Assert.True(recipe.NeedsLisp);
            File.WriteAllText(path,"(error \"not the evaluated snapshot\")");
            using var image=new LispSession();
            var reply=await image.Ask(new("mist",recipe.Lisp)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            using var view=new StudioView(recipe.WithInitial(reply.Value));
            Assert.Equal(source,view.Source);
            WaitForView(view);
            Assert.Equal(1,view.Microphone.Center.X);
            var edit=source.Replace("1000 1000 1000","1300 1000 1000");
            var changed=await image.Ask(new("mist",edit)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(changed.Error);
            view.ApplySource(edit,changed.Value);
            WaitForView(view);
            Assert.Equal(1.3,view.Microphone.Center.X);
            Assert.Equal("(error \"not the evaluated snapshot\")",File.ReadAllText(path));
        }
        finally { dir.Delete(true); }
    }

    private static void WaitForView(StudioView view)
    {
        var timer=Stopwatch.StartNew();
        while (view.Animating && timer.Elapsed.TotalSeconds<60)
        {
            view.Update();
            Thread.Sleep(2);
        }
        Assert.True(view.Status=="",view.Status);
        Assert.NotNull(view.Take);
        Assert.NotNull(view.Cloud);
        Assert.False(view.Animating);
    }

    [Fact]
    public void CameraTransportAndResolutionCannotChangeSampleBytes()
    {
        var temp=Directory.CreateTempSubdirectory("room-capsules-");
        try
        {
            var path=Path.Combine(temp.FullName,"ear 1.wav");
            StudioAudio.Save(path,48000,[1,0,0],[-.5,0,0]);
            var recipe=new StudioRecipe(path,0,1);
            using var view=new StudioView(recipe);
            WaitForView(view);
            var expected=view.Take!;
            string Save()=>Path.Combine(temp.FullName,view.Save(temp.FullName));
            var original=File.ReadAllBytes(Save());
            using var screen=new VgaSurface(new(972,520),1);
            view.Draw(screen,new(0,0,972,520));
            view.Drag(new(370,140),new(60,40),false);
            view.Wheel(new(1,1),2);
            view.Key(Keys.Right);
            view.Key(Keys.OemPeriod);
            view.Key(Keys.OemCloseBrackets);
            view.Key(Keys.D);
            WaitForView(view);
            Assert.Equal(673,view.Cloud!.Frame);
            Assert.Equal(144,view.Cloud.Nx);
            view.Draw(screen,new(2,3,601,460));
            view.Draw(screen,new(0,-27,220,150));
            Assert.Equal(original,File.ReadAllBytes(Save()));
            view.Key(Keys.M);
            WaitForView(view);
            Assert.False(expected.Left.SequenceEqual(view.Take!.Left));
            Assert.Equal(3.05,view.Microphone.Center.X,11);
            view.Key(Keys.M);
            WaitForView(view);
            Assert.Equal(original,File.ReadAllBytes(Save()));
            view.MovePair(2.6,2.7);
            WaitForView(view);
            var west=view.Take!;
            Assert.Equal(2.6,view.Microphone.Center.X,11);
            view.MovePair(3.4,2.7);
            WaitForView(view);
            Assert.Equal(3.4,view.Microphone.Center.X,11);
            for (int i=0;i<west.Left.Length;i++)
                Assert.Equal(-west.Left[i],view.Take!.Right[i],10);
            double normal=view.TraceScale;
            view.MovePair(1.59,1.1);
            WaitForView(view);
            var near=view.TraceScale;
            Assert.True(near>normal);
            view.MovePair(3,2.7);
            WaitForView(view);
            Assert.Equal(near,view.TraceScale);
            Assert.Equal(original,File.ReadAllBytes(Save()));
            view.Key(Keys.F);
            WaitForView(view);
            Assert.Equal(normal,view.TraceScale);
            string mono=recipe.Initial.Replace("0 1 "+path,"1 1,-1 "+path);
            view.ApplySource("two",mono);
            WaitForView(view);
            for (int i=1;i<expected.Left.Length;i++)
                Assert.Equal(-.5*(expected.Left[i]-expected.Left[i-1]),view.Take!.Left[i],10);
            Assert.Throws<IOException>(()=>view.ApplySource("bad",mono.Replace("1,-1","bad")));
            Assert.Equal("two",view.Source);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void DisplaySamplesFollowTheSameFieldAtArbitraryPoints()
    {
        var a=new Radiator(new(1,1,1),.00011,new([.1,.2,-.3]));
        var size=new Metres(3,2,2);
        var field=new StudioField(size,48000,1600,[a],MistFixtures.BoxFaces(size));
        var v=StudioVolume.Sample(field,391,1.05,48);
        int count=0;
        for (int i=0;i<v.Cloud.Length;i+=21)
        {
            var p=new Metres((i%v.Nx+.5)*3/v.Nx,(i/v.Nx%v.Ny+.5)*2/v.Ny,(i/(v.Nx*v.Ny)+.5)*2/v.Nz);
            Assert.Equal(field.At(p,391d/48000).Pressure,v.Cloud[i],6);
            if (v.Cloud[i]!=0) count++;
        }
        Assert.True(count>0);
    }

    [Fact]
    public void PulseStartsAtRestAndRevealsOnlyThePartAlreadyRecorded()
    {
        var scene=StudioScene.Read(MistFixtures.Pulse.Initial);
        Assert.True(scene.Sweep);
        Assert.Equal(3.05,scene.Mic.Center.X,10);
        var source=Assert.Single(scene.Field.Sources);
        Assert.Equal(1,source.Drive.At(42),10);
        Assert.Equal(0,source.Drive.At(125));
        Assert.Equal(0,source.Drive.Integral(125),10);
        using var v=new StudioView(MistFixtures.Pulse);
        v.ApplySource(v.Source,MistFixtures.Pulse.Initial);
        v.Key(Keys.Space);
        WaitForView(v);
        Assert.Equal(0,v.Cloud!.Frame);
        Assert.All(v.Cloud.Cloud,x=>Assert.Equal(0,x));
        var take=v.Take!;
        Assert.Equal(960,take.Left.Length);
        // Geometric delays 6.31658 and 6.68148 ms. The first nonzero
        // drive sample has compact support starting one frame later.
        Assert.Equal(305,Array.FindIndex(take.Left,s=>Math.Abs(s)>1e-10));
        Assert.Equal(322,Array.FindIndex(take.Right,s=>Math.Abs(s)>1e-10));
        Assert.True(take.Left.Zip(take.Right,(l,r)=>Math.Abs(l+r)*.5).Max()>.45);
        using var screen=new VgaSurface(new(1200,624),1);
        using var bitmap=new Bitmap(screen.Size.Width,screen.Size.Height);
        int TracePixels()
        {
            v.Draw(screen,new(Point.Empty,screen.Size));
            using (var g=Graphics.FromImage(bitmap)) screen.Present(g);
            int count=0;
            for (int x=825;x<1180;x++)
                for (int y=330;y<580;y++)
                    if (bitmap.GetPixel(x,y).R>150) count++;
            return count;
        }
        Assert.Equal(0,TracePixels());
        v.Key(Keys.End);
        WaitForView(v);
        Assert.Equal(959,v.Cloud!.Frame);
        Assert.Same(take,v.Take);
        Assert.True(TracePixels()>500);
        Assert.Equal(scene.Mic,v.Microphone);
        v.Key(Keys.L);
        WaitForView(v);
        Assert.Equal(scene.Mic.Center.X+.001,v.Microphone.Center.X,12);
        Assert.Equal(959,v.Cloud!.Frame);
        Assert.Throws<IOException>(()=>StudioScene.Read(MistFixtures.Pulse.Initial.Replace("1 120","1 0")));
    }

    [Fact]
    public void CaptureViews()
    {
        if (Environment.GetEnvironmentVariable("T80_STUDIO_OUT") is not { } dir) return;
        var recipe=new StudioRecipe(Environment.GetEnvironmentVariable("T80_STUDIO_IR")!,12000,1000);
        using var view=new StudioView(recipe);
        using var screen=new VgaSurface(new(1200,624),1);
        void Draw()=>view.Draw(screen,new(Point.Empty,screen.Size));
        void Capture(string name)
        {
            WaitForView(view);
            Draw();
            using var b=new Bitmap(screen.Size.Width,screen.Size.Height);
            using (var g=Graphics.FromImage(b)) screen.Present(g);
            b.Save(Path.Combine(dir,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
        Capture("center");
        var old=view.Cloud!;
        double originalLevel=view.TraceScale;
        view.Key(Keys.M);
        Capture("moved");
        Assert.Same(old,view.Cloud);
        Assert.Equal(originalLevel,view.TraceScale);
        if (File.Exists(Path.Combine(dir,"moved.wav")))
        {
            var tmp=Directory.CreateTempSubdirectory("motion-");
            try
            {
                var current=Path.Combine(tmp.FullName,view.Save(tmp.FullName));
                Assert.Equal(File.ReadAllBytes(Path.Combine(dir,"moved.wav")),File.ReadAllBytes(current));
            }
            finally { tmp.Delete(true); }
        }
        view.Drag(new(0,0),new(84,4),false);
        Capture("orbit");
        var home=view.Microphone;
        view.Press(new(1030,100),false);
        view.Drag(new(1050,126),new(1030,100),true);
        view.Wheel(new(1050,126),2);
        WaitForView(view);
        Assert.NotEqual(home.Center,view.Microphone.Center);
        Assert.NotEqual(home.Axis,view.Microphone.Axis);
        Assert.Equal(.2,view.Microphone.Spacing,10);
        view.Key(Keys.F);
        WaitForView(view);
        Assert.Equal(3,view.Microphone.Center.X);
        Assert.Same(old,view.Cloud);
        var timings=new List<string>{"long_axis,time_ms,points,field_ms,bytes"};
        var field=StudioScene.Read(recipe.Initial).Field;
        foreach (int side in new[]{48,96,144})
            foreach (int ms in new[]{8,14,25,50,99})
            {
                if (side==144 && ms>25 || side==96 && ms>50) continue;
                var clock=Stopwatch.StartNew();
                var v=StudioVolume.Sample(field,ms*48,1.3,side);
                double elapsed=clock.Elapsed.TotalMilliseconds;
                int count=v.Cloud.Length+v.Slice.Length;
                timings.Add(FormattableString.Invariant($"{side},{ms},{count},{elapsed:F4},{4*count}"));
            }
        File.WriteAllLines(Path.Combine(dir,"visual-cost.csv"),timings);
        var clock2=Stopwatch.StartNew();
        for (int i=0;i<30;i++) { view.Drag(new(2,0),new(0,0),false); Draw(); }
        Assert.True(view.GlActive);
        File.WriteAllText(Path.Combine(dir,"camera.txt"),FormattableString.Invariant($"1200x624 GL 30 new angles, mean {clock2.Elapsed.TotalMilliseconds/30:F3} ms incl. overlays"));
    }
}
