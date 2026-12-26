using System.Diagnostics;
using NAudio.Wave;

namespace T80.Acoustics;

internal sealed partial class StudioView : MistDisplay
{
    private StudioScene? scene;
    private Task<StudioScene>? opening;
    private Task<StudioTake>? sampling;
    private Task<StudioVolume>? samplingCloud;
    private Task<double>? pressureProbe;
    private CancellationTokenSource? probeJob;
    private string? pressureText;
    private CancellationTokenSource audioJob = new(), displayJob = new();
    private StudioVolume? volume;
    private PlanarOutline? outline;
    private StudioGl? gl;
    private bool software, moved, focused=true, playing, disposed, draggingTime;
    private Rectangle graphs, section;
    private Capsules placement;
    private bool draggingMic, probe;
    private double traceReference, sourceLevel;
    private string message = "";
    private int frame, resolution=96, edgeResolution=32, gain;
    private int Resolution => scene?.Field.PointSampling==true ? edgeResolution : resolution;
    private double speed = .01;
    private float yaw=StudioCamera.InitialYaw, pitch=StudioCamera.InitialPitch;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private WasapiOut? output;
    private RawSourceWaveStream? monitor;
    internal StudioTake? Take { get; private set; }
    internal StudioVolume? Cloud => volume;
    internal bool Software => software;
    internal string Status => message;
    internal override bool IsDisposed => disposed;
    internal override bool Animating => focused && !disposed &&
        (opening != null || sampling != null || samplingCloud != null || pressureProbe != null || playing || output != null);
    internal StudioView(StudioRecipe recipe) : base(recipe.Lisp) => opening = Task.Run(() => StudioScene.Read(recipe.Initial));

    internal override void SetFocus(bool active)
    {
        focused = active;
        clock.Restart();
        if (!active)
        {
            StopMonitor();
            gl?.Dispose();
            gl = null;
        }
    }

    private static Capsules Offset(Capsules pair) => pair with { Center=pair.Center+new Metres(.05,0,0) };
    private Capsules Pair => moved ? Offset(placement) : placement;
    internal Capsules Microphone => Pair;
    internal double TraceScale => traceReference;
    internal override void BeforeEdit() => StopMonitor();

    internal override void ApplySource(string source, string value)
    {
        if (disposed) throw new IOException("Mist block closed");
        var parsed = StudioScene.Read(value);
        Source = source;
        Load(parsed);
    }

    private void Load(StudioScene s)
    {
        opening = null;
        scene = s;
        placement = s.Mic;
        outline = s.Field.World is { } world ? new PlanarOutline(world.Faces.Select(f => f.Vertices),
            s.Field.Curves?.Surfaces.Select(c=>c.Shape)) : null;
        traceReference = sourceLevel = s.Field.Sources.Max(r => r.Drive.Data.Max(Math.Abs));
        moved = false;
        playing = s.Sweep && !s.Field.PointSampling;
        if (s.Sweep) speed = s.Field.World == null ? .0025 : .015;
        message = "";
        Recompute(s.Field.Curves!=null ? (int)Math.Round(s.Field.Rate*.0158) :
            s.Field.PointSampling ? 710 : s.Sweep ? 0 : (int)Math.Round(s.Field.Rate*.014));
    }

    private void Recompute(int at)
    {
        volume = lastVolume = null;
        Capture();
        Seek(at);
    }

    private void ClearProbe()
    {
        probeJob?.Cancel();
        probeJob?.Dispose();
        probeJob=null;
        pressureProbe=null;
        pressureText=null;
        probeCache=null;
    }

    private void Capture()
    {
        StopMonitor();
        ClearProbe();
        var pair = Pair;
        var s = scene!;
        audioJob.Cancel();
        audioJob.Dispose();
        audioJob = new();
        var token = audioJob.Token;
        Take = null;
        sampling = Task.Run(()=>s.Capture(pair,token),token);
    }

    private void Seek(int n)
    {
        var s = scene!;
        frame = Math.Clamp(n,0,s.Field.Length-1);
        displayJob.Cancel();
        displayJob.Dispose();
        displayJob = new();
        var token = displayJob.Token;
        int target = frame, size = Resolution;
        double height=Pair.Center.Z;
        bool buffer=playing && s.Sweep;
        samplingCloud = Task.Run(()=>StudioVolume.Sample(s.Field,target,height,size,token,buffer),token);
    }

    // Display time advances only when the last requested field is complete.
    // The sample clock used for recording is fixed when the WAV is opened.
    internal void Update()
    {
        if (disposed) return;
        try
        {
            if (opening is { IsCompleted:true } read)
            {
                opening = null;
                Load(read.GetAwaiter().GetResult());
            }
            if (sampling is { IsCompleted:true } response)
            {
                sampling = null;
                Take = response.GetAwaiter().GetResult();
                // Keep the same pressure scale on the way back through a null.
                // Grow it only when a new position exceeds the current range.
                double peak = Take.Peak;
                if (peak > traceReference)
                {
                    double step = Math.Pow(10, Math.Floor(Math.Log10(peak)));
                    traceReference = Math.Ceiling(peak/step)*step;
                }
            }
            if (samplingCloud is { IsCompleted:true } render)
            {
                samplingCloud = null;
                volume = render.GetAwaiter().GetResult();
                ClearProbe();
                clock.Restart();
            }
            if (pressureProbe is { IsCompleted:true } reading)
            {
                pressureProbe=null;
                try { pressureText=FormattableString.Invariant($" P {reading.GetAwaiter().GetResult():G4} Pa"); }
                catch (Exception e) { pressureText=" "+e.GetBaseException().Message; }
            }
            if (output?.PlaybackState == PlaybackState.Stopped) StopMonitor();
            if (focused && playing && Take != null && samplingCloud == null && scene is { } s && clock.Elapsed.TotalMilliseconds >= 1000d/60)
            {
                if (frame == s.Field.Length-1) playing=false;
                else Seek(frame+Math.Max(1,(int)Math.Round(s.Field.Rate*speed/60)));
            }
        }
        catch (Exception e)
        {
            playing = false;
            message = e.GetBaseException().Message;
        }
    }

    private void StopMonitor()
    {
        output?.Dispose();
        output = null;
        monitor?.Dispose();
        monitor = null;
    }

    // Audition is opt-in. The same scalar is used on both ears. No scaling
    // occurs in the archive or when reading numeric pressure.
    private void Listen()
    {
        if (output != null) { StopMonitor(); return; }
        if (Take == null || scene == null) return;
        var f = scene.Field;
        var pcm = new byte[8*f.Length];
        double gain = .1/Math.Max(1,Take.Peak);
        for (int i=0; i<f.Length; i++)
        {
            BitConverter.TryWriteBytes(pcm.AsSpan(i*8),(float)(Take.Left[i]*gain));
            BitConverter.TryWriteBytes(pcm.AsSpan(i*8+4),(float)(Take.Right[i]*gain));
        }
        try
        {
            monitor = new(new MemoryStream(pcm),WaveFormat.CreateIeeeFloatWaveFormat(f.Rate,2));
            output = new WasapiOut();
            output.Init(monitor);
            output.Play();
        }
        catch (Exception e) { StopMonitor(); message = e.Message; }
    }

    internal string Save(string directory)
    {
        if (Take == null || scene == null) throw new IOException("Stereo buffer pending");
        Directory.CreateDirectory(directory);
        string file = $"MIST-{DateTime.Now:yyyyMMdd-HHmmss-fff}{(moved?"-X50":"")}.wav";
        StudioAudio.Save(Path.Combine(directory,file),scene.Field.Rate,Take.Left,Take.Right);
        return file;
    }

    internal override void Key(Keys key)
    {
        if (disposed || scene == null) return;
        message = "";
        try
        {
            if (outline!=null && Nudge(key)) return;
            switch (key)
            {
                case Keys.E when outline!=null:
                    // A seek may still be pending. Compare the field on screen
                    // at the very same instant, keeping the operator's placement.
                    scene=scene with {Field=scene.Field.WithDiffraction(!scene.Field.Diffracting)};
                    playing=false;
                    Recompute(volume?.Frame??frame);
                    break;
                case Keys.M:
                    if (!moved) scene.Field.Check(Offset(placement));
                    moved=!moved;
                    Capture(); break;
                case Keys.R:
                    message = Save(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "ROOM V2 Recordings")); break;
                case Keys.I: probe=!probe; if (!probe) ClearProbe(); break;
                case Keys.F:
                    traceReference = sourceLevel;
                    Place(scene.Mic,reset:true);
                    break;
                case Keys.P: Listen(); break;
                case Keys.Space:
                    playing=!playing;
                    if (playing && frame == scene.Field.Length-1) Seek(0);
                    clock.Restart();
                    break;
                case Keys.Left: case Keys.Right: case Keys.Home: case Keys.End:
                    playing=false;
                    Seek(key switch { Keys.Home=>0, Keys.End=>scene.Field.Length-1, Keys.Left=>frame-1, _=>frame+1 });
                    break;
                case Keys.Oemcomma: case Keys.OemPeriod:
                    speed = Math.Clamp(speed*(key==Keys.Oemcomma?.5:2),.00015625,128);
                    break;
                case Keys.OemOpenBrackets: case Keys.OemCloseBrackets:
                    gain = Math.Clamp(gain+(key==Keys.OemOpenBrackets?-3:3),-48,48); break;
                case Keys.G: gain=0; break;
                case Keys.D:
                    if (scene.Field.PointSampling)
                        edgeResolution=edgeResolution switch {32=>48,48=>96,96=>144,_=>32};
                    else resolution=resolution switch {96=>144,144=>48,_=>96};
                    Seek(frame);
                    break;
                case Keys.D0: yaw=StudioCamera.InitialYaw; pitch=StudioCamera.InitialPitch; Navigation.Reset(); break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { message=e.Message; }
    }

    private void Place(Capsules pair, bool reset=false)
    {
        if (scene==null) return;
        try { scene.Field.Check(pair); }
        catch (IOException e) { message=e.Message; return; }
        message="";
        if (!reset && pair==placement && !moved) return;
        bool changeSection=Pair.Center.Z!=pair.Center.Z;
        placement=pair;
        moved=false;
        Capture();
        if (changeSection)
        {
            // A slice belongs to one height. Do not draw the previous slice
            // under the new microphone while the display worker catches up.
            volume=null;
            Seek(frame);
        }
    }

    private bool Nudge(Keys key)
    {
        var delta=key switch
        {
            Keys.H=>new Metres(-1,0,0), Keys.L=>new Metres(1,0,0),
            Keys.J=>new Metres(0,-1,0), Keys.K=>new Metres(0,1,0),
            Keys.Add or Keys.Oemplus=>new Metres(0,0,1),
            Keys.Subtract or Keys.OemMinus=>new Metres(0,0,-1),
            Keys.Up=>new Metres(0,0,50), Keys.Down=>new Metres(0,0,-50),
            Keys.PageUp=>new Metres(0,0,500), Keys.PageDown=>new Metres(0,0,-500),
            _=>default
        };
        if (delta==default) return false;
        Place(Pair with { Center=Pair.Center+delta*.001 });
        return true;
    }

    internal void MovePair(double x, double y) =>
        Place(Pair with { Center=new Metres(x,y,Pair.Center.Z) });

    internal double OffsetMm => (Pair.Center.X-scene!.Field.Box.X*.5)*1000;

    private void Locate(Point point,bool rotate)
    {
        if (scene==null || section.IsEmpty) return;
        var b=scene.Field.Box;
        var c=new Metres(b.X*(point.X-section.Left+.5)/section.Width,
            b.Y*(section.Bottom-point.Y-.5)/section.Height,placement.Center.Z);
        if (rotate) Place(Pair with { Axis=c-Pair.Center });
        else MovePair(c.X,c.Y);
    }

    internal override void Wheel(Point point, double steps)
    {
        if (section.Contains(point)) Place(Pair with {Spacing=Math.Max(0,Pair.Spacing+.01*steps)});
        else Navigation.Zoom(steps);
    }
    private void Scrub(Point point)
    {
        if (scene == null) return;
        playing=false;
        Seek((int)Math.Round((scene.Field.Length-1)*(double)(point.X-graphs.X)/Math.Max(1,graphs.Width-1)));
    }
    internal override void Press(Point point,bool twice,bool right=false)
    {
        draggingTime=graphs.Contains(point);
        draggingMic=section.Contains(point);
        if (draggingMic)
        {
            if (twice) Key(Keys.F);
            else Locate(point,right);
            return;
        }
        if (draggingTime) Scrub(point);
        else if (twice) Key(Keys.D0);
    }
    internal override void Drag(Point point,Point last,bool right)
    {
        if (draggingMic) Locate(point,right);
        else if (draggingTime) Scrub(point);
        else if (right) Navigation.Pan(point.X-last.X,point.Y-last.Y);
        else
        {
            yaw += (point.X-last.X)*.008f;
            pitch=Math.Clamp(pitch+(point.Y-last.Y)*.008f,-1.57f,1.57f);
        }
    }
    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SetFocus(false);
        ClearProbe();
        audioJob.Cancel();
        displayJob.Cancel();
        audioJob.Dispose();
        displayJob.Dispose();
        volume = null; Take = null; scene = null; outline = null;
        lastVolume = null;
        pixels = [];
    }
}
