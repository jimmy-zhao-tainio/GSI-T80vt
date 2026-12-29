using System.Diagnostics;
using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class MistTests
{
    [Fact]
    public async Task SceneNamesSelectLispFilesAndPulseUsesThePolygonView()
    {
        static Task<ViewRequest> Read(string name)
        {
            var s = new MemoryStream();
            var w = new BinaryWriter(s);
            w.Write((byte)'M'); w.Write(1); w.Write(name.Length); w.Write(name.ToCharArray());
            s.Position = 0;
            return ViewPipe.ReadRequest(s, CancellationToken.None);
        }
        foreach (var legacy in new[] { "cube", "pulse", "geometry", "materials", "vault", "noop" })
            await Assert.ThrowsAsync<InvalidDataException>(() => Read(legacy));

        using var image = new LispSession();
        var script = await MistFixtures.Scene("pulse");
        var pulse = await image.Ask(new("mist", script.Lisp)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(pulse.Error);
        Assert.Equal(MistFixtures.Pulse.Initial.ReplaceLineEndings(), pulse.Value.ReplaceLineEndings());
        using var studio = new StudioView(script.WithInitial(pulse.Value));
        Assert.Equal(script.Lisp, studio.Source);
        Assert.Throws<IOException>(() => studio.ApplySource("bad", "1 6000 3000 0"));
        Assert.Equal(script.Lisp, studio.Source);
    }

    [Fact]
    public async Task CubeIsSixEditablePanelsAndASignedSourceFunction()
    {
        using var image = new LispSession();
        async Task<string> Preview(string program)
        {
            var result=await image.Ask(new("mist",program)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(result.Error);
            return result.Value;
        }

        var recipe=await MistFixtures.Scene("cube");
        string initial=await Preview(recipe.Lisp);
        var scene=StudioScene.Read(initial);
        var source=Assert.Single(scene.Field.Sources);
        Assert.Equal(6,scene.Field.World.Faces.Length);
        Assert.Equal(121,source.Drive.Data.Length);
        for(int i=0;i<=120;i++)
        {
            double window=Math.Sin(Math.PI*i/120);
            Assert.Equal(window*window*Math.Sin(4*Math.PI*i/120),source.Drive.Data[i],12);
        }
        var original=scene.Capture(scene.Mic);
        Assert.True(original.Peak>0);
        string edited=recipe.Lisp.Replace(":faces faces",":faces (rest faces)");
        string revision=await Preview(edited);
        var open=StudioScene.Read(revision);
        Assert.Equal(5,open.Field.World.Faces.Length);
        var take=open.Capture(open.Mic);
        Assert.False(original.Left.SequenceEqual(take.Left));

        using var view=new StudioView(recipe.WithInitial(initial));
        view.ApplySource(edited,revision);
        view.Key(Keys.End);
        var timer=Stopwatch.StartNew();
        while (view.Animating && timer.Elapsed.TotalSeconds<45)
        {
            view.Update();
            await Task.Delay(5);
        }
        Assert.False(view.Animating);
        Assert.Empty(view.Status);
        Assert.Equal(edited,view.Source);
        Assert.Equal(take.Left,view.Take!.Left);
        Assert.Equal(take.Right,view.Take.Right);
        Assert.Contains(view.Cloud!.Cloud,x=>Math.Abs(x)>1e-4);
        using var screen=new VgaSurface(new(1056,576),1);
        view.Draw(screen,new(Point.Empty,screen.Size));
        Assert.Empty(view.Status);
        Assert.True(view.GlActive);
        view.SetFocus(false);
        view.SetFocus(true);
        view.Draw(screen,new(15,9,430,210));
        Assert.True(view.GlActive);
    }

    private const string PanelFree="""
        (mist:scene '(2000 1000 1000)
                    (mist:microphone '(1014.5d0 500 500) :spacing 343)
                    (list (mist:source '(500 500 500) :delay-us 1000))
                    :horizon-ms 5)
        """;

    [Theory]
    [InlineData(48000)]
    [InlineData(32000)]
    public async Task FunctionSamplesUseTheDriveClockAndThePhysicalDelayAtBothCapsules(int rate)
    {
        var dir=Directory.CreateTempSubdirectory("mist-wave-");
        try
        {
            using var image=new LispSession();
            string path=Path.Combine(dir.FullName,"signed.wav");
            const string wave="(lambda (s) (- (* 4000d0 s) 1d0))";
            var program=$$"""
                (mist:record (mist:compile-scene {{PanelFree}} :rate {{rate}})
                             {{wave}} "{{path.Replace('\\','/')}}" :intervals 24)
                """;
            var reply=await image.Ask(new("eval",program)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            var preview=await image.Ask(new("mist",$"(mist:preview {PanelFree} :wave {wave} :intervals 24)"));
            Assert.Null(preview.Error);
            var scene=StudioScene.Read(preview.Value);
            var take=scene.Capture(scene.Mic);
            for (int channel=0;channel<2;channel++)
            {
                var (samples,clock)=StudioAudio.Read(path,channel);
                Assert.Equal(rate,clock);
                Assert.Equal(rate/200+24,samples.Length);
                int start=(2+channel)*rate/1000+2;
                for(int i=0;i<samples.Length;i++)
                {
                    int n=i-start;
                    double wanted=n is >=0 and <=24 ? (4000d*n/rate-1)/(.343*(1+channel)) : 0;
                    // The file contains float32 pressure. Test the exact rounded
                    // value, allowing only roundoff at mathematical zeros.
                    if (wanted==0) Assert.InRange(Math.Abs(samples[i]),0,1e-11);
                    else Assert.Equal((double)(float)wanted,samples[i]);
                    if (rate==48000 && i<take.Left.Length)
                        Assert.Equal(wanted,channel==0?take.Left[i]:take.Right[i],10);
                }
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task InvalidWaveformsAreRejectedBeforeOpeningTheView()
    {
        using var image=new LispSession();
        foreach (string value in new[]{":wave (lambda (s) 'bad)",":wave #'sin :intervals 0",
                                      ":wave #'sin :intervals 24001",":wave 1"})
            Assert.NotNull((await image.Ask(new("mist",$"(mist:preview {PanelFree} {value})"))).Error);
        const string prefix="VIEW 2000 1000 1000 5\nMIC 1014.5 500 500 1 0 0 343\nWAVE 500 500 500 0 ";
        Assert.Throws<IOException>(()=>StudioScene.Read(prefix+"1"));
        Assert.Throws<IOException>(()=>StudioScene.Read(prefix+"NaN 1"));
    }
}
