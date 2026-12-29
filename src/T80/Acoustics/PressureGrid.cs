namespace T80.Acoustics;

// Samples the same compiled impulse response as the microphones throughout
// VIEW. The section measurements never supply or approximate cloud values.
internal sealed class PressureGrid(PressureCase owner,int width,int height,int depth)
{
    internal PressureGrid(PressureCase c) : this(c,c.Nx,c.Ny,c.Nz) { }

    internal PressureCase Owner => owner;
    internal int Nx => width;
    internal int Ny => height;
    internal int Nz => depth;
    private readonly PressureResponse?[] cells=new PressureResponse?[checked(width*height*depth)];
    private int[][]? groups;
    private int completed,level;
    internal int Completed => Volatile.Read(ref completed);
    internal int Count => cells.Length;
    internal bool Complete => Volatile.Read(ref level)==2;
    private bool Resolved => owner.Tone==0 || owner.Tones[owner.Tone-1]*6*
        Math.Max(owner.Extents[0]/Nx,Math.Max(owner.Extents[1]/Ny,owner.Extents[2]/Nz))<StudioField.C;
    internal bool Preview => Volatile.Read(ref level)==1 && Resolved;
    internal bool Available => Complete || Preview;
    internal long Bytes => 64L*Count+
        (long)(Volatile.Read(ref groups)?.Length??Count)*(32L*owner.Scene.Field.Length+256);

    internal Metres Point(int i)
    {
        var b=owner.Scene.Field.Box;
        return new(PressureSymmetry.Center(i%Nx,Nx,b.X),
                   PressureSymmetry.Center(i/Nx%Ny,Ny,b.Y),
                   PressureSymmetry.Center(i/(Nx*Ny),Nz,b.Z));
    }

    // An odd refinement ratio nests coarse cell centres exactly in the
    // final lattice. Publish only complete 3D grids, never partial stripes.
    internal void Compile(ParallelOptions options,bool preview)
    {
        // Preview visibility depends on the UI's live tone. The worker only
        // needs to know whether the underlying lattice is already compiled.
        if (Complete || preview && (Volatile.Read(ref level)!=0 || Nx%3!=0 || Ny%3!=0 || Nz%3!=0 ||
            Math.Min(Nx,Math.Min(Ny,Nz))<12)) return;
        var token=options.CancellationToken;
        var field=owner.Scene.Field;
        groups??=PressureSymmetry.Groups(field,Nx,Ny,Nz,token);
        Parallel.ForEach(groups,options,group=>
        {
            int i=group[0];
            if (cells[i]!=null) return;
            if (preview && (i%3!=1 || i/Nx%3!=1 || i/(Nx*Ny)%3!=1)) return;
            var response=PressureResponse.At(field,Point(i),token);
            token.ThrowIfCancellationRequested();
            foreach(int index in group) cells[index]=response;
            Interlocked.Add(ref completed,group.Length);
        });
        Volatile.Write(ref level,preview ? 1 : 2);
    }

    // Capture one immutable frame. Re-rendering a new camera or exposure
    // leaves both the stored responses and the displayed pressures intact.
    // Store identity only. Dormant volume entries must not retain old
    // high-resolution sections after the study replaces its detail slot.
    private (int Level,int Frame,int Component,double[]? Drive,object? Section,bool Ready) previous;
    private StudioVolume? last;
    internal StudioVolume Snapshot(int frame,int component,PressurePlane section)
    {
        int stage=Volatile.Read(ref level);
        if (stage==1 && !Resolved) stage=0;
        var key=(stage,frame,component,owner.Drive,section.SnapshotKey,section.Complete);
        if (last!=null && previous==key) return last;
        int stride=stage==1 ? 3 : 1;
        int nx=stage==0?1:Nx/stride,ny=stage==0?1:Ny/stride,nz=stage==0?1:Nz/stride;
        var cloud=new float[nx*ny*nz];
        if (stage==0) cloud[0]=float.NaN;
        else
        {
            int dst=0;
            for(int z=stride/2;z<Nz;z+=stride)
            for(int y=stride/2;y<Ny;y+=stride)
            for(int x=stride/2;x<Nx;x+=stride)
            {
                var response=cells[x+Nx*(y+Ny*z)]!;
                cloud[dst++]=response==PressureResponse.Mask ? float.NaN :
                    (float)response.Read(owner.Drive,frame,component);
            }
        }
        var cut=key.Complete && component is 1 or 3 ? section.Cut : null;
        int side=cut?.Size??section.Size;
        var slice=cut!=null ? cut.Read(owner.Drive,frame,component)
            : key.Complete ? section.Snapshot(frame,component).ToArray() : new float[section.Count];
        if (!key.Complete) Array.Fill(slice,float.NaN);
        previous=key;
        return last=new(frame,nx,ny,nz,cloud,slice,1) {SectionSize=new Size(side,side)};
    }
}
