using System.Diagnostics;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private readonly IListenDevice generator=output??new PlaybackAudio();
    private CancellationTokenSource? measurement;
    private bool measuring,showTrace;
    private string phase="READY";
    private static readonly string[] Channels=["LEFT","RIGHT","L+R"];
    private SampleTape[] takes=[];
    private int channel;
    internal int SweepStartHz { get; private set; } = 20;
    internal bool CombinedOnly { get; private set; }
    private string TakeName(int index)=>sweepFile!=null?"SIM CH1":CombinedOnly?"L+R":Channels[index];
    private bool roomTarget,showNoise,relativeDecay;
    private int smoothing;
    private static readonly string[] Widths=["1/3","1/6","1/12","1/24","VAR"];
    internal StereoSweepReport? Stereo { get; private set; }
    internal SweepReport? Report=>Stereo?.Channels[channel];
    private bool ShowResponse => Report!=null && !showTrace;
    private double SweepHigh => Math.Min(20000,Rate*.45);

    // Separate the output ceiling from analysis, calibration and view gain.
    // Reject a bad stimulus rather than altering the measurement reference.
    private static readonly float SweepPeak=(float)Math.Pow(10,-36/20d);
    internal static void LimitSweepAudition(float[] samples)
    {
        float peak=0;
        foreach(float sample in samples)
        {
            if (!float.IsFinite(sample)) throw new IOException("Invalid sweep recording");
            peak=Math.Max(peak,Math.Abs(sample));
        }
        if (peak>SweepPeak)
            for(int i=0;i<samples.Length;i++) samples[i]=(float)(samples[i]*(double)SweepPeak/peak);
    }

    private static float[] StereoSweep(float[] mono,int pass)
    {
        float[] result=new float[2*mono.Length];
        for(int i=0;i<mono.Length;i++)
        {
            if (!(Math.Abs(mono[i])<=SweepPeak)) throw new IOException("Invalid sweep level");
            if (pass!=1) result[2*i]=mono[i];
            if (pass!=0) result[2*i+1]=mono[i];
        }
        return result;
    }

    private void FitSweep(double? seconds=null)
    {
        Fit(seconds);
        upper=Scale(Math.Min(Nyquist,SweepHigh*1.08));
    }

    private void CancelMeasurement()
    {
        if (measurement==null) return;
        var job=measurement;
        measurement=null;
        job.Cancel();
        generator.Stop();
        audio.Stop();
        listening=false;
        phase="STOP";
    }

    private bool MeasurementKey(Keys key)
    {
        // The output callback and capture tail end the run. Key repeat
        // must not interrupt the sweep. Leaving the view still aborts it.
        if (measurement!=null) return true;
        if (key==Keys.I && Report!=null)
        {
            if (ShowingInference) CloseInference();
            else if (!playing && rendering==null) OpenInference();
            return true;
        }
        if (ShowingInference && key is Keys.S or Keys.F or Keys.W or Keys.T or Keys.N)
            CloseInference();
        switch (key)
        {
            case Keys.L when SettingUp:
                SweepStartHz=SweepStartHz==20?10:20;
                return true;
            case Keys.B when SettingUp:
                CombinedOnly=!CombinedOnly;
                return true;
            case Keys.R: case Keys.M: case Keys.O: case Keys.C:
            case Keys.Delete when Report==null:
                ConfigureSweep(key);
                return true;
            case Keys.Space:
                if (playing || rendering!=null) StopSound();
                else if (SettingUp && (phase=="OFFLINE" || error!=null)) ConfigureSweep(Keys.R);
                else _=Measure();
                return true;
            case >=Keys.D1 and <=Keys.D3 when Report!=null:
                if (playing || rendering!=null) StopSound();
                if (CombinedOnly || ShowingInference && channel==key-Keys.D1) return true;
                channel=key-Keys.D1;
                CancelGesture();
                if (takes.Length!=0)
                {
                    Load(takes[channel]);
                    FitSweep();
                }
                if (ShowingInference) OpenInference();
                return true;
            case Keys.F when ShowResponse:
                smoothing=(smoothing+1)%Stereo!.Profiles.Length;
                return true;
            case Keys.W when ShowResponse:
                relativeDecay=!relativeDecay;
                showNoise=false;
                return true;
            case Keys.N when ShowResponse && Report!.Measurement!=null:
                showNoise=!showNoise;
                return true;
            case Keys.T when ShowResponse:
                roomTarget=!roomTarget;
                Stereo=Stereo!.WithTarget(roomTarget);
                return true;
            case Keys.S when Report!=null:
                if (playing || rendering!=null) StopSound();
                showTrace=!showTrace;
                CancelGesture();
                probe=null;
                return true;
            case Keys.D0 when !ShowResponse: FitSweep(listening?9:null); return true;
            default: return Report==null || ShowResponse;
        }
    }

    private async Task Measure()
    {
        Freeze();
        StopSound();
        CancelGesture();
        MicCalibration? calibration;
        try { calibration=route!.Prepare(); }
        catch (Exception e) when (SetupError(e))
        {
            Ready(e.Message);
            return;
        }
        ClearMeasurement();
        using var job=new CancellationTokenSource();
        measurement=job;
        var token=job.Token;
        try
        {
            // Keep each capture separate, including its quiet floor and tail.
            // Publish only after the requested sequence succeeds.
            int count=CombinedOnly?1:3;
            var tapes=new SampleTape[count];
            var reports=new SweepReport[count];
            ListenSweep? sweep=null;
            for (int pass=0;pass<count;pass++)
            {
                token.ThrowIfCancellationRequested();
                channel=pass;
                phase="NOISE";
                Load(new SampleTape(Rate));
                Start();
                if (!listening) throw new IOException(error??"Microphone unavailable");
                if (pass>0 && Rate!=tapes[0].Rate) throw new IOException("Microphone sample rate changed");
                FitSweep(9);
                sweep??=new ListenSweep(Rate,calibration,SweepStartHz);
                reports[pass]=await MeasurePass(sweep,CombinedOnly?2:pass,route.Output!.Id,token);
                token.ThrowIfCancellationRequested();
                tapes[pass]=tape;
            }
            ShowReport(CombinedOnly?new StereoSweepReport(reports[0]):new StereoSweepReport(reports[0],reports[1],reports[2]),
                tapes,sweep!.Signal,calibration);
            phase="HOLD";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or TimeoutException)
        {
            error=TakeName(channel)+ "  "+(ex is TimeoutException ? "Sweep output timeout" : ex.Message);
            phase="STOP";
        }
        finally
        {
            if (measurement==job)
            {
                measurement=null;
                listening=false;
                generator.Stop();
                audio.Stop();
                FitSweep();
                redraw();
            }
        }
    }

    private void ClearMeasurement()
    {
        ClearInference();
        Stereo=null;
        takes=[];
        showTrace=false;
        probe=null;
        channel=0;
    }

    private async Task<SweepReport> MeasurePass(ListenSweep sweep,int pass,string outputId,CancellationToken token)
    {
        var clock=Stopwatch.StartNew();
        while (tape.End<Rate*.70)
        {
            if (clock.Elapsed.TotalSeconds>3) throw new IOException("No microphone packets");
            await Task.Delay(20,token);
        }
        token.ThrowIfCancellationRequested();
        if (!tape.Slice(0,tape.End).Any(x=>x!=0)) throw new IOException("Microphone silent");
        var ended=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        phase="SWEEP";
        generator.PlaySweep(StereoSweep(sweep.Signal,pass),Rate,reason=>ended.TrySetResult(reason),outputId);
        var failure=await ended.Task.WaitAsync(TimeSpan.FromSeconds(10),token);
        if (failure!=null) throw new IOException(failure);
        phase="TAIL";
        await Task.Delay(1100,token);
        token.ThrowIfCancellationRequested();
        audio.Stop();
        listening=false;
        FitSweep();
        phase="ANALYZE";
        var captured=tape.Slice(0,tape.End);
        var result=await Task.Run(()=>AnalyzeSweep(sweep,captured,token),token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static SweepReport AnalyzeSweep(ListenSweep sweep,float[] captured,CancellationToken token)
    {
        var points=sweep.Analyze(captured,token);
        var quality=new SweepReport.Evidence(sweep.Smoothed,sweep.Margins,
            20*Math.Log10(captured.Max(Math.Abs)),sweep.MedianDb,sweep.WaterfallDb,sweep.LimitedDecay);
        return SweepReport.Read(points,sweep.BassTailDb,sweep.Decay,sweep.MedianDb,quality);
    }

    private string? sweepFile;
    private CancellationTokenSource? readingFile;

    // One virtual capsule. Combining the channels here could erase a real
    // pressure difference. Neither the live routes nor mic calibration apply.
    internal async Task OpenSweepFile(string path)
    {
        ClearMeasurement();
        sweepFile=Path.GetFileName(path);
        using var job=new CancellationTokenSource();
        readingFile=job;
        var token=job.Token;
        try
        {
            var result=await Task.Run(()=>
            {
                var (samples,rate,startHz)=Acoustics.StudioAudio.ReadSweep(path);
                token.ThrowIfCancellationRequested();
                var recorded=Array.ConvertAll(samples,x=>(float)x);
                var sweep=new ListenSweep(rate,startHz:startHz);
                var pass=AnalyzeSweep(sweep,recorded,token);
                var trace=new SampleTape(rate);
                trace.Append(recorded);
                return (trace,pass,startHz,sweep.Signal);
            },token);
            if (disposed) return;
            Plan=new ListenPlan(Gain:36,Range:70);
            SweepStartHz=result.startHz;
            Load(result.trace);
            FitSweep();
            ShowReport(new StereoSweepReport(result.pass),[result.trace],result.Signal,null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            error=ex.Message;
        }
        finally
        {
            readingFile=null;
            if (!disposed) redraw();
        }
    }

    private string SweepStatus()
    {
        string mode=Report!=null ? "SPECTRUM" : phase;
        string peak=peakDb> -110 ? $"   {peakHz:0} Hz   {peakDb:0.0} dBFS" : "";
        string routing=CombinedOnly?"L+R ONLY":measurement!=null?$"{channel+1}/3  {Channels[channel]}" :
            Report!=null?Channels[channel]:"L  R  L+R";
        return $"MIC  {mode}  {routing}  {SweepStartHz}-{SweepHigh:0} Hz  -36 dBFS OUT{peak}";
    }
}
