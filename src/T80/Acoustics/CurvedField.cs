namespace T80.Acoustics;

internal sealed record CurvedSurface(CurvedPatch Shape,StudioMaterial? Material);

// First reflected field of a finite smooth aperture, using the symmetric
// Kirchhoff integral (Vercammen 2010, Part I, eq. 2). The tangent-plane
// boundary data are an approximation. Integrate the near and far terms
// over the actual surface, even where geometrical rays form a caustic.
// Quadrature nodes carry no unknown pressure and are never mirror faces.
internal sealed class CurvedField
{
    internal readonly CurvedSurface[] Surfaces;
    internal readonly double Pitch;
    private readonly StudioField field;
    private readonly Grid[] grids;
    private readonly record struct Node(Metres P,Metres N,double S,double Mu,double Weight);
    private readonly record struct Cell(double U,double V,double Du,double Dv,Metres Center,double Radius);
    private static ReadOnlySpan<double> Points => [.06943184420297371,.33000947820757187,.6699905217924281,.9305681557970262];
    private static ReadOnlySpan<double> Weights => [.17392742256872693,.32607257743127307,.32607257743127307,.17392742256872693];

    internal CurvedField(StudioField field,CurvedSurface[] surfaces,double pitch)
    {
        this.field=field;
        Surfaces=surfaces;
        Pitch=pitch;
        double nodes=surfaces.Sum(c=>16*Math.Ceiling(c.Shape.SpanU/(4*pitch))*Math.Ceiling(c.Shape.SpanV/(4*pitch)));
        if (!(pitch>0 && double.IsFinite(pitch)) || nodes*field.Sources.Length>200_000_000)
            throw new IOException("Curved integration too large. Check the aperture, sample rate or PITCH");
        bool retain=nodes*field.Sources.Length<=240_000;
        grids=surfaces.Select(c=>new Grid(c,pitch,retain)).ToArray();
    }

    private sealed class Grid(CurvedSurface surface,double pitch,bool retain)
    {
        internal readonly CurvedSurface Surface=surface;
        internal readonly int Nu=(int)Math.Ceiling(surface.Shape.SpanU/(4*pitch));
        internal readonly int Nv=(int)Math.Ceiling(surface.Shape.SpanV/(4*pitch));
        private readonly Dictionary<Metres,(Cell[] Cells,Node[] Nodes)> cache=[];

        // Upper bound on the transverse arc. Longitude shrinks to zero
        // at the cap's pole. sin(theta*u)/sin(theta) <= pi*u/2 here.
        internal double Transverse(double end,double dv) => Surface.Shape.SpanV*dv*
            (Surface.Shape.Length==0 ? Math.Min(1,Math.PI*.5*end) : 1);

        internal Cell Region(double u,double v,double du,double dv)
        {
            var p=Surface.Shape;
            double a=p.SpanU*du,b=Transverse(u+du,dv);
            var center=p.Sample(u+du*.5,v+dv*.5).Point;
            return new(u,v,du,dv,center,.5*Math.Sqrt(a*a+b*b));
        }

        internal Cell Region(int index)=>Region((index/Nv)/(double)Nu,(index%Nv)/(double)Nv,1d/Nu,1d/Nv);

        // Only small repeated observations keep source-side path data.
        // Fine broadband responses stream through the same quadrature.
        internal (Cell[]? Cells,Node[]? Nodes) Prepare(Metres source,PlanarWorld world,CancellationToken token)
        {
            if (!retain) return default;
            lock(cache)
            {
                if (cache.TryGetValue(source,out var ready)) return ready;
                var cells=new Cell[Nu*Nv];
                var nodes=new Node[16*cells.Length];
                for(int i=0;i<cells.Length;i++)
                {
                    token.ThrowIfCancellationRequested();
                    cells[i]=Region(i);
                    Sample(cells[i],source,world,nodes.AsSpan(16*i,16));
                }
                return cache[source]=(cells,nodes);
            }
        }

        internal void Sample(Cell cell,Metres source,PlanarWorld world,Span<Node> nodes)
        {
            var skip=Surface.Shape.Interior(source)?Surface.Shape:null;
            for(int i=0;i<4;i++)
                for(int j=0;j<4;j++)
                {
                    var (p,n,area)=Surface.Shape.Sample(cell.U+cell.Du*Points[i],cell.V+cell.Dv*Points[j]);
                    var delta=source-p;
                    double s=delta.Length;
                    double weight=area*cell.Du*cell.Dv*Weights[i]*Weights[j]/(4*Math.PI*s);
                    nodes[4*i+j]=s>0 && world.OpenLeg(source,p,skip) ?
                        new(p,n,s,n.Dot(delta)/s,weight) : default;
                }
        }
    }

    internal double Evaluate(Radiator source,Metres receiver,double time,CancellationToken token,
                             bool integral=false,double[]? kernel=null)
    {
        double far=(time-source.Delay)*StudioField.C;
        if (far<=(receiver-source.Position).Length) return 0;
        double pressure=0;
        foreach(var grid in grids)
        {
            var query=new Return(this,grid,source,receiver,far,integral,kernel,token);
            pressure+=query.Sum();
        }
        return pressure;
    }

    private sealed class Return(CurvedField owner,Grid grid,Radiator source,Metres receiver,double far,
                                bool integral,double[]? kernel,CancellationToken token)
    {
        private readonly StudioField field=owner.field;
        private readonly PlanarWorld world=owner.field.World!;
        private readonly StudioMaterial? law=grid.Surface.Material;
        private readonly CurvedPatch? skip=grid.Surface.Shape.Interior(receiver)?grid.Surface.Shape:null;
        private readonly double near=integral || kernel!=null ? 0 :
            far-(source.Drive.Data.Length+4+(grid.Surface.Material?.Rows.Max(r=>r.Taps.Length)??1))
                *StudioField.C/owner.field.Rate;
        private double pressure;

        internal double Sum()
        {
            var (cells,nodes)=grid.Prepare(source.Position,world,token);
            for(int i=0;i<grid.Nu*grid.Nv;i++)
            {
                if ((i&127)==0) token.ThrowIfCancellationRequested();
                SumCell(cells==null?grid.Region(i):cells[i],nodes==null?default:nodes.AsSpan(16*i,16),0);
            }
            return pressure;
        }

        // Distance to either endpoint varies by at most the surface radius
        // of this parameter cell. Refine near either 1/r singularity.
        private void SumCell(Cell cell,ReadOnlySpan<Node> nodes,int depth)
        {
            double a=(source.Position-cell.Center).Length,b=(receiver-cell.Center).Length;
            double span=2*cell.Radius;
            if (a+b-span>=far || a+b+span<near) return;
            if (Math.Min(a,b)<span)
            {
                token.ThrowIfCancellationRequested();
                if (depth>=36) throw new IOException("Curved field unresolved near the surface");
                // Split only the long dimension on thin strips. Repeatedly
                // halving longitude near the pole doubles work at every level
                // without resolving the radial peak.
                double along=grid.Surface.Shape.SpanU*cell.Du;
                double across=grid.Transverse(cell.U+cell.Du,cell.Dv);
                int nu=along*2<across?1:2, nv=across*2<along?1:2;
                double du=cell.Du/nu,dv=cell.Dv/nv;
                for(int i=0;i<nu;i++)
                    for(int j=0;j<nv;j++)
                        SumCell(grid.Region(cell.U+i*du,cell.V+j*dv,du,dv),default,depth+1);
                return;
            }
            if (!nodes.IsEmpty) Add(nodes);
            else
            {
                Span<Node> samples=stackalloc Node[16];
                grid.Sample(cell,source.Position,world,samples);
                Add(samples);
            }
        }

        private void Add(ReadOnlySpan<Node> samples)
        {
            foreach(ref readonly var q in samples)
            {
                if (q.Weight==0) continue;
                var delta=receiver-q.P;
                double r=delta.Length, distance=q.S+r;
                if (distance>=far || distance<near || r==0) continue;
                double mu=q.N.Dot(delta)/r;
                if (mu*q.Mu<=0 || !world.OpenLeg(receiver,q.P,skip)) continue;
                double a=Math.Abs(q.Mu),b=Math.Abs(mu);
                double scale=q.Weight/r;
                if (field.Decay>0) scale*=Math.Exp(-field.Decay*distance/StudioField.C);
                double value=scale*(a/q.S+b/r);
                double slope=scale*(a+b)*field.Rate/StudioField.C;
                double sample=kernel==null ? (far-distance)*field.Rate/StudioField.C :
                    (source.Delay+distance/StudioField.C)*field.Rate;
                if (law==null) Accumulate(sample,value,slope);
                else
                {
                    // Symmetric extension away from the specular direction.
                    var (left,right,w)=law.Bracket(Math.Min(1,.5*(a+b)));
                    for(int i=0;i<Math.Max(left.Length,right.Length);i++)
                    {
                        double tap=(i<left.Length?(1-w)*left[i]:0)+(i<right.Length?w*right[i]:0);
                        if (tap!=0) Accumulate(kernel==null?sample-i:sample+i,tap*value,tap*slope);
                    }
                }
            }
        }

        private void Accumulate(double sample,double value,double slope)
        {
            if (kernel==null)
            {
                var drive=source.Drive;
                pressure+=integral ? (value*drive.Integral(sample)+slope*drive.At(sample))/field.Rate :
                    value*drive.At(sample)+slope*drive.Slope(sample);
                return;
            }
            // Sample the cubic basis and its analytic time derivative.
            // Increasing arrival delay has the opposite sign to advancing time.
            StudioField.Deposit(kernel,sample,value);
            int k=(int)sample+2;
            if (k-1>=kernel.Length) return;
            double f=sample-(int)sample,g=1-f;
            kernel[k-1]+=.5*g*(1-3*f)*slope;
            if (k<kernel.Length) kernel[k]+=f*(5-4.5*f)*slope;
            if (k+1<kernel.Length) kernel[k+1]-=g*(5-4.5*g)*slope;
            if (k+2<kernel.Length) kernel[k+2]+=f*(1-1.5*f)*slope;
        }
    }
}
