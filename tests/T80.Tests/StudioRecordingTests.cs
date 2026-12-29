using T80.Acoustics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class StudioRecordingTests
{
    // One wall per direction, deliberately unordered. Different signs, taps
    // and angle laws distinguish the two ends of each axis.
    private const string Room="""
        VIEW 3100 3400 2500 26
        MIC 1945 2121 1556 0.96 -0.28 0 180
        SOURCE 644 934 1751 9
        FACE 0 0 0 3100 0 0 3100 3400 0 0 3400 0
        REFLECT 1 0.4 -0.2
        FACE 3100 0 0 3100 3400 0 3100 3400 2500 3100 0 2500
        REFLECT 1 -0.7
        FACE 0 3400 0 0 3400 2500 3100 3400 2500 3100 3400 0
        REFLECT 1 0 0.8
        FACE 0 0 0 0 0 2500 0 3400 2500 0 3400 0
        REFLECT 0 0.1 0.4
        REFLECT 1 0.85
        FACE 0 0 0 3100 0 0 3100 0 2500 0 0 2500
        REFLECT 1 -0.5 0.1
        FACE 0 0 2500 3100 0 2500 3100 3400 2500 0 3400 2500
        REFLECT 0 0.5 0.1
        REFLECT 1 0.1 0.25
        """;

    private static StudioTake CheckAxialRecording(StudioScene scene)
    {
        Assert.NotNull(AxialPaths.Create(scene.Field));
        Assert.Equal("axial",StudioEstimate.Run(scene,null,5000,default).Engine);
        var actual=Assert.Single(new StudioRecording(scene,null).Impulses);
        // Independently fold the full forward beam tree at each receiver.
        var reference=Assert.Single(scene.Field.CompileForward(scene.Mic).Kernels);
        Assert.Equal(reference.Left,actual.Left);
        Assert.Equal(reference.Right,actual.Right);
        return actual;
    }

    [Fact]
    public void CompleteWallsAndDisconnectedPanelsUseTheSamePolygonSearch()
    {
        var complete=CheckAxialRecording(StudioScene.Read(Room,48000));
        Assert.True(complete.Left.Count(x=>Math.Abs(x)>1e-6)>100);
        Assert.True(complete.Right.Count(x=>Math.Abs(x)>1e-6)>100);

        // A missing strip between coplanar panels removes the first floor
        // reflection at both capsules. Both panels retain the original law.
        const string floor="FACE 0 0 0 3100 0 0 3100 3400 0 0 3400 0";
        var split=Room.Replace(floor,"""
            FACE 0 0 0 800 0 0 800 3400 0 0 3400 0
            REFLECT 1 0.4 -0.2
            FACE 1800 0 0 3100 0 0 3100 3400 0 1800 3400 0
            """);
        var open=CheckAxialRecording(StudioScene.Read(split,48000));
        Assert.False(complete.Left.SequenceEqual(open.Left));
        Assert.False(complete.Right.SequenceEqual(open.Right));

        var bevel=Room.Replace(floor,"FACE 1 0 0 3100 0 0 3100 3400 0 0 3400 0");
        CheckAxialRecording(StudioScene.Read(bevel,48000));
    }

    [Fact]
    public void ViewExtentsDoNotCreateOrSelectReflectors()
    {
        var rigid=string.Join("\n",Room.Split('\n').Where(line=>!line.StartsWith("REFLECT ",StringComparison.Ordinal)));
        var exact=CheckAxialRecording(StudioScene.Read(rigid,48000));
        var larger=CheckAxialRecording(StudioScene.Read(rigid.Replace("VIEW 3100 3400 2500","VIEW 9700 8800 4100"),48000));
        Assert.Equal(exact.Left,larger.Left);
        Assert.Equal(exact.Right,larger.Right);
        Assert.Throws<IOException>(()=>StudioScene.Read(Room.Replace("VIEW","BOX"),48000));
    }

    [Theory]
    [InlineData(0.0, 3)]
    [InlineData(0.375, 12)]
    [InlineData(0.625, 27)]
    [InlineData(1.0, 32)]
    [InlineData(0.7, 37)]
    public void RepeatedAngleProductsAgreeWithSuccessiveSignedFilters(double cosine,int order)
    {
        StudioMaterial[] law=[new([new(0,[.1,-.8]),new(.5,[.3,.25,.25,-.2]),new(1,[.95])])];
        var hits=Enumerable.Repeat(new SurfaceHit(0,cosine),order).ToArray();
        var reference=StudioMaterial.Cascade(law,hits,512);
        var fast=StudioMaterial.Cascade(law,hits,512,new StudioMaterial.Powers());
        for(int i=0;i<Math.Max(reference.Length,fast.Length);i++)
            Assert.InRange(Math.Abs(reference.ElementAtOrDefault(i)-fast.ElementAtOrDefault(i)),0,1e-14);
    }

    [Fact]
    public void CacheTracksPhysicsAndClockNotSourceSamples()
    {
        string Key(string input,int rate=48000)=>new StudioRecording(StudioScene.Read(input,rate),null).Key;
        string original=Key(Room);
        Assert.Equal(original,Key(Room.Replace(" 0.85"," 0.8500")));
        Assert.NotEqual(original,Key(Room.Replace("0.85","0.81")));
        Assert.NotEqual(original,Key(Room.Replace("1945","1946")));
        Assert.NotEqual(original,Key(Room.Replace("644","645")));
        Assert.NotEqual(original,Key(Room.Replace("1751 9","1751 10")));
        Assert.NotEqual(original,Key(Room.Replace("2500 26","2500 27")));
        Assert.NotEqual(original,Key(Room+"\nT60 1.2"));
        Assert.NotEqual(original,Key(Room,44100));
        Assert.Throws<IOException>(()=>StudioScene.Read(Room+"\nDIFFRACTION 1",48000));
        Assert.Throws<IOException>(()=>StudioScene.Read(Room.Replace("0.4 -0.2","0.6 -0.5"),48000));
        Assert.Throws<IOException>(()=>StudioScene.Read(Room.Replace("REFLECT 0 ","REFLECT 0.3 "),48000));
    }

    [Fact]
    public void TwoDrivesKeepLastEchoAndSignedGainWithNoRescaling()
    {
        var dir=Directory.CreateTempSubdirectory("mist-record-");
        try
        {
            string input=Path.Combine(dir.FullName,"drive.wav"), output=Path.Combine(dir.FullName,"stereo.wav");
            var scene=StudioScene.Read("""
                VIEW 6000 3000 2000 20
                MIC 3000 1500 1000 1 0 0 180
                SOURCE 1000 1500 1000 0
                SOURCE 5000 1500 1000 0
                """,48000);
            var bank=new StudioRecording(scene,dir.FullName);
            var signal=new double[480001];
            signal[^1]=1;
            StudioAudio.Save(input,48000,new double[signal.Length],signal);
            var drives=new StudioRecording.Drive[]{new(input,1,3),new(input,1,-3)};
            var result=bank.Record(drives,output);
            Assert.Equal(signal.Length+959,result.Left.Length);
            Assert.True(result.Peak>1);
            for(int i=0;i<960;i++)
            {
                double expected=3*(bank.Impulses[0].Left[i]-bank.Impulses[1].Left[i]);
                Assert.Equal(expected,result.Left[480000+i],10);
                Assert.Equal(-expected,result.Right[480000+i],10);
            }
            Assert.Equal(result.Left.Select(x=>(double)(float)x),StudioAudio.Read(output).Samples);
            Assert.Equal(result.Right.Select(x=>(double)(float)x),StudioAudio.Read(output,1).Samples);
            Assert.Throws<IOException>(()=>bank.Record(drives,output));
            Assert.True(new StudioRecording(scene,dir.FullName).Reused);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(10)]
    public async Task OfflineSweepPreservesTwoSourcesAndTheFilteredImageAtBothCapsules(int startHz)
    {
        var dir=Directory.CreateTempSubdirectory("mist-sweep-");
        try
        {
            string path=Path.Combine(dir.FullName,"Virtual stereo.wav");
            using var image=new LispSession();
            string program=$$"""
                (let* ((scene (mist:scene '(3000 2000 2000)
                                (mist:microphone '(1372 1000 1000) :spacing 686)
                                (list (mist:source '(343 1000 1000))
                                      (mist:source '(2401 1000 1000) :delay-us 1000))
                                :faces (list (mist:face :end '((0 0 0) (0 2000 0)
                                               (0 2000 2000) (0 0 2000)) '(0.5 -0.125)))
                                :horizon-ms 15))
                       (take (mist:sweep (mist:compile-scene scene :rate 48000)
                                         "{{path.Replace('\\','/')}}" {{(startHz==10?":start-hz 10":"")}})))
                  (list (getf take :rate) (getf take :frames) (getf take :lead-frames)))
                """;
            var report=await image.Ask(new("eval",program)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(report.Error);
            Assert.Equal("(48000 370319 28800)",report.Value.Trim());
            Assert.Equal(startHz,StudioAudio.ReadSweep(path).StartHz);
            var sweep=new Audio.ListenSweep(48000,startHz:startHz);
            Assert.InRange(sweep.Signal.Max(Math.Abs),.01584,.01586);
            for(int channel=0;channel<2;channel++)
            {
                var (y,rate)=StudioAudio.Read(path,channel);
                Assert.Equal(48000,rate);
                Assert.Equal(370319,y.Length);
                // Each 343 mm of propagation takes one millisecond. Include
                // the two-sample interpolation latency on every path.
                double Sample(int i)=>(uint)i<sweep.Signal.Length ? sweep.Signal[i] : 0;
                double maxError=0;
                for(int i=0;i<y.Length;i++)
                {
                    double PathAt(int ms,int delay,bool reflected)
                    {
                        int n=i-28800-2-48*(ms+delay);
                        return (reflected?.5*Sample(n)-.125*Sample(n-1):Sample(n))/(.343*ms);
                    }
                    double expected=PathAt(2+2*channel,0,false)+PathAt(4-2*channel,1,false)
                        +PathAt(4+2*channel,0,true)+PathAt(10+2*channel,1,true);
                    maxError=Math.Max(maxError,Math.Abs(y[i]-expected));
                }
                Assert.InRange(maxError,0,3e-9);
                Assert.NotEmpty(sweep.Analyze(Array.ConvertAll(y,x=>(float)x)));
            }
            byte[] original=File.ReadAllBytes(path);
            Assert.NotNull((await image.Ask(new("eval",program))).Error);
            Assert.Equal(original,File.ReadAllBytes(path));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task MaterialsCommandUsesEditableLispAndTheRecorder()
    {
        var recipe=await MistFixtures.Scene("materials");
        var program=recipe.Lisp;
        using var image=new LispSession();
        async Task<string> Evaluate(string source)
        {
            var reply=await image.Ask(new("mist",source)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            return reply.Value;
        }
        var text=await Evaluate(program);
        var treated=StudioScene.Read(text);
        var bare=StudioScene.Read(await Evaluate(program.Replace("(treated t)","(treated nil)")));
        Assert.Equal(6,treated.Field.World!.Faces.Length);
        var a=treated.Capture(treated.Mic);
        var b=bare.Capture(bare.Mic);
        using (var view=new StudioView(recipe.WithInitial(text)))
        {
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(view.Animating && clock.Elapsed.TotalSeconds<45)
            {
                view.Update();
                await Task.Delay(5);
            }
            Assert.Empty(view.Status);
            Assert.False(view.Animating);
            Assert.Equal(a.Left,view.Take!.Left);
            Assert.Contains(view.Cloud!.Cloud,p=>Math.Abs(p)>.01);
            using var screen=new VgaSurface(new(972,520),1);
            view.Draw(screen,new(0,0,972,520));
        }
        Assert.Equal(a.Left[..400],b.Left[..400]);
        Assert.True(a.Left.Zip(b.Left,(x,y)=>Math.Abs(x-y)).Max()>.01);
        var result=await image.Ask(new("eval","""
            (let* ((s (mist:scene '(5000 4000 3000) (mist:microphone '(2800 2350 990))
                            (list (mist:source '(500 500 1000))) :horizon-ms 15))
                   (bank (mist:compile-scene s)))
              (length (mist:response bank :capsule :right)))
            """)).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Null(result.Error);
        Assert.Equal("720",result.Value.Trim());
    }
}
