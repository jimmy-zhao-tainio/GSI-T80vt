namespace T80.Acoustics;

// A frozen source-to-capsule transfer. No display, beam tree, drive audio
// or recording duration survives here. The drive can be changed at will.
internal sealed class StudioRecording
{
    internal readonly record struct Drive(string? File,int Channel,double Gain);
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
            ()=>Compile(field,scene.Mic,token),out Reused);
    }

    // Only six exact, complete rectangles qualify. No bounding-box inference:
    // a cutout, extra face or bevel must return to the visibility solver.
    internal static int[]? BoxFaces(StudioField f)
    {
        if (f.Curves!=null || f.Diffracting || f.World?.Faces is not {Length:6} faces) return null;
        var walls=new int[6];
        Array.Fill(walls,-1);
        for(int i=0;i<faces.Length;i++)
        {
            if (faces[i].Vertices.Length!=4) return null;
            int mask=0;
            foreach(var p in faces[i].Vertices)
            {
                if ((p.X!=0 && p.X!=f.Box.X) || (p.Y!=0 && p.Y!=f.Box.Y) || (p.Z!=0 && p.Z!=f.Box.Z))
                    return null;
                int corner=(p.X>0?1:0)+(p.Y>0?2:0)+(p.Z>0?4:0);
                mask|=1<<corner;
            }
            // Corner bitsets for -X,+X, -Y,+Y, -Z,+Z.
            int slot=mask switch { 0x55=>0,0xaa=>1,0x33=>2,0xcc=>3,0x0f=>4,0xf0=>5,_=>-1 };
            if (slot<0 || walls[slot]>=0) return null;
            walls[slot]=i;
        }
        return walls;
    }

    private static StudioTake[] Compile(StudioField f,Capsules mic,CancellationToken token)
    {
        if (BoxFaces(f) is not { } walls)
        {
            if (f.World==null || f.Curves!=null || f.Diffracting) return f.Compile(mic,token).Kernels;
            var search=AxialPaths.Create(f);
            var left=At(mic.Left);
            var right=mic.Left==mic.Right?null:At(mic.Right);
            return left.Select((h,i)=>new StudioTake(h,right==null?(double[])h.Clone():right[i])).ToArray();

            double[][] At(Metres receiver)
            {
                var keys=search?.Search(receiver,token);
                return f.Sources.Select((source,i)=>KernelAt(source,receiver,keys?[i])).ToArray();
            }

            double[] KernelAt(Radiator source,Metres receiver,HashSet<string>? keys)
            {
                var h=new double[f.Length];
                var paths=keys!=null ? search!.Fold(keys,source,receiver,f.Duration,token)
                    : f.World.ReceiverPaths(source,receiver,f.Duration,f.Materials,token);
                foreach(var path in paths)
                {
                    double distance=(receiver-path.Image).Length;
                    double delay=(source.Delay+distance/StudioField.C)*f.Rate;
                    double strength=f.Spreading(distance);
                    if (f.Materials==null) StudioField.Deposit(h,delay,strength);
                    else StudioMaterial.Deposit(h,delay,strength,f.Materials,path.Hits);
                }
                return h;
            }
        }
        double Cells(double width)=>3+2*Math.Floor(f.Duration*StudioField.C/width);
        if (Cells(f.Box.X)*Cells(f.Box.Y)*Cells(f.Box.Z)*f.Sources.Length>200_000_000)
            throw new IOException("Image budget exceeded. Reduce response duration");
        var box=new StudioField(f.Box,f.Rate,f.Length,f.Sources) {Decay=f.Decay};
        if (f.Materials==null) return box.Compile(mic,token).Kernels;

        // Unfolded cell indices give the number of plane crossings on each
        // axis. From the receiver, the near/far faces alternate. Within an
        // axis the absolute direction cosine is invariant. Scalar LTI filters
        // commute, so their product needs no sorting by arrival at the wall.
        var powers=new StudioMaterial.Powers();
        double[] Kernel(Radiator source, Metres receiver)
        {
            var h=new double[f.Length];
            foreach(var image in box.Images(source,f.Duration))
            {
                token.ThrowIfCancellationRequested();
                var ray=image-receiver;
                double r=ray.Length, delay=(source.Delay+r/StudioField.C)*f.Rate;
                if (delay>=f.Length) continue;
                int x=(int)Math.Floor(image.X/f.Box.X), y=(int)Math.Floor(image.Y/f.Box.Y),
                    z=(int)Math.Floor(image.Z/f.Box.Z);
                var hits=new SurfaceHit[Math.Abs(x)+Math.Abs(y)+Math.Abs(z)];
                int n=0;
                void Axis(int axis,int cell,double d)
                {
                    double mu=Math.Min(1,Math.Abs(d)/r);
                    int side=cell>0?1:0;
                    for(int offset=0;offset<2;offset++)
                    {
                        int count=(Math.Abs(cell)+1-offset)/2;
                        hits.AsSpan(n,count).Fill(new(walls[axis+(side^offset)],mu));
                        n+=count;
                    }
                }
                Axis(0,x,ray.X); Axis(2,y,ray.Y); Axis(4,z,ray.Z);
                StudioMaterial.Deposit(h,delay,f.Spreading(r),f.Materials,hits,powers);
            }
            return h;
        }
        return f.Sources.Select(s=>new StudioTake(Kernel(s,mic.Left),Kernel(s,mic.Right))).ToArray();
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
        w.Write(f.Diffracting);
        Point(f.Box);
        Point(scene.Mic.Left);
        Point(scene.Mic.Right);
        w.Write(f.Sources.Length);
        foreach (var s in f.Sources) { Point(s.Position); w.Write(s.Delay); }
        w.Write(f.World?.Faces.Length??-1);
        if (f.World is { } world)
            for(int i=0;i<world.Faces.Length;i++)
            {
                var vertices=world.Faces[i].Vertices;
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
        // Preserve the exact identity of earlier, purely planar banks.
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
            (double[] samples,int rate)=d.File==null ? (new double[]{1},Rate) : StudioAudio.Read(d.File,d.Channel);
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
