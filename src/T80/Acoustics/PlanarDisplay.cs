namespace T80.Acoustics;

// This cache belongs only to the display. Store contiguous sets of visible
// sample positions per virtual source, not a pressure raster or a delay table.
// A moving horizontal cut does not invalidate the volume above and below it.
internal sealed class PlanarDisplay(StudioField field)
{
    private sealed record Grid(int X,int Y,int Z,double? Height,Run[][] Rows);
    private readonly record struct Run(Beam Beam,int Source,int First,int Stop);
    private Grid? cube, section;
    private readonly object gate=new();
    private double? level;
    private readonly PlanarWorld world=field.World!;

    internal StudioVolume Sample(int frame,double height,int nx,int ny,int nz,CancellationToken token)
    {
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var cloud=new float[nx*ny*nz];
            // A specular shadow has a discontinuous edge. Sample the plane
            // more densely than the cloud rather than softening the shadow.
            int factor=field.Diffracting ? 2 : 6;
            int width=factor*nx,depth=factor*ny;
            var slice=new float[width*depth];
            level??=field.Sources.Sum(s=>s.Drive.Data.Max(Math.Abs));
            double scale=level>0 ? 2/level.Value : 1;
            if (frame==0) return new(frame,nx,ny,nz,cloud,slice,scale,factor);
            if (field.Diffracting)
            {
                // Both images are observations of precisely the same signed
                // pressure as the probe. No interpolation between paths.
                var options=new ParallelOptions { CancellationToken=token,
                    MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount-2) };
                double t=(double)frame/field.Rate;
                Parallel.For(0,ny*nz+depth,options,row=>
                {
                    bool cut=row>=ny*nz;
                    int w=cut?width:nx;
                    int index=cut?row-ny*nz:row;
                    var target=cut?slice:cloud;
                    double y=field.Box.Y*((cut?index:index%ny)+.5)/(cut?depth:ny);
                    double z=cut?height:field.Box.Z*(index/ny+.5)/nz;
                    for (int i=0;i<w;i++)
                    {
                        var p=new Metres(field.Box.X*(i+.5)/w,y,z);
                        if (!world.OnSurface(p) && !field.Sources.Any(s=>s.Position==p))
                            target[index*w+i]=(float)field.PressureAt(p,t,token);
                    }
                });
                return new(frame,nx,ny,nz,cloud,slice,scale,factor);
            }
            var plans=field.Sources.Select(s=>world.Beams(s.Position,token)).ToArray();
            if (cube?.X!=nx || cube.Y!=ny || cube.Z!=nz)
                cube=new(nx,ny,nz,null,new Run[ny*nz][]);
            if (section?.X!=width || section.Y!=depth || section.Height!=height)
                section=new(width,depth,1,height,new Run[depth][]);
            Fill(cube,cloud,frame,plans,3_000_000,token);
            Fill(section,slice,frame,plans,1_000_000,token);
            return new(frame,nx,ny,nz,cloud,slice,scale,factor);
        }
    }

    private void Fill(Grid grid,float[] target,int frame,Beam[][] plans,int budget,CancellationToken token)
    {
        var box=field.Box;
        double dx=box.X/grid.X;
        var options=new ParallelOptions { CancellationToken=token, MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount-2) };
        int remaining=budget;
        foreach (var row in grid.Rows) if (row!=null) remaining-=row.Length;
        var front=field.Sources.Select(s=>(frame/(double)field.Rate-s.Delay)*StudioField.C).ToArray();
        var back=field.Sources.Select((s,i)=>front[i]-(s.Drive.Data.Length+4d)*StudioField.C/field.Rate).ToArray();
        Parallel.For(0,grid.Rows.Length,options,index=>
        {
            double y=box.Y*(index%grid.Y+.5)/grid.Y;
            double z=grid.Height ?? box.Z*(index/grid.Y+.5)/grid.Z;
            Span<double> sum=stackalloc double[grid.X];
            sum.Clear();
            if (grid.Rows[index] is { } known)
            {
                foreach (var run in known) Add(run,front,back,frame,y,z,dx,sum);
            }
            else
            {
                // Memory budget, not an acoustic cutoff. Uncached rows use
                // the same path test when revisited, even during scrubbing.
                List<Run>? visible=Volatile.Read(ref remaining)>0 ? new() : null;
                Span<bool> solid=stackalloc bool[grid.X];
                for(int j=0;j<grid.X;j++) solid[j]=world.OnSurface(new((j+.5)*dx,y,z));
                for (int k=0;k<plans.Length;k++)
                {
                    double range=StudioField.C*(field.Duration-field.Sources[k].Delay);
                    if (range<=0) continue;
                    foreach(var beam in plans[k])
                    {
                        token.ThrowIfCancellationRequested();
                        double lo=0, hi=box.X;
                        if (!beam.Span(y,z,range,ref lo,ref hi)) continue;
                        int start=Math.Max(0,(int)Math.Floor(lo/dx));
                        int stop=Math.Min(grid.X,(int)Math.Ceiling(hi/dx));
                        int first=-1;
                        for(int j=start;j<=stop;j++)
                        {
                            if (j<stop && !solid[j])
                            {
                                Metres p=new((j+.5)*dx,y,z);
                                var d=p-beam.Image;
                                double d2=d.Dot(d);
                                if (d2>1e-20 && d2<=range*range && world.Visible(beam,p))
                                {
                                    if (first<0) first=j;
                                    continue;
                                }
                            }
                            if (first<0) continue;
                            var run=new Run(beam,k,first,j);
                            Add(run,front,back,frame,y,z,dx,sum);
                            if (visible?.Count>=65536) visible=null;
                            visible?.Add(run);
                            first=-1;
                        }
                    }
                }
                if (visible!=null && Interlocked.Add(ref remaining,-visible.Count)>=0)
                    grid.Rows[index]=visible.ToArray();
            }
            for(int j=0;j<sum.Length;j++) target[index*grid.X+j]=(float)sum[j];
        });
    }

    // Reject whole runs outside the temporal support of the interpolant.
    // Remaining distances are recomputed in double precision, with the same
    // continuous delay and spherical spreading as an individual probe.
    private void Add(Run run,double[] front,double[] back,int frame,double y,double z,double dx,Span<double> sum)
    {
        var image=run.Beam.Image;
        double far=front[run.Source],near=back[run.Source];
        double dy=y-image.Y,dz=z-image.Z;
        double yz=dy*dy+dz*dz;
        if (far<=0 || yz>=far*far) return;
        double left=(run.First+.5)*dx-image.X, right=(run.Stop-.5)*dx-image.X;
        if (near>0 && Math.Max(left*left,right*right)+yz<=near*near) return;
        double min=Math.Clamp(0,left,right);
        if (min*min+yz>=far*far) return;
        var s=field.Sources[run.Source];
        for (int j=run.First;j<run.Stop;j++)
        {
            double x=(j+.5)*dx-image.X;
            double r=Math.Sqrt(x*x+yz);
            double u=frame-field.Rate*(s.Delay+r/StudioField.C);
            sum[j]+=s.Drive.At(u)/r;
        }
    }
}
