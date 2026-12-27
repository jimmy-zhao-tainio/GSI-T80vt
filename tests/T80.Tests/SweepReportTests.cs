using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class SweepReportTests : IDisposable
{
    private readonly string settings=Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
    private SweepDevices devices=new([new("mic","UMIK")],[new("out","Flex")]);
    private SweepSetup Setup()=>new(settings,()=>devices);
    public void Dispose() => File.Delete(settings);
    // One third octave at 1 kHz differs from a constant gain.
    [Theory]
    [InlineData(0, "STUDIO")]
    [InlineData(4.5, "EXCELLENT")]
    [InlineData(8, "GOOD")]
    [InlineData(12, "AVERAGE")]
    [InlineData(18, "POOR")]
    public void ExcessCountsEvenWhenOnlyOneBandFails(double spike,string grade)
    {
        var points=Enumerable.Range(0,241).Select(i=>{
            double f=20*Math.Pow(1000,i/240d);
            return (f, -23.5+(Math.Abs(Math.Log10(f/1000))<.05?spike:0));
        }).ToArray();
        var report=SweepReport.Read(points,null);
        Assert.Equal(grade,report.Grade);
        Assert.Equal(26,report.Valid);
        if (spike>0)
        {
            Assert.Equal(25,report.Inside);
            Assert.Equal(1000,report.Worst!.Value.Hz);
            Assert.Equal(spike*25/26-3,report.Worst.Value.Excess,8);
        }
        var missing=SweepReport.Read(points.Where(p=>p.f<10000).ToArray(),null);
        Assert.Equal("UNRATED",missing.Grade);
        Assert.False(missing.Regions[^1].Complete);
        Assert.True(report.Regions.All(r=>r.Complete));
        if (spike>0)
        {
            var affected=Assert.Single(report.Regions,r=>r.Outside!=null);
            Assert.Equal("MIDRANGE",affected.Name);
            Assert.Equal(report.Worst,affected.Outside);
        }
    }

    [Fact]
    public void MissingBassIsNotADipAndAMeasuredDipIsNotAPeak()
    {
        var points=Enumerable.Range(0,241).Select(i=>{
            double f=20*Math.Pow(1000,i/240d);
            return (f, f<100?double.NaN:Math.Abs(Math.Log10(f/4000))<.055?-13d:0d);
        }).ToArray();
        var report=SweepReport.Read(points,null);
        Assert.Equal("UNRATED",report.Grade);
        var bass=report.Regions[0];
        Assert.False(bass.Complete);
        Assert.Null(bass.Outside);
        var treble=report.Regions[^1];
        Assert.True(treble.Complete);
        Assert.Equal(4000,treble.Outside!.Value.Hz);
        Assert.True(treble.Outside.Value.Db<SweepReport.Lower(4000));
        Assert.All(report.Thirds,b=>Assert.Single(report.Regions,r=>r.Low<=b.Hz && b.Hz<=r.High));
    }

    [Fact]
    public void ReferenceHasThePublishedBreakpoints()
    {
        Assert.Equal(-5,SweepReport.Lower(125),10);
        Assert.Equal(-3,SweepReport.Lower(250),10);
        Assert.Equal(-3,SweepReport.Lower(2000),10);
        Assert.Equal(-7.5,SweepReport.Lower(16000),10);
    }

    [Fact]
    public void SweepReviewOnlyAttenuatesAndNeverExceedsTheStimulus()
    {
        float[] samples=[-.8f,.4f];
        ListenView.LimitSweepAudition(samples);
        Assert.Equal(-(float)Math.Pow(10,-36/20d),samples[0]);
        Assert.Equal(-.5f*samples[0],samples[1]);
        float[] quiet=[.001f];
        ListenView.LimitSweepAudition(quiet);
        Assert.Equal(.001f,quiet[0]);
        Assert.Throws<IOException>(()=>ListenView.LimitSweepAudition([float.NaN]));
    }

    private sealed class Loop : IListenDevice
    {
        private Action<float[]>? sink;
        public bool Wait,Single;
        public bool Active;
        public int Plays;
        public int Start(ListenSource source,Action<float[]> receive,Action<string> error,string? endpointId=null)
        {
            Assert.Equal(ListenSource.Mic,source);
            Assert.Equal("mic",endpointId);
            sink=receive;
            var quiet=new float[48000];
            quiet[0]=1e-8f;
            receive(quiet);
            return 48000;
        }
        public void Play(float[] mono,int rate,Action<string?> ended,string? endpointId=null) => throw new InvalidOperationException();
        public void PlaySweep(float[] stereo,int rate,Action<string?> ended,string endpointId)
        {
            Assert.Equal("out",endpointId);
            Plays++;
            Active=true;
            if (Wait) return;
            Assert.InRange(Plays,1,3);
            float peak=(float)Math.Pow(10,-36/20d);
            Assert.InRange(stereo.Max(x=>Math.Abs(x)),peak*.99999f,peak);
            Assert.Equal(12*rate,stereo.Length);
            var mic=new float[7*rate];
            for(int i=0;i<stereo.Length/2;i++)
            {
                float l=stereo[2*i],r=stereo[2*i+1];
                if(Single?r!=l:Plays==1?r!=0:Plays==2?l!=0:r!=l) throw new InvalidOperationException();
                mic[i+300]=(l+r)*.4f;
            }
            sink!(mic);
            ended(null);
        }
        public void Stop() => Active=false;
        public void Dispose() => Stop();
    }

    [Fact]
    public async Task SilentUntilSpaceThenThreeSweepsAndAReadableReport()
    {
        var loop=new Loop();
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var v=new ListenView(()=>ready.TrySetResult(),loop,loop,Setup());
        v.Open(ListenSource.Sweep);
        Assert.Equal(0,loop.Plays);
        v.Key(Keys.Space);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(3,loop.Plays);
        Assert.False(loop.Active);
        Assert.Equal("STUDIO",v.Report!.Grade);
        Assert.All(v.Stereo!.Interaction,x=>Assert.InRange(x,3.00,3.02));
        v.Key(Keys.D1);
        Assert.Same(v.Stereo.Channels[0],v.Report);
        v.Key(Keys.T);
        Assert.True(v.Report!.RoomTarget);
        v.Key(Keys.D2);
        Assert.Same(v.Stereo.Channels[1],v.Report);
        v.Key(Keys.D3);
        Assert.Equal(5,v.Stereo.Profiles.Length);
        Assert.All(v.Stereo.Channels,c=>Assert.Equal(c.Fine.Length,c.Measurement!.Margins.Length));
        var measured=v.Stereo;
        v.Key(Keys.N);
        for(int i=0;i<5;i++)
        {
            v.Key(Keys.F);
            using var surface=new VgaSurface(new Size(896,448),1);
            v.Draw(surface,new(0,0,896,448));
        }
        Assert.Same(measured,v.Stereo);
        v.Key(Keys.N);
        Assert.Equal(31,v.Report.Decay.Length);
        Assert.All(v.Report.Decay,bins=>Assert.Equal(v.Report.Fine.Length,bins.Length));
        foreach (var size in new Size[]{new(920,430),new(640,320),new(350,150)})
        {
            using var font=new VgaSurface(size,1);
            v.Draw(font,new(Point.Empty,size));
            if (size.Height>=320)
            {
                Assert.True(v.Spectrum.Bottom<v.Field.Top);
                Assert.Equal(v.Field.Width,v.Spectrum.Width);
                Assert.True(v.Probe(new(v.Spectrum.Left+8,v.Spectrum.Top+10)));
                v.Draw(font,new(Point.Empty,size));
            }
            Assert.True(v.Probe(new(v.Field.Left+2,v.Field.Top+2)));
            v.Draw(font,new(Point.Empty,size));
            v.Probe(new(-1,-1));
        }
        v.Key(Keys.S);
        v.Key(Keys.S);
        Assert.Equal(3,loop.Plays);
    }

    [Fact]
    public async Task TheSelectedFileChangesTheReportButNeverStartsTheSweep()
    {
        var setup=Setup();
        setup.Refresh();
        var path=settings+".txt";
        try
        {
            File.WriteAllText(path,"20 0\n250 0\n500 10\n2000 10\n4000 0\n20000 0");
            setup.SetCalibration(path);
            var loop=new Loop();
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var v=new ListenView(()=>ready.TrySetResult(),loop,loop,Setup());
            v.Open(ListenSource.Sweep);
            Assert.Equal(0,loop.Plays);
            v.Key(Keys.Space);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(3,loop.Plays);
            var bands=v.Report!.Thirds;
            double At(int hz)=>bands.Single(b=>b.Hz==hz).Db;
            Assert.InRange(At(1000)-At(100),-10.01,-9.99);
            v.Key(Keys.R);
            v.Key(Keys.Delete);
            Assert.Null(Setup().Prepare());
            Assert.Equal(3,loop.Plays);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(10)]
    public async Task SinglePassPlaysBothAndDoesNotInventIndividualMeasurements(int startHz)
    {
        var loop=new Loop { Single=true };
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var v=new ListenView(()=>done.TrySetResult(),loop,loop,Setup());
        v.Open(ListenSource.Sweep);
        using var font=new VgaSurface(new Size(896,448),1);
        var bounds=new Rectangle(0,0,896,448);
        v.Draw(font,bounds);
        v.Press(new(100,54),false,false);
        Assert.True(v.CombinedOnly);
        v.Key(Keys.B);
        Assert.False(v.CombinedOnly);
        v.Key(Keys.B);
        Assert.Equal(20,v.SweepStartHz);
        if (startHz==10) v.Key(Keys.L);
        Assert.Equal(startHz,v.SweepStartHz);
        Assert.Equal(0,loop.Plays);
        v.Key(Keys.Space);
        v.Key(Keys.L);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(startHz,v.SweepStartHz);
        var readings=v.Report!.Measurement!.Waterfall;
        double drop=readings[20][0]-readings[0][0];
        // Both chirps now support the same guarded inverse in a clean loopback.
        Assert.False(v.Report.Measurement.LimitedDecay);
        Assert.InRange(drop,-28.57,-28.55);
        Assert.Single(v.Stereo!.Channels);
        Assert.Empty(v.Stereo.Interaction);
        Assert.Empty(v.Stereo.ThirdInteraction);
        Assert.Empty(v.Stereo.Readings);
        foreach(var key in new[]{Keys.D1,Keys.D2,Keys.D3,Keys.F,Keys.T,Keys.N,Keys.W,Keys.S,Keys.S})
        {
            v.Key(key);
            v.Draw(font,bounds);
        }
        Assert.Single(v.Stereo.Channels);
        Assert.Equal(1,loop.Plays);
        Assert.False(loop.Active);
    }

    [Fact]
    public void DisconnectAfterReadyDoesNotSendTheSweepToTheDefaultDevice()
    {
        var loop=new Loop { Wait=true };
        using var v=new ListenView(()=>{},loop,loop,Setup());
        v.Open(ListenSource.Sweep);
        devices=devices with { Outputs=[new("other","Laptop")] };
        v.Key(Keys.Space);
        Assert.Equal(0,loop.Plays);
        Assert.Null(v.Report);
    }

    [Fact]
    public void RepeatedSpaceDoesNotInterruptTheRunButLeavingStopsIt()
    {
        var loop=new Loop { Wait=true };
        using var v=new ListenView(()=>{},loop,loop,Setup());
        v.Open(ListenSource.Sweep);
        v.Key(Keys.Space);
        Assert.True(loop.Active);
        v.Key(Keys.Space);
        Assert.True(loop.Active);
        Assert.Equal(1,loop.Plays);
        v.SetFocus(false);
        Assert.False(loop.Active);
        Assert.Null(v.Report);
    }
}
