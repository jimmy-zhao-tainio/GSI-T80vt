using System.Diagnostics;
using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class VaultWorkflowTests
{
    [Fact]
    public async Task EditVaultIntoCapAndMoveCameraWithoutResampling()
    {
        using var packet=new MemoryStream();
        using var writer=new BinaryWriter(packet);
        writer.Write((byte)'M');
        writer.Write(1);
        writer.Write(5);
        writer.Write("vault"u8);
        packet.Position=0;
        var request=await ViewPipe.ReadRequest(packet,default);
        var recipe=Assert.IsType<StudioRecipe>(request.Stereo);
        using var image=new LispSession();
        async Task<string> Plan(string code)
        {
            var result=await image.Ask(new("mist",code)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(result.Error);
            return result.Value;
        }

        string first=await Plan(recipe.Lisp);
        Assert.Contains("VAULT ",first);
        string edited=recipe.Lisp.Replace("(dome nil)","(dome t)");
        string cap=await Plan(edited);
        string galleryCode=recipe.Lisp.Replace("(gallery nil)","(gallery t)");
        string gallery=await Plan(galleryCode);
        CheckGallery(StudioScene.Read(gallery));
        using var view=new StudioView(recipe.WithInitial(first));
        using var screen=new VgaSurface(new(1200,624),1);
        void Draw(string name)
        {
            var watch=Stopwatch.StartNew();
            while(view.Animating && watch.Elapsed.TotalSeconds<90)
            {
                view.Update();
                Thread.Sleep(2);
            }
            Assert.Empty(view.Status);
            Assert.False(view.Animating);
            Assert.NotNull(view.Take);
            Assert.Contains(view.Cloud!.Cloud,p=>Math.Abs(p)>.01);
            view.Draw(screen,new(Point.Empty,screen.Size));
            if (Environment.GetEnvironmentVariable("T80_VAULT_OUT") is not { } dir) return;
            using var bitmap=new Bitmap(screen.Size.Width,screen.Size.Height);
            using (var g=Graphics.FromImage(bitmap)) screen.Present(g);
            bitmap.Save(Path.Combine(dir,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            File.AppendAllText(Path.Combine(dir,"times.txt"),$"{name} {watch.Elapsed.TotalSeconds:F3} s\n");
        }
        Draw("vault");
        var take=view.Take!;
        var cloud=view.Cloud!;
        view.Wheel(new(250,220),3);
        view.Drag(new(309,214),new(250,220),true);
        Draw("zoom");
        Assert.Same(take,view.Take);
        Assert.Same(cloud,view.Cloud);
        view.Key(Keys.D0);
        if (Environment.GetEnvironmentVariable("T80_VAULT_OUT") is { } dir)
        {
            var scene=StudioScene.Read(first);
            var sw=Stopwatch.StartNew();
            var buffered=StudioVolume.Sample(scene.Field,cloud.Frame,scene.Mic.Center.Z,32,buffer:true);
            File.AppendAllText(Path.Combine(dir,"times.txt"),$"prepare {sw.Elapsed.TotalSeconds:F3} s\n");
            Assert.InRange(cloud.Cloud.Zip(buffered.Cloud,(a,b)=>Math.Abs(a-b)).Max(),0,1e-5);
            Assert.InRange(cloud.Slice.Zip(buffered.Slice,(a,b)=>Math.Abs(a-b)).Max(),0,1e-5);
            sw.Restart();
            for(int i=1;i<scene.Field.Length;i+=12)
                StudioVolume.Sample(scene.Field,i,scene.Mic.Center.Z,32,buffer:true);
            File.AppendAllText(Path.Combine(dir,"times.txt"),$"104 frames {sw.Elapsed.TotalSeconds:F3} s\n");
        }
        Assert.Contains("CAP ",cap);
        view.ApplySource(edited,cap);
        Draw("cap");
        Assert.NotEqual(take.Left,view.Take!.Left);
        if (Environment.GetEnvironmentVariable("T80_VAULT_OUT")!=null)
        {
            view.ApplySource(galleryCode,gallery);
            Draw("gallery");
        }
    }

    private static void CheckGallery(StudioScene scene)
    {
        var field=scene.Field;
        Assert.Equal(3,field.World!.Faces.Length);
        // Same emitter and receivers, removing only the three flat panels.
        var open=new StudioField(field.Box,field.Rate,field.Length,field.Sources,[],
            field.Curves!.Surfaces,field.Curves.Pitch);
        var drive=Assert.Single(field.Sources).Drive;
        foreach(var p in new[]{scene.Mic.Left,scene.Mic.Right})
        {
            // Unfold the rigid floor and both walls. At these times the only
            // planar paths are the three singles and two floor/wall pairs.
            foreach(double t in new[]{.009,.01075,.01545,.0166,.0172})
            {
                double Echo(double y,double z)
                {
                    double distance=(p-new Metres(1.5,y,z)).Length;
                    return drive.At((t-distance/343)*48000)/distance;
                }
                double expected=Echo(2.4,-.85)+Echo(-1.8,.85)+Echo(6.6,.85)
                    +Echo(-1.8,-.85)+Echo(6.6,-.85);
                double extra=field.PressureAt(p,t)-open.PressureAt(p,t);
                Assert.InRange(Math.Abs(extra-expected),0,1e-8);
            }
        }
    }

    [Fact]
    public void BufferedPulseAgreesWithContinuousPressureOnBothGrids()
    {
        var scene=StudioScene.Read("""
            VIEW 2100 2100 1800 11
            MIC 1250 1200 860 1 0 0 180
            PULSE 950 1100 650 0 1 120
            VAULT 1050 1050 600 0 0 1 0 1 0 880 67 960
            REFLECT 1 -0.5 0.1
            """);
        foreach(int i in new[]{190,301,408})
        {
            var independent=StudioVolume.Sample(scene.Field,i,.86,8);
            var stored=StudioVolume.Sample(scene.Field,i,.86,8,buffer:true);
            Assert.InRange(independent.Cloud.Zip(stored.Cloud,(a,b)=>Math.Abs(a-b)).Max(),0,1e-5);
            Assert.InRange(independent.Slice.Zip(stored.Slice,(a,b)=>Math.Abs(a-b)).Max(),0,1e-5);
            // Change the cut so the next independent reading cannot use the movie.
            StudioVolume.Sample(scene.Field,i,.81,8);
        }
    }

    [Fact]
    public void CurvatureAndNumericsArePartOfTheCachedRecording()
    {
        const string scene="""
            VIEW 4600 4000 3000 16
            MIC 1700 1600 1500 1 0 0 180
            SOURCE 2100 1800 1200 0
            PITCH 21
            VAULT 2000 2000 1200 0 0 1 0 1 0 1000 65 2100
            """;
        StudioRecording Compile(string code) => new(StudioScene.Read(code,48000),null);
        var original=Compile(scene);
        Assert.NotEqual(original.Key,Compile(scene.Replace("1000 65","1100 65")).Key);
        Assert.NotEqual(original.Key,Compile(scene.Replace("PITCH 21","PITCH 18")).Key);
        Assert.NotEqual(original.Key,Compile(scene+"\nREFLECT 1 -0.5").Key);
        Assert.Throws<IOException>(()=>Compile(scene+"\nDIFFRACTION 1"));
        Assert.Throws<IOException>(()=>Compile(scene.Replace("65 2100","95 2100")));
    }
}
