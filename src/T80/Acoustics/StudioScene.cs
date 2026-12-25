using System.Globalization;

namespace T80.Acoustics;

internal sealed record StudioRecipe(string? Path, int Start, int Gain)
{
    // Only the embedded demo may be evaluated on launch. F6 opens this
    // exact source, and F5 sends it through the same "mist" operation.
    private string? Program { get; init; }
    private string? Result { get; init; }
    internal bool NeedsLisp => Program != null && Result == null;
    internal StudioRecipe WithInitial(string value) => NeedsLisp
        ? this with { Result = value } : throw new InvalidOperationException("Unexpected MIST program result");
    internal static StudioRecipe Geometry
    {
        get
        {
            using var stream = typeof(StudioRecipe).Assembly.GetManifestResourceStream("mist-geometry.lisp")
                ?? throw new IOException("Missing geometry program");
            using var reader = new StreamReader(stream);
            return new StudioRecipe(null,0,1) { Program = reader.ReadToEnd() };
        }
    }

    internal static readonly StudioRecipe Pulse = new(null,0,1);
    private const string PulseScene = """
        BOX 6000 4400 2600 20
        MIC 3050 2700 1300 1 0 0 180
        PULSE 1500 1100 1250 0 1 120
        """;

    internal string Lisp => Program ?? (Path==null ? $"\"{PulseScene}\"" : $$"""
        (let ((wav "{{Path.Replace('\\','/')}}")
              (start {{Start}})
              (gain {{Gain}}))
          (format nil "BOX 6000 4400 2600 100~%MIC 3000 2700 1300 1 0 0 180~%~
                       POINT 1500 1100 1250 0 ~D ~D 0 1 ~A~%~
                       POINT 4500 1100 1250 0 ~D ~D 0 1 ~A"
                  gain start wav (- gain) start wav))
        """);

    // Opening a WAV must never execute a program from the file or path.
    internal string Initial => Program != null ? Result ?? throw new IOException("MIST program pending") :
        Path==null ? PulseScene : FormattableString.Invariant($"""
        BOX 6000 4400 2600 100
        MIC 3000 2700 1300 1 0 0 180
        POINT 1500 1100 1250 0 {Gain} {Start} 0 1 {Path}
        POINT 4500 1100 1250 0 {-Gain} {Start} 0 1 {Path}
        """);
}

internal sealed record StudioScene(StudioField Field, Capsules Mic, bool Sweep=false)
{
    // One Hann-windowed cycle models the time derivative of a compact
    // volume-flow pulse. Pair opposite samples to leave no net flow.
    private static StudioSignal PulseDrive(int intervals, double gain)
    {
        if (intervals is < 6 or > 24000)
            throw new IOException("Pulse duration must be 6-24000 samples");
        var drive = new double[intervals+1];
        for (int i=1; 2*i<intervals; i++)
        {
            double a = Math.PI*i/intervals;
            double s = Math.Sin(a);
            double value = gain * 8/(3*Math.Sqrt(3)) * s*s*Math.Sin(2*a);
            drive[i] = value;
            drive[intervals-i] = -value;
        }
        return new(drive);
    }

    internal StudioTake Capture(Capsules pair, CancellationToken token = default) =>
        Field.Compile(pair,token).Render(Field.Sources.Select(s => s.Drive).ToArray());

    internal static StudioScene Read(string text)
    {
        static double Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture,
             out double x) && double.IsFinite(x) && Math.Abs(x) <= 1e9 ? x : throw new IOException("Invalid MIST number");
        static int Index(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : throw new IOException("Expected a nonnegative frame or channel");
        static Metres Point(string[] p, int i=1) => new(Number(p[i])/1000,Number(p[i+1])/1000,Number(p[i+2])/1000);
        static string[] Words(string line) => line.Split([' ', '\t'], 10, StringSplitOptions.RemoveEmptyEntries);

        var rows = text.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rows.Length < 3 || Words(rows[0]) is not ["BOX" or "VIEW",_,_,_,_] box || Words(rows[1]) is not ["MIC",_,_,_,_,_,_,_] mic)
            throw new IOException("Expected BOX or VIEW, MIC and one or more POINT or PULSE lines");
        // An empty VIEW is free space. Only BOX contributes implicit walls.
        List<PlaneFace>? faces = box[0] == "VIEW" ? [] : null;
        var size = Point(box);
        var pair = new Capsules(Point(mic), new(Number(mic[4]), Number(mic[5]), Number(mic[6])), Number(mic[7])/1000);
        double ms = Number(box[4]);
        if (ms < 1 || ms > 500 || Math.Min(size.X,Math.Min(size.Y,size.Z)) < .2 ||
            Math.Max(size.X,Math.Max(size.Y,size.Z)) > 100)
            throw new IOException("Use 1-500 ms and chamber sides of 200-100000 mm");
        // Upper bound on possible image cells before any volume allocation.
        double Cells(double l) => 3 + 2*Math.Floor(ms*.001*StudioField.C/l);
        if (faces == null && Cells(size.X)*Cells(size.Y)*Cells(size.Z)*(rows.Length-2) > 4000000)
            throw new IOException("Image budget exceeded. Reduce BOX duration");
        var sources = new List<Radiator>();
        bool sweep = false;
        bool? diffraction = null;
        int rate = 0, count = 0;
        foreach (string row in rows.Skip(2))
        {
            var p = Words(row);
            if (p[0]=="DIFFRACTION")
            {
                if (faces==null || diffraction!=null || p is not [_, "0" or "1"])
                    throw new IOException("Use one DIFFRACTION 0 or 1 line with VIEW");
                diffraction=p[1]=="1";
                continue;
            }
            if (p[0]=="FACE")
            {
                if (faces == null) throw new IOException("Use VIEW instead of BOX with FACE");
                if (faces.Count >= 256) throw new IOException("VIEW accepts up to 256 faces");
                var xyz = row.Split([' ', '\t'], 3*256+2, StringSplitOptions.RemoveEmptyEntries);
                if (xyz.Length < 10 || (xyz.Length-1)%3 != 0)
                    throw new IOException($"FACE {faces.Count+1} needs 3-256 vertices as x y z triples in mm");
                try
                {
                    var vertices = new Metres[(xyz.Length-1)/3];
                    for (int i=0; i<vertices.Length; i++) vertices[i] = Point(xyz,1+3*i);
                    faces.Add(new PlaneFace(vertices));
                }
                catch (IOException e) { throw new IOException($"FACE {faces.Count+1}: {e.Message}",e); }
                continue;
            }
            if (faces != null && sources.Count >= 64) throw new IOException("VIEW accepts up to 64 sources");
            if (p is ["PULSE",_,_,_,_,_,_])
            {
                if (rate!=0 && rate!=48000) throw new IOException("PULSE requires a 48 kHz scene");
                rate = 48000;
                count = (int)Math.Round(rate*ms/1000);
                sweep = true;
                sources.Add(new(Point(p),Number(p[4])*1e-6,PulseDrive(Index(p[6]),Number(p[5]))));
                continue;
            }
            if (p is not ["POINT",_,_,_,_,_,_,_,_,_])
                throw new IOException("Expected POINT x y z delay-us gain start channel FIR path");
            double gain = Number(p[5]);
            int start = Index(p[6]), channel = Index(p[7]);
            var fir = p[8].Split(',').Select(Number).ToArray();
            if (fir.Length > 8192 || channel > 1 || !Path.IsPathFullyQualified(p[9]) || p[9].Any(char.IsControl) ||
                !p[9].EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Expected a WAV path, channel 0 or 1 and at most 8192 FIR taps");
            (double[] data, int hz) wav;
            try { wav = StudioAudio.Read(p[9],channel); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or InvalidDataException
                    or UnauthorizedAccessException or OverflowException) { throw new IOException(e.Message,e); }
            if (wav.hz < 8000 || wav.hz > 192000 || rate != 0 && rate != wav.hz)
                throw new IOException("Use one common WAV rate between 8 and 192 kHz");
            rate = wav.hz;
            count = (int)Math.Round(rate*ms/1000);
            if (start >= wav.data.Length) throw new IOException("Start frame beyond WAV");
            var input = wav.data.AsSpan(start,Math.Min(count,wav.data.Length-start)).ToArray();
            var data = StudioAudio.Convolve(input,fir,count);
            for (int i=0; i<data.Length; i++)
            {
                data[i] *= gain;
                if (!(Math.Abs(data[i]) <= 1e12)) throw new IOException("Excessive source amplitude");
            }
            sources.Add(new(Point(p),Number(p[4])*1e-6,new(data)));
        }
        if (sources.Count == 0) throw new IOException("Expected at least one POINT or PULSE");
        var field = faces == null ? new StudioField(size,rate,count,sources.ToArray())
            : new StudioField(size,rate,count,sources.ToArray(),faces.ToArray());
        if (diffraction==true) field=field.WithDiffraction(true);
        field.Check(pair);
        return new(field,pair,sweep);
    }
}
