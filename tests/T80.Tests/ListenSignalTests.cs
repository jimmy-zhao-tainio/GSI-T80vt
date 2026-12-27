using System.Runtime.InteropServices;
using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenSignalTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("listen-signals-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    private SweepSetup Setup() => new(Path.Combine(root,"setup"),
        () => new([new("mic","Test input")], [new("out","Test output")]));

    private sealed class Devices : IListenDevice
    {
        internal ListenSource Source;
        internal Action<float[]>? Input;
        internal List<float[]> Drives = [];
        internal readonly float[] Quiet = new float[48000];
        internal float[] Response = [];
        internal int Channel = 2;

        public int Start(ListenSource source, Action<float[]> receive, Action<string> error, string? endpointId = null)
        {
            Input = receive;
            Source = source;
            if (endpointId != null)
            {
                Assert.Equal("mic", endpointId);
                Quiet[0] = 1e-8f;
                receive(Quiet);
            }
            return 48000;
        }

        public void PlaySweep(float[] stereo, int rate, Action<string?> ended, string endpointId)
        {
            Assert.Equal("out", endpointId);
            Assert.Equal(48000, rate);
            var mono = new float[stereo.Length / 2];
            for (int i = 0; i < mono.Length; i++)
            {
                if (Channel == 2) Assert.Equal(stereo[2*i], stereo[2*i+1]);
                else Assert.Equal(0,stereo[2*i+1-Channel]);
                mono[i] = stereo[2*i+(Channel == 1 ? 1 : 0)];
            }
            Drives.Add(mono);
            Response = new float[mono.Length+rate];
            for (int i = 0; i < mono.Length; i++)
            {
                Response[i+300] += mono[i] * .4f;
                Response[i+1000] -= mono[i] * .15f;
            }
            Input!(Response);
            ended(null);
        }
        public void Play(float[] mono,int rate,Action<string?> ended,string? endpointId=null) => throw new InvalidOperationException();
        public void Stop() => Input = null;
        public void Dispose() => Stop();
    }

    private static float[] Read(ListenView view) =>
        MemoryMarshal.Cast<byte,float>(Convert.FromBase64String(view.AudioInput().Samples)).ToArray();

    [Fact]
    public void SwitchingSourcesAndOpeningSetupDoesNotMixOrEraseTheRecording()
    {
        var devices = new Devices();
        using var view = new ListenView(()=>{},devices,devices,Setup());
        view.Open(ListenSource.Playback);
        var original = new float[] { .1f,-.2f,.3f };
        devices.Input!(original);
        view.Key(Keys.Space);
        view.Key(Keys.M);
        Assert.Equal(ListenSource.Mic, devices.Source);
        var mic = new float[] { .3f,-.4f,.5f };
        devices.Input!(mic);
        view.Key(Keys.Space);
        view.Key(Keys.S);
        Assert.Equal(Stimulus.Sweep, view.Signal);
        view.Key(Keys.Right);
        Assert.Equal(Stimulus.Pulse, view.Signal);
        view.Key(Keys.Left);
        Assert.Equal(Stimulus.Sweep, view.Signal);
        view.Key(Keys.Back);
        Assert.Equal(mic, Read(view));
        view.Key(Keys.M);
        Assert.Equal(original, Read(view));
        Assert.Empty(devices.Drives);
    }

    [Fact]
    public void GainSurvivesFreshViewsAndIsSeparateForEachSource()
    {
        var devices = new Devices();
        ListenView Open()
        {
            var view = new ListenView(()=>{},devices,devices,Setup(),new ListenGains(root));
            view.Open(ListenSource.Playback);
            return view;
        }
        using (var view = Open())
        {
            view.Key(Keys.Add);
            view.Key(Keys.M);
            view.Key(Keys.Subtract);
            view.Key(Keys.T);
            view.Key(Keys.Add);
            view.Key(Keys.Right);
            Assert.Equal(39,view.Plan.Gain);
        }
        using var again = Open();
        Assert.Equal(3,again.Plan.Gain);
        again.Key(Keys.M);
        Assert.Equal(-3,again.Plan.Gain);
        again.Key(Keys.S);
        Assert.Equal(39,again.Plan.Gain);
        again.Key(Keys.Back);
        Assert.Equal(-3,again.Plan.Gain);
        Assert.Empty(devices.Drives);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SingleTriggerHoldsTheUnmodifiedMicAndReturnsToThePreviousTake(int steps)
    {
        var devices = new Devices();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var view = new ListenView(()=>done.TrySetResult(),devices,devices,Setup());
        view.Open(ListenSource.Playback);
        var original = new float[] { .4f,.1f,-.2f };
        devices.Input!(original);
        view.Key(Keys.Space);
        view.Key(Keys.T);
        for (int i=0; i<steps; i++) view.Key(Keys.Right);
        var test = ListenStimulus.Choices[1+steps];
        Assert.Equal(test,view.Signal);
        for (int i=0;i<10;i++) view.Key(Keys.Add);
        Assert.Equal(60,view.Plan.Gain);
        Assert.Empty(devices.Drives);
        view.Key(Keys.Space);
        view.Key(Keys.Space);
        view.Key(Keys.Right);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var emitted = Assert.Single(devices.Drives);
        Assert.Equal(ListenStimulus.Create(test,48000,view.TestHz),emitted);
        Assert.InRange(emitted.Max(Math.Abs),.01584f,(float)Math.Pow(10,-36/20d));
        Assert.True(view.TestHeld);
        Assert.Null(view.Report);
        Assert.Null(devices.Input);
        using var surface = new VgaSurface(new Size(768,432),1);
        view.Draw(surface,new(Point.Empty,surface.Size));
        Assert.NotNull(view.Reading);
        if (test == Stimulus.Tone)
        {
            Assert.NotNull(view.Reading.ToneSpectrum);
            Assert.Null(view.Reading.ThdPercent);
            view.Key(Keys.S);
            view.Draw(surface,new(Point.Empty,surface.Size));
            Assert.True(view.Field.Width > 0);
            view.Key(Keys.S);
        }
        else if (test is Stimulus.White or Stimulus.Pink)
        {
            var reading = view.Reading;
            Assert.NotNull(reading.BandsDb);
            double bandDb = 10*Math.Log10(reading.BandsDb.Sum(db=>Math.Pow(10,db/10)));
            Assert.InRange(bandDb, reading.LevelDb-.6,reading.LevelDb+.6);
        }
        else Assert.NotNull(view.Reading.TailDb);
        Assert.Equal(devices.Quiet.Concat(devices.Response),Read(view));
        view.Key(Keys.Back);
        Assert.Equal(original,Read(view));
        Assert.False(view.TestHeld);
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(44100)]
    [InlineData(48000)]
    public void DriveIsFiniteAndBoundedAndNoiseHasTheRequestedSlope(int rate)
    {
        foreach (var test in ListenStimulus.Choices.Skip(1))
        {
            var samples = ListenStimulus.Create(test,rate,test==Stimulus.Burst?63:1000);
            Assert.InRange(samples.Max(Math.Abs),.01584f,(float)Math.Pow(10,-36/20d));
            Assert.True(samples.All(float.IsFinite));
            Assert.Equal(0,samples[0]);
            Assert.Equal(0,samples[^1]);
            if (test == Stimulus.Pulse) Assert.InRange(Math.Abs(samples.Sum(x=>(double)x)),0,1e-7);
            if (test == Stimulus.Burst)
            {
                int rises = Enumerable.Range(1,samples.Length-1).Count(i=>samples[i]>0 && samples[i-1]<=0);
                Assert.Equal(6,rises);
                continue;
            }
            if (test is not (Stimulus.White or Stimulus.Pink)) continue;
            Assert.Equal(rate*3+rate/5,samples.Length);
            // Compare mean energy per bin in bands two octaves apart.
            const int size=4096;
            var db=new float[size/2+1];
            double low=0,high=0;
            for (int at=rate/4;at+size<rate*3;at+=size)
            {
                Spectral.Analyze(samples.AsSpan(at,size),db);
                for (int k=32;k<64;k++) low+=Math.Pow(10,db[k]/10d);
                for (int k=128;k<256;k++) high+=Math.Pow(10,db[k]/10d);
            }
            double slope=10*Math.Log10(high/(4*low));
            double expected=test==Stimulus.Pink ? -6.02 : 0;
            Assert.InRange(slope,expected-1.5,expected+1.5);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SingleChannelToneHonorsFrequencyAndLeavesOtherChannelSilent(int channel)
    {
        var devices = new Devices { Channel = channel };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var view = new ListenView(()=>done.TrySetResult(),devices,devices,Setup());
        view.Open(ListenSource.Playback);
        view.Key(Keys.S);
        view.Key(Keys.Left);
        Assert.Equal(Stimulus.Tone, view.Signal);
        for (int i=0; i<=channel; i++) view.Key(Keys.B);
        view.Key(Keys.F);
        view.Key(Keys.F);
        Assert.Equal(63,view.TestHz);
        Assert.Empty(devices.Drives);
        view.Key(Keys.Space);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var emitted = Assert.Single(devices.Drives);
        Assert.InRange(emitted.Max(Math.Abs),.01584f,(float)Math.Pow(10,-36/20d));
        Assert.InRange(view.Reading!.Frequency,62.999,63.001);
        Assert.Null(view.Reading.ThdPercent);
    }

    [Theory]
    [InlineData(44100, 1000, 1000.27)]
    [InlineData(48000, 63, 62.989)]
    [InlineData(48000, 2000, 1999.51)]
    public void HarmonicsFollowTheMeasuredFundamental(int rate, int hz, double actual)
    {
        // Independent source, arbitrary phases, unequal device clocks.
        var data = new float[4 * rate];
        for (int i = rate + rate / 8; i < 3 * rate; i++)
        {
            double phase = Math.Tau * actual * i / rate;
            data[i] = (float)(.02 * (Math.Cos(phase + .04) +
                .03 * Math.Cos(2*phase + 2.2) + .04 * Math.Sin(3*phase - 1.7)));
        }
        var result = ListenReading.Measure(data,rate,rate,Stimulus.Tone,hz);
        Assert.Null(result.Issue);
        Assert.InRange(result.Frequency, actual-.001, actual+.001);
        Assert.InRange(result.ThdPercent!.Value, 4.99, 5.01);
        Assert.Equal(20*Math.Log10(.03),result.HarmonicDb![0]!.Value,2);
        Assert.Equal(20*Math.Log10(.04),result.HarmonicDb![1]!.Value,2);
        Assert.Null(result.HarmonicDb![3]);
    }

    [Theory]
    [InlineData("pure")]
    [InlineData("empty")]
    [InlineData("clipped")]
    [InlineData("drop")]
    [InlineData("ambient")]
    [InlineData("incomplete")]
    [InlineData("wrong tone")]
    public void UnreliableTonesDoNotReadAsZeroDistortionOrAsAValidNumber(string fault)
    {
        const int rate=48000;
        var data = new float[rate * 4];
        int frequency = fault == "wrong tone" ? 997 : 1000;
        for (int i = 0; i < data.Length; i++)
        {
            double phase = Math.Tau * frequency * i / rate;
            if (i > rate && fault != "empty" && !(fault == "drop" && i >= rate*2))
                data[i] = (float)(.01 * Math.Sin(phase));
            if (fault == "ambient") data[i] += (float)(.0003 * Math.Cos(2*phase));
            if (fault == "clipped" && i==2*rate) data[i] = 1;
        }
        if (fault == "incomplete") Array.Resize(ref data,rate*2);
        var reading = ListenReading.Measure(data,rate,rate,Stimulus.Tone,1000);
        Assert.Null(reading.ThdPercent);
        if (fault is "pure" or "ambient") Assert.Null(reading.HarmonicDb![0]);
        else Assert.NotNull(reading.Issue);
    }

    [Fact]
    public void TimeSelectionExportsFullBandwidthUnscaledFloatWavOnce()
    {
        var devices = new Devices();
        using var view = new ListenView(()=>{},devices,devices,Setup());
        view.Open(ListenSource.Mic);
        var path = Path.Combine(root, "first.wav");
        var data = Enumerable.Range(0,48000).Select(i=>(float)Math.Sin(i*.925)*.27f).ToArray();
        devices.Input!(data);
        Assert.Throws<InvalidOperationException>(()=>view.SaveCapture(path));
        view.Key(Keys.Space);
        view.Key(Keys.Add);
        view.Key(Keys.D0);
        using var surface = new VgaSurface(new Size(768,432),1);
        view.Draw(surface,new(Point.Empty,surface.Size));
        view.Press(new(60,40),false,false);
        view.Release(new(420,120),false);
        var selection = view.Selection!.Value;
        view.SaveCapture(path);
        Assert.Throws<IOException>(()=>view.SaveCapture(path));
        var (wav, rate) = T80.Acoustics.StudioAudio.Read(path);
        Assert.Equal(48000,rate);
        Assert.Equal(data[(int)selection.Start..(int)selection.End],wav.Select(x=>(float)x));
        Assert.Empty(devices.Drives);
    }

    [Fact]
    public void ClickingSignalFrequencyOrChannelNeverTriggersPlayback()
    {
        var devices = new Devices();
        using var view = new ListenView(()=>{},devices,devices,Setup());
        view.Open(ListenSource.Playback);
        view.Key(Keys.T);
        using var surface = new VgaSurface(new Size(960,480),1);
        view.Draw(surface,new(Point.Empty,surface.Size));
        view.Press(new(31*8,66),false,false);
        Assert.Equal(Stimulus.White,view.Signal);
        view.Key(Keys.Right);
        view.Key(Keys.Right);
        Assert.Equal(Stimulus.Burst,view.Signal);
        Assert.Equal(63,view.TestHz);
        view.Press(new(150,36),false,false);
        Assert.Equal(100,view.TestHz);
        view.Press(new(150,36),true,false);
        Assert.Equal(63,view.TestHz);
        view.Press(new(150,52),false,false);
        Assert.Empty(devices.Drives);
    }
}
