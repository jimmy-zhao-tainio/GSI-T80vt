using System.Globalization;

namespace T80.Acoustics;

// A view receives the same frozen scene text as the ordinary pulse
// preview. Only explicit PLANES documents may use the order-two compiler.
internal sealed class PressureStudy
{
    internal readonly PressureCase[] Cases;
    internal int Index { get; set; }
    internal PressureCase Current => Cases[Index];
    internal const long Budget=192L*1024*1024;
    private const long DenseBudget=512L*1024*1024;
    private readonly object gate=new();
    private readonly List<PressureGrid> grids=[];
    private readonly long planeBytes;
    private PressurePlane? selectedDetail;

    private PressureStudy(PressureCase[] cases,int index)
    {
        Cases=cases;
        Index=index;
        if ((uint)index>=cases.Length) throw new IOException("Invalid MIST experiment index");
        // One active refinement for the whole study. Budget conservatively
        // before any sharing of nested samples or symmetric observations.
        planeBytes=cases.Sum(c=>c.Bytes)+cases.Max(c=>c.DetailBytes);
        if (planeBytes+cases.Max(c=>c.VolumeBytes)>Budget)
            throw new IOException("Observation banks exceed 192 MiB. Reduce the grid, experiment count or horizon.");
    }

    // Only the UI owns this list. Keep the sections and exact receivers
    // resident. Make room for a new volume by evicting the oldest first.
    internal PressureGrid SelectGrid()
    {
        var grid=grids.Find(g=>g.Owner==Current);
        if (grid==null)
        {
            while (grids.Count>0 && planeBytes+grids.Sum(g=>g.Bytes)+Current.VolumeBytes>Budget)
                grids.RemoveAt(0);
            grid=new(Current);
        }
        else grids.Remove(grid);
        grids.Add(grid);
        return grid;
    }

    // The UI holds at most one optional dense bank. Keep the current
    // regular volume resident for display and an immediate return.
    internal PressureGrid CreateDenseGrid(PressureGrid grid)
    {
        if (grid.Owner!=Current || grids.LastOrDefault()!=grid)
            throw new ArgumentException("Expected the active volume",nameof(grid));
        static int Larger(int n)=>(3*n+1)/2;
        int nx=Larger(grid.Nx),ny=Larger(grid.Ny),nz=Larger(grid.Nz);
        long bytes=planeBytes+Current.VolumeBytes+Current.GridBytes(nx,ny,nz);
        if (bytes>DenseBudget)
            throw new IOException("Dense volume and observation banks exceed 512 MiB.");
        while (grids.Count>1 && bytes+grids.SkipLast(1).Sum(g=>g.Bytes)>DenseBudget)
            grids.RemoveAt(0);
        return new(Current,nx,ny,nz);
    }

    // The UI replaces this slot on an axis, position or case change.
    // The worker receives a frozen reference, never this mutable slot.
    internal PressurePlane? SelectDetail(PressurePlane active)
    {
        if (active!=Current.Planes[active.Axis]) throw new ArgumentException("Expected a current section",nameof(active));
        if (Current.Detail==1)
        {
            selectedDetail=null;
            return null;
        }
        if (selectedDetail?.Coarse!=active)
            selectedDetail=new(Current,active.Axis,active.Position,active);
        return selectedDetail;
    }

    internal static PressureStudy Read(string text)
    {
        var lines=text.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        int start=0,index=0;
        if (lines.Length>0 && lines[0].StartsWith("EXPERIMENTS ",StringComparison.Ordinal))
        {
            if (!int.TryParse(lines[0].AsSpan(12),out index)) throw new IOException("Invalid MIST experiment index");
            start++;
        }
        var cases=new List<PressureCase>();
        while (start<lines.Length)
        {
            var header=lines[start++].Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
            if (header is not ["PLANES",_,_] || !int.TryParse(header[1],out int size) || size is <4 or >96 ||
                start>=lines.Length) throw new IOException("Expected PLANES size (4-96) and name");
            var tones=lines[start++].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if (tones is not ["TONES",..]) throw new IOException("Expected TONES and optional frequencies in Hz");
            var hz=tones.Skip(1).Select(value=>
                double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double f) && f>0 && f<24000
                    ? f : throw new IOException("Use positive tone frequencies below 24 kHz")).ToArray();
            int resolution=size;
            if (start<lines.Length && lines[start].StartsWith("VOLUME ",StringComparison.Ordinal) &&
                (!int.TryParse(lines[start++].AsSpan(7),out resolution) || resolution is <4 or >96))
                throw new IOException("Expected VOLUME resolution (4-96)");
            int detail=1;
            if (start<lines.Length && lines[start].StartsWith("DETAIL ",StringComparison.Ordinal) &&
                (!int.TryParse(lines[start++].AsSpan(7),out detail) || detail is not (1 or 3)))
                throw new IOException("Expected DETAIL 1 or 3");
            int end=start;
            while (end<lines.Length && !lines[end].StartsWith("PLANES ",StringComparison.Ordinal)) end++;
            var scene=StudioScene.Read(string.Join("\n",lines,start,end-start),planes:true);
            if (!scene.Sweep || scene.Field.DiffractionOrder!=2 || scene.Field.Sources.Length!=1)
                throw new IOException("PLANES requires one PULSE source and DIFFRACTION 2");
            cases.Add(new(header[2],scene,size,hz,resolution,detail));
            start=end;
        }
        return new(cases.ToArray(),index);
    }

    // One point-level worker pool per study. On a quick move or scene
    // change the previous batch leaves before the next one starts.
    internal void Compile(PressurePlane[] planes,CancellationToken token,PressureGrid? grid=null,
                          PressurePlane? detail=null,PressureGrid? dense=null)
    {
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var options=new ParallelOptions { CancellationToken=token,
                MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount-2) };
            grid?.Compile(options,preview:true);
            foreach (var plane in planes)
            {
                if (plane.Complete) continue;
                Parallel.For(0,plane.Count,options,index=>plane.Compute(index,token));
            }
            grid?.Compile(options,preview:false);
            detail?.Refine(options);
            // The regular volume is already visible. Never replace it with
            // a lower-resolution preview while building the larger bank.
            dense?.Compile(options,preview:false);
        }
    }
}

internal sealed class PressureCase
{
    internal readonly string Name;
    internal readonly StudioScene Scene;
    internal readonly int Size,Detail;
    internal readonly double[] Tones;
    internal readonly PressurePlane[] Planes;
    internal readonly double[] Extents;
    internal readonly int Nx,Ny,Nz;
    internal long Bytes => 3L*Size*Size*(32L*Scene.Field.Length+256);
    internal long DetailBytes => Detail==1 ? 0 :
        (long)Size*Size*Detail*Detail*(32L*Scene.Field.Length+320)
        +PressureCut.Bytes(Size*Detail,Scene.Field.World!.Mirrors.Length);
    internal long VolumeBytes => GridBytes(Nx,Ny,Nz);
    internal long GridBytes(int nx,int ny,int nz) => (long)nx*ny*nz*(32L*Scene.Field.Length+320);
    internal int Tone { get; private set; }
    internal double[] Drive { get; private set; }
    internal int Completed => Planes.Sum(p=>p.Completed);
    internal int Count => 3*Size*Size;
    internal int Masked => Planes.Sum(p=>p.Masked);
    internal int Silent => Planes.Sum(p=>p.Silent);
    private readonly object micGate=new();
    private PressureResponse? left,right,mid;
    internal double[]? Incident { get; private set; }

    internal PressureCase(string name,StudioScene scene,int size,double[] tones,int resolution,int detail=1)
    {
        Name=name;
        Scene=scene;
        Size=size;
        Detail=detail;
        Tones=tones;
        var field=scene.Field;
        var source=field.Sources.Single();
        if (!field.Exterior.Supports(source.Position) || !field.Exterior.Supports(scene.Mic.Left)
            || !field.Exterior.Supports(scene.Mic.Right) || !field.Exterior.Supports(scene.Mic.Center))
            throw new IOException("Keep source, capsules and midpoint outside the solid and off extended face planes");
        Drive=source.Drive.Data;
        Extents=[field.Box.X,field.Box.Y,field.Box.Z];
        double pitch=Extents.Max()/resolution;
        int N(int axis)=>Math.Max(2,(int)Math.Round(Extents[axis]/pitch));
        (Nx,Ny,Nz)=(N(0),N(1),N(2));
        Planes=[new(this,0,.5*Extents[0]),new(this,1,.5*Extents[1]),new(this,2,.5*Extents[2])];
    }

    internal bool Move(int axis,double position)
    {
        position=Math.Clamp(position,0,Extents[axis]);
        if (Math.Abs(Planes[axis].Position-position)<1e-12) return false;
        Planes[axis]=new(this,axis,position);
        return true;
    }

    internal void Excite(int index)
    {
        Tone=index;
        var field=Scene.Field;
        var pulse=field.Sources[0].Drive.Data;
        if (index==0) { Drive=pulse; return; }
        double omega=Math.Tau*Tones[index-1]/field.Rate;
        var signal=new double[field.Length];
        for(int i=0;i<signal.Length;i++) signal[i]=Math.Sin(omega*i);
        Drive=signal;
    }

    // The microphone and its exact midpoint are independent measurements.
    // They never read a pixel or use the nearest observation on a plane.
    internal StudioTake Capture(double[] drive,CancellationToken token)
    {
        lock(micGate)
        {
            var mic=Scene.Mic;
            token.ThrowIfCancellationRequested();
            left??=PressureResponse.Compile(Scene.Field,mic.Left,token);
            right??=mic.Right==mic.Left ? left : PressureResponse.Compile(Scene.Field,mic.Right,token);
            mid??=mic.Center==mic.Left ? left : PressureResponse.Compile(Scene.Field,mic.Center,token);
            Incident=mic.Spacing==0 ? mid.RenderIncident(drive,token) : null;
            return new(left.Render(drive,token),right.Render(drive,token));
        }
    }

    internal double Probe(int frame,int component) => mid!.Read(Drive,frame,component);
}

internal sealed class PressurePlane(PressureCase experiment,int axis,double position,PressurePlane? coarse=null)
{
    internal int Axis => axis;
    internal PressurePlane? Coarse => coarse;
    internal PressureCut? Cut { get; private set; }
    internal object SnapshotKey { get; }=new();
    internal int Size => coarse==null ? experiment.Size : experiment.Detail*experiment.Size;
    internal double Position => position;
    internal int Count => samples.Length;
    private static int Cells(PressureCase owner,PressurePlane? parent)
    {
        int n=owner.Size*(parent==null ? 1 : owner.Detail);
        return n*n;
    }
    private readonly PressureResponse?[] samples=new PressureResponse?[Cells(experiment,coarse)];
    private int completed,masked,silent;
    internal int Silent => Volatile.Read(ref silent);
    internal int Completed => Volatile.Read(ref completed);
    internal int Masked => Volatile.Read(ref masked);
    internal bool Complete => Completed==Count;

    private int ParentIndex(int i)
    {
        int x=i%Size,y=i/Size;
        return x%3==1 && y%3==1 ? x/3+experiment.Size*(y/3) : -1;
    }

    internal Metres Point(int index)
    {
        int parent=coarse==null ? -1 : ParentIndex(index);
        if (parent>=0) return coarse!.Point(parent);
        return Point(index,Size);
    }

    internal Metres Point(int index,int side)
    {
        double Coordinate(int i,int dim) => coarse==null
            ? (i+.5)/side*experiment.Extents[dim]
            : PressureSymmetry.Center(i,side,experiment.Extents[dim]);
        double u=Coordinate(index%side,axis==0 ? 1 : 0);
        double v=Coordinate(index/side,axis==2 ? 1 : 2);
        return axis switch { 0=>new(position,u,v),1=>new(u,position,v),_=>new(u,v,position) };
    }

    internal void Compute(int index,CancellationToken token)
    {
        if (samples[index]!=null) return;
        int parent=coarse==null ? -1 : ParentIndex(index);
        var result=parent<0 ? PressureResponse.At(experiment.Scene.Field,Point(index),token)
            : coarse!.samples[parent] ?? throw new InvalidOperationException("Coarse section pending");
        token.ThrowIfCancellationRequested();
        Publish(index,result);
    }

    private void Publish(int index,PressureResponse result)
    {
        Volatile.Write(ref samples[index],result);
        if (result==PressureResponse.Mask) Interlocked.Increment(ref masked);
        else if (result.Silent) Interlocked.Increment(ref silent);
        Interlocked.Increment(ref completed);
    }

    internal void Refine(ParallelOptions options)
    {
        if (Complete || coarse==null) return;
        var token=options.CancellationToken;
        if (!coarse.Complete) Parallel.For(0,coarse.Count,options,i=>coarse.Compute(i,token));

        if (PressureCut.Side(Size)>Size) Cut??=new(this,experiment.Scene.Field,options);

        // A singleton dimension of the volume lattice is centred. An
        // offset section cannot use those symmetry or visibility checks.
        if (position!=experiment.Extents[axis]*.5)
        {
            Parallel.For(0,Count,options,i=>Compute(i,token));
            return;
        }
        var groups=PressureSymmetry.Groups(experiment.Scene.Field,
            axis==0 ? 1 : Size,axis==1 ? 1 : Size,axis==2 ? 1 : Size,token);
        Parallel.ForEach(groups,options,group=>
        {
            int i=group[0];
            // Reflections and axis exchanges preserve the nested indices.
            // Reuse each coarse IR exactly, including its original rounding.
            if (ParentIndex(i)>=0)
            {
                foreach(int j in group) Compute(j,token);
                return;
            }
            if (samples[i]!=null) return;
            var response=PressureResponse.At(experiment.Scene.Field,Point(i),token);
            token.ThrowIfCancellationRequested();
            foreach(int j in group) Publish(j,response);
        });
    }

    // Only the display thread uses this cache. A camera move or gain change
    // can reuse the same pressure samples. A response published during this
    // scan invalidates the cache for the next redraw via Completed.
    private readonly float[] display=new float[Cells(experiment,coarse)];
    private (double[]? Drive,int Frame,int Component,int Published) previous;

    internal ReadOnlySpan<float> Snapshot(int frame,int component)
    {
        var key=(experiment.Drive,frame,component,Completed);
        if (previous!=key)
        {
            for(int i=0;i<Count;i++) display[i]=Value(i,frame,component);
            previous=key;
        }
        return display;
    }

    internal float Value(int index,int frame,int component)
    {
        var response=Volatile.Read(ref samples[index]);
        if (response==null) return float.PositiveInfinity; // pending
        if (response==PressureResponse.Mask) return float.NaN;
        return (float)response.Read(experiment.Drive,frame,component);
    }
}

// Capture all geometric and edge orders in the same traversal. The
// incident reference propagates without occlusion. The scattered field
// includes cancellation of that reference behind an opaque surface.
internal sealed class PressureResponse(double[] free,double[] geo,double[] first,double[] total)
{
    internal static readonly PressureResponse Mask=new([],[],[],[]);
    internal bool Silent => total.All(v=>v==0);
    internal static readonly string[] Components=["TOTAL <=2","INCIDENT","SCATTERED","GEOMETRIC","THROUGH 1","EDGE 1 ONLY","EDGE 2 ONLY"];

    internal static PressureResponse At(StudioField field,Metres point,CancellationToken token) =>
        !field.Exterior.Supports(point) || (point-field.Sources[0].Position).Length<1e-10
            ? Mask : Compile(field,point,token);

    internal static PressureResponse Compile(StudioField field,Metres point,CancellationToken token)
    {
        var source=field.Sources[0];
        var geo=new double[field.Length];
        var first=new double[field.Length];
        var total=field.Exterior.Kernel(source,point,field.Length,token,geo,first);
        var free=new double[field.Length];
        double d=(source.Position-point).Length;
        StudioField.Deposit(free,(source.Delay+d/StudioField.C)*field.Rate,1/d);
        if (total.Any(x=>!double.IsFinite(x))) throw new IOException("Non-finite plane response");
        return new(free,geo,first,total);
    }

    internal double[] RenderIncident(double[] signal,CancellationToken token) =>
        StudioAudio.Convolve(signal,free,free.Length,token);

    internal double[] Render(double[] signal,CancellationToken token) =>
        StudioAudio.Convolve(signal,total,total.Length,token);

    // Direct convolution at a requested sample avoids storing a movie per
    // drive and component. No geometry work when scrubbing or changing tone.
    internal double Read(double[] signal,int frame,int component)
    {
        double At(double[] h)
        {
            double p=0;
            int n=Math.Min(signal.Length,frame+1);
            for(int i=0;i<n;i++) p+=signal[i]*h[frame-i];
            return p;
        }
        return component switch
        {
            0=>At(total),1=>At(free),2=>At(total)-At(free),3=>At(geo),
            4=>At(first),5=>At(first)-At(geo),6=>At(total)-At(first),
            _=>throw new ArgumentOutOfRangeException(nameof(component))
        };
    }
}
