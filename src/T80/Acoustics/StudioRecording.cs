namespace T80.Acoustics;

// A frozen source-to-capsule transfer. No display, beam tree, drive audio
// or recording duration survives here. The drive can be changed at will.
internal sealed class StudioRecording
{
    internal readonly record struct Drive(string? File,int Channel,double Gain,double[]? Wave=null);
    internal readonly string Key;
    internal readonly int Rate, Frames;
    internal readonly bool Reused;
    internal readonly StudioTake[] Impulses;

    internal StudioRecording(StudioScene scene,string? directory,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var field=scene.Field;
        field.Check(scene.Mic);
        Rate=field.Rate;
        Frames=field.Length;
        var spec=Specification(scene);
        Key=StudioCache.Key(spec);
        Impulses=StudioCache.Resolve(directory,spec,field.Sources.Length,Frames,
            ()=>field.Compile(scene.Mic,token).Kernels,out Reused);
    }

    // Hash the resolved numerical experiment. Preserve face order (it owns
    // seams) and source order (it addresses inputs), never Lisp names or paths.
    internal static byte[] Specification(StudioScene scene)
    {
        var f=scene.Field;
        using var buffer=new MemoryStream();
        using var w=new BinaryWriter(buffer);
        void Point(Metres p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        w.Write(StudioField.C);
        w.Write(f.Rate);
        w.Write(f.Length);
        w.Write(f.Decay);
        // Orders 0 and 1 retain the exact one-byte encoding of the former Boolean.
        w.Write((byte)f.DiffractionOrder);
        if (f.DiffractionOrder==2) w.Write("shared-vertex-v2");
        Point(f.Box);
        Point(scene.Mic.Left);
        Point(scene.Mic.Right);
        w.Write(f.Sources.Length);
        foreach (var s in f.Sources) { Point(s.Position); w.Write(s.Delay); }
        var faces=f.World.Faces;
        w.Write(faces.Length);
        for(int i=0;i<faces.Length;i++)
        {
            var vertices=faces[i].Vertices;
            w.Write(vertices.Length);
            foreach(var p in vertices) Point(p);
            Law(f.Materials?[i]);
        }
        void Law(StudioMaterial? material)
        {
            w.Write(material?.Rows.Length??0);
            if (material==null) return;
            foreach(var row in material.Rows)
            {
                w.Write(row.Cosine);
                w.Write(row.Taps.Length);
                foreach(var tap in row.Taps) w.Write(tap);
            }
        }
        if (f.Curves is { } curves)
        {
            w.Write("Kirchhoff1");
            w.Write(curves.Pitch);
            w.Write(curves.Surfaces.Length);
            foreach (var surface in curves.Surfaces)
            {
                var p=surface.Shape;
                Point(p.Center); Point(p.Crown); Point(p.Axis);
                w.Write(p.Radius); w.Write(p.HalfAngle); w.Write(p.Length);
                Law(surface.Material);
            }
        }
        return buffer.ToArray();
    }

    internal StudioTake Record(Drive[] inputs,string output,CancellationToken token=default,int? capsule=null)
    {
        if (capsule is not (null or 0 or 1)) throw new ArgumentOutOfRangeException(nameof(capsule));
        if (inputs.Length!=Impulses.Length) throw new IOException("Supply one drive per source, in declaration order");
        if (!output.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) || File.Exists(output))
            throw new IOException("Choose a new .wav file: "+output);
        int length=0;
        var transfer=new StudioTransfer(Impulses);
        var signals=new double[inputs.Length][];
        int total=0;
        for(int i=0;i<inputs.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var d=inputs[i];
            if (!double.IsFinite(d.Gain) || d.Channel is <0 or >1 || d.File==null && d.Channel!=0)
                throw new IOException("Expected a finite drive gain and valid channel");
            if (d.Wave!=null && (d.File!=null || d.Wave.Length is <2 or >24001 ||
                d.Wave.Any(x=>!(Math.Abs(x)<=1e9))))
                throw new IOException("Expected 2-24001 finite wave samples");
            (double[] samples,int rate)=d.File!=null ? StudioAudio.Read(d.File,d.Channel) :
                (d.Wave==null ? new double[]{1} : (double[])d.Wave.Clone(),Rate);
            if (rate!=Rate) throw new IOException($"Expected {Rate} Hz, got {rate} Hz: {d.File}");
            if (samples.Length+Frames-1>1<<24 || (total+=samples.Length)>1<<25)
                throw new IOException("Exceeded 2^24 output frames or 2^25 total input frames");
            length=Math.Max(length,samples.Length+Frames-1);
            if (d.Gain!=1)
                for(int j=0;j<samples.Length;j++) samples[j]*=d.Gain;
            signals[i]=samples;
        }
        var result=transfer.Render(signals,length,token);
        token.ThrowIfCancellationRequested();
        if (capsule == null) StudioAudio.Save(output,Rate,result.Left,result.Right);
        else StudioAudio.Save(output,Rate,capsule == 0 ? result.Left : result.Right);
        return result;
    }
}
