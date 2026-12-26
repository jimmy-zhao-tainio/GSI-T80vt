using System.Globalization;

namespace T80.Acoustics;

internal sealed record StudioRecipe(string? Path, int Start, int Gain)
{
    // Embedded demos and explicit -Scene requests retain one source
    // snapshot for both initial evaluation and subsequent F6/F5 edits.
    private string? Program { get; init; }
    private string? Result { get; init; }
    internal bool NeedsLisp => Program != null && Result == null;
    internal StudioRecipe WithInitial(string value) => NeedsLisp
        ? this with { Result = value } : throw new InvalidOperationException("Unexpected MIST program result");
    internal static StudioRecipe Script(string source) => new(null,0,1) { Program=source };
    internal static StudioRecipe Geometry => Embedded("mist-geometry.lisp");
    internal static StudioRecipe Vault => Embedded("mist-vault.lisp");
    internal static StudioRecipe Materials => Embedded("mist-materials.lisp");

    private static StudioRecipe Embedded(string name)
    {
        using var stream=typeof(StudioRecipe).Assembly.GetManifestResourceStream(name)
            ?? throw new IOException("Missing MIST program: "+name);
        using var reader=new StreamReader(stream);
        return Script(reader.ReadToEnd());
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

    internal static StudioScene Read(string text, int? responseRate=null)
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
        if (responseRate is < 8000 or > 192000) throw new IOException("Use a clock from 8000 to 192000 Hz");
        int limit=responseRate==null ? 500 : 3000;
        if (ms < 1 || ms > limit || Math.Min(size.X,Math.Min(size.Y,size.Z)) < .2 ||
            Math.Max(size.X,Math.Max(size.Y,size.Z)) > 100)
            throw new IOException($"Use 1-{limit} ms and chamber sides of 200-100000 mm");
        // Upper bound on possible image cells before any volume allocation.
        double Cells(double l) => 3 + 2*Math.Floor(ms*.001*StudioField.C/l);
        int sourceCount=rows.Skip(2).Count(line=>Words(line)[0] is "PULSE" or "POINT" or "SOURCE");
        if (faces == null && Cells(size.X)*Cells(size.Y)*Cells(size.Z)*sourceCount >
            (responseRate==null?4_000_000:200_000_000))
            throw new IOException("Image budget exceeded. Reduce BOX duration");
        var sources = new List<Radiator>();
        bool sweep = false, hasWave = false;
        bool? diffraction = null;
        int rate = responseRate??0, count = (int)Math.Round(rate*ms/1000);
        var laws=new List<List<StudioMaterial.Row>>();
        var curved=new List<(CurvedPatch Patch,List<StudioMaterial.Row> Rows)>();
        List<StudioMaterial.Row>? table=null;
        double decay=0,pitch=0;
        int pulseIntervals=int.MaxValue;
        foreach (string row in rows.Skip(2))
        {
            var p = Words(row);
            if (p[0]=="REFLECT")
            {
                if (table==null) throw new IOException("REFLECT rows must follow a FACE, CAP or VAULT");
                var parts=row.Split([' ', '\t'], 259, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is <3 or >258) throw new IOException("Expected REFLECT cosine and 1-256 taps");
                if (table.Count>=65) throw new IOException("At most 65 rows per face");
                table.Add(new(Number(parts[1]),parts.Skip(2).Select(Number).ToArray()));
                continue;
            }
            table=null;
            if (p[0]=="PITCH")
            {
                if (pitch!=0 || p.Length!=2 || (pitch=Number(p[1])/1000) is <.00001 or >.1)
                    throw new IOException("Use one PITCH from 0.01 to 100 mm");
                continue;
            }
            if (p[0] is "CAP" or "VAULT")
            {
                bool vault=p[0]=="VAULT";
                var a=row.Split([' ', '\t'],14,StringSplitOptions.RemoveEmptyEntries);
                if (faces==null || curved.Count>=64 || a.Length!=(vault?13:12))
                    throw new IOException("Use VIEW and up to 64 CAP or VAULT rows with centre, crown, axis, radius, half-angle and vault length");
                Metres Direction(int i)=>new(Number(a[i]),Number(a[i+1]),Number(a[i+2]));
                double length=vault ? Number(a[12])/1000 : 0;
                if (vault && length<=0) throw new IOException("Expected positive VAULT length");
                var patch=new CurvedPatch(Point(a),Direction(4),Direction(7),Number(a[10])/1000,
                                          Number(a[11])*Math.PI/180,length);
                curved.Add((patch,table=[]));
                continue;
            }
            if (p[0]=="T60")
            {
                double seconds=p.Length==2 ? Number(p[1]) : 0;
                if (decay!=0 || seconds<=0 || !double.IsFinite(Math.Log(1000)/seconds))
                    throw new IOException("Use one positive distributed T60 in seconds");
                decay=Math.Log(1000)/seconds;
                continue;
            }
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
                    laws.Add(table=[]);
                    faces.Add(new PlaneFace(vertices));
                }
                catch (IOException e) { throw new IOException($"FACE {faces.Count+1}: {e.Message}",e); }
                continue;
            }
            if (faces != null && sources.Count >= 64) throw new IOException("VIEW accepts up to 64 sources");
            if (responseRate!=null)
            {
                if (p is not ["SOURCE",_,_,_,_]) throw new IOException("Expected SOURCE x y z delay-us");
                if (sources.Count>=64 || (long)count*(sources.Count+1)>8388608)
                    throw new IOException("Too many sources or impulse response frames");
                sources.Add(new(Point(p),Number(p[4])*1e-6,new StudioSignal([1])));
                continue;
            }
            if (p is ["PULSE",_,_,_,_,_,_])
            {
                if (rate!=0 && rate!=48000) throw new IOException("PULSE requires a 48 kHz scene");
                rate = 48000;
                count = (int)Math.Round(rate*ms/1000);
                sweep = true;
                pulseIntervals=Math.Min(pulseIntervals,Index(p[6]));
                sources.Add(new(Point(p),Number(p[4])*1e-6,PulseDrive(Index(p[6]),Number(p[5]))));
                continue;
            }
            if (p is not ["POINT",_,_,_,_,_,_,_,_,_])
                throw new IOException("Expected POINT x y z delay-us gain start channel FIR path");
            hasWave = true;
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
        if (ms>500 && (curved.Count!=0 || diffraction==true))
            throw new IOException("Curved surfaces and diffraction support up to 500 ms");
        if (sources.Count == 0) throw new IOException("Expected at least one POINT or PULSE");
        static StudioMaterial? Law(List<StudioMaterial.Row> entries)=>entries.Count==0 ? null : new(entries.ToArray());
        var materials=laws.Any(l=>l.Count>0) ? laws.Select(Law).ToArray() : null;
        if (pitch!=0 && curved.Count==0) throw new IOException("PITCH requires a CAP or VAULT");
        if (pitch==0) pitch=sweep && !hasWave
            ? Math.Min(.036,pulseIntervals*StudioField.C/(24*rate)) : StudioField.C/(4*rate);
        var surfaces=curved.Select(c=>new CurvedSurface(c.Patch,Law(c.Rows))).ToArray();
        var field = faces == null ? new StudioField(size,rate,count,sources.ToArray()) { Decay=decay }
            : new StudioField(size,rate,count,sources.ToArray(),faces.ToArray(),surfaces,pitch) { Materials=materials, Decay=decay };
        if (diffraction==true) field=field.WithDiffraction(true);
        field.Check(pair);
        return new(field,pair,sweep);
    }
}
