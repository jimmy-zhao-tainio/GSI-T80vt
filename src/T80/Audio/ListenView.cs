using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using T80.Lisp;

namespace T80.Audio;

internal sealed record ListenPlan(int Size = 4096, double Gain = 0, double Range = 90, double Speed = 1,
    bool Harmonics = false)
{
    internal static ListenPlan Parse(string json)
    {
        try
        {
            var p = JsonSerializer.Deserialize<ListenPlan>(json);
            if (p is { Size: 512 or 1024 or 2048 or 4096 or 8192 or 16384, Gain: >= -60 and <= 60,
                Range: >= 24 and <= 120, Speed: .5 or 1 or 2 }) return p;
        }
        catch (JsonException) { }
        throw new IOException("Invalid EAR:LISTEN settings");
    }
}

internal readonly record struct Passage(long Start, long End, double Low, double High);

internal sealed partial class ListenView(Action redraw,IListenDevice? capture=null,IListenDevice? output=null,SweepSetup? setup=null,ListenGains? gains=null) : LiveView("listen", Stock())
{
    private static string Stock()
    {
        using var stream = typeof(ListenView).Assembly.GetManifestResourceStream("listen.lisp")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private readonly ListenGains displayGains = gains ?? new ListenGains(null);
    private readonly IListenDevice audio = capture??new PlaybackAudio();
    private SampleTape tape = new(48000);
    private CancellationTokenSource? rendering;
    private readonly Stopwatch playClock = new();
    private bool disposed, listening, playing, fullBand;
    private ListenSource input;
    private string? error;
    private Passage sounding;
    private int Rate => tape.Rate;
    private double Nyquist => Rate * .5;
    internal ListenPlan Plan { get; private set; } = new();
    internal Passage? Selection { get; private set; }
    internal override bool IsDisposed => disposed;
    internal override bool Animating => listening || playing || rebuilding || measurement != null || Inferring;

    internal void Open(ListenSource source)
    {
        Fit(12);
        if (source == ListenSource.Sweep)
        {
            BeginTest(Stimulus.Sweep);
            return;
        }
        input = source;
        Plan = Plan with { Gain = displayGains.Read(input) };
        if (input == ListenSource.Demo) Load(SampleTape.Calibration());
        else Start();
    }

    internal void Load(SampleTape data)
    {
        tape = data;
        Selection = null;
        pinnedHz = 0;
        ResetPlot();
        Fit();
    }

    private void Start()
    {
        StopSound();
        error = null;
        try
        {
            // The first packet can arrive before Start returns the sample rate.
            var ready = new object();
            lock (ready)
            {
                int rate = audio.Start(input, data =>
                {
                    lock (ready) tape.Append(data);
                }, reason =>
                {
                    CancelMeasurement();
                    listening = false;
                    error = reason;
                    redraw();
                },route?.Mic?.Id);
                if (rate != Rate) { Load(new SampleTape(rate)); Fit(12); }
                listening = true;
            }
            Selection = null;
        }
        catch (IOException e) { error = e.Message; }
    }

    private void Freeze()
    {
        CancelMeasurement();
        if (!listening) return;
        listening = false;
        audio.Stop();
        // Keep the frame coordinates from the last paint during a drag.
        if (to == 0) { long length = Span; to = tape.End; from = to - length; }
    }

    private void StopSound()
    {
        rendering?.Cancel();
        rendering = null;
        audio.Stop();
        playing = false;
        playClock.Reset();
    }

    internal override void SetFocus(bool active)
    {
        focused = active;
        if (active) return;
        BeforeEdit();
        history = [];
        historyFrames = [];
    }

    internal override void BeforeEdit()
    {
        Freeze();
        StopSound();
        probe = null;
        bandText = null;
        CancelGesture();
    }

    internal override ListenInput AudioInput()
    {
        Freeze();
        var slice = Selection ?? new Passage(tape.First, tape.End, 0, Nyquist);
        var data = tape.Slice(slice.Start, slice.End);
        return new ListenInput(Rate, slice.Low, slice.High, Convert.ToBase64String(MemoryMarshal.AsBytes(data.AsSpan())));
    }

    internal override void ApplySource(string source, string value)
    {
        var next = ListenPlan.Parse(value);
        if (next.Size != Plan.Size) ResetPlot();
        Plan = next;
        Source = source;
        error = null;
    }

    private async Task Audition(bool bypass)
    {
        if (rendering != null || playing) { StopSound(); return; }
        Freeze();
        var region = Selection ?? new Passage(Math.Max(tape.First, from), Math.Min(tape.End, to), 0, Nyquist);
        if (region.End <= region.Start) return;
        fullBand = bypass;
        sounding = region;
        int rate = Rate;
        var samples = tape.Slice(region.Start, region.End);
        var plan = Plan;
        error = null;
        using var job = new CancellationTokenSource();
        rendering = job;
        try
        {
            var filtered = await Task.Run(() => Spectral.Extract(samples, rate, plan.Size,
                bypass ? 0 : region.Low, bypass ? rate * .5 : region.High, plan.Speed, job.Token), job.Token);
            if (job.IsCancellationRequested || disposed) return;
            if (measuring) LimitSweepAudition(filtered);
            audio.Play(filtered, rate, reason =>
            {
                playing = false;
                playClock.Reset();
                error = reason;
                redraw();
            },route?.Output?.Id);
            playing = true;
            playClock.Restart();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or ArgumentException) { error = e.Message; }
        finally
        {
            if (rendering == job) rendering = null;
            if (!disposed) redraw();
        }
    }

    internal override void Key(Keys key)
    {
        if (disposed || !focused || Sweeping) return;
        if (EnteringBand) { BandKey(key); return; }
        if (key == Keys.S && ToneResult)
        {
            StopSound();
            toneTrace = !toneTrace;
            probe = null;
            CancelGesture();
            return;
        }
        if (key == Keys.V && CanSave) { ChooseSave(); return; }
        if (sweepFile == null && input != ListenSource.Demo && measurement == null)
        {
            if (measuring && key == Keys.Back) { ReturnToMonitor(); return; }
            if (!measuring && key == Keys.M) { SwitchInput(); return; }
            if (SettingUp && key is Keys.Left or Keys.Right or Keys.T)
            {
                CycleTest(key == Keys.Left ? -1 : 1);
                return;
            }
            if ((!measuring || SettingUp || TestHeld) && key is Keys.S or Keys.T)
            {
                if (!measuring) beforeTest = PauseMonitor();
                else BeforeEdit();
                BeginTest(key == Keys.S ? Stimulus.Sweep : TestHeld ? Signal : Stimulus.Pulse);
                return;
            }
        }
        if (sweepFile!=null)
        {
            // A file stays an inspection, including after a failed read and
            // in the spectrogram. Never enter setup, capture or audition.
            if (Report==null) return;
            if (key is Keys.F or Keys.W or Keys.T or Keys.S or Keys.I) { MeasurementKey(key); return; }
            if (ShowResponse || key is Keys.Space or Keys.A or Keys.P) return;
        }
        if (measuring && MeasurementKey(key)) return;
        switch (key)
        {
            case Keys.B: bandText = ""; invalidBand = false; break;
            case Keys.Space:
                if (input == ListenSource.Demo) _ = Audition(false);
                else if (listening) Freeze();
                else Start();
                break;
            case Keys.P: _ = Audition(false); break;
            case Keys.A: _ = Audition(true); break;
            case Keys.H: Plan = Plan with { Harmonics = !Plan.Harmonics }; pinnedHz = 0; break;
            case Keys.G: SetGain(0); break;
            case Keys.Subtract:
            case Keys.OemMinus:
            case Keys.OemOpenBrackets: SetGain(Plan.Gain - 3); break;
            case Keys.Add:
            case Keys.Oemplus:
            case Keys.OemCloseBrackets: SetGain(Plan.Gain + 3); break;
            case Keys.Oemcomma:
            case Keys.OemPeriod:
                if (!listening) StopSound();
                Plan = Plan with { Speed = Math.Clamp(Plan.Speed * (key == Keys.Oemcomma ? .5 : 2), .5, 2) };
                break;
            case Keys.Left: Freeze(); Pan(-.12, 0); break;
            case Keys.Right: Freeze(); Pan(.12, 0); break;
            case Keys.Up: Pan(0, .12); break;
            case Keys.Down: Pan(0, -.12); break;
            case Keys.Delete: Selection = null; pinnedHz = 0; break;
            case Keys.D0: Fit(); break;
            case Keys.Z: ZoomSelection(); break;
        }
    }

    private void SetGain(double db)
    {
        Plan = Plan with { Gain = Math.Clamp(db, -60, 60) };
        if (sweepFile == null) displayGains.Remember(measuring ? ListenSource.Sweep : input, Plan.Gain);
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        readingFile?.Cancel();
        ClearInference();
        BeforeEdit();
        audio.Dispose();
        generator.Dispose();
        ResetPlot();
    }
}
