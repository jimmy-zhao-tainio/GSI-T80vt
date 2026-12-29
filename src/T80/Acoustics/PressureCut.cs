using System.Numerics;

namespace T80.Acoustics;

// Direct and geometric fields have no edge terms. Their discontinuous
// visibility can be resolved on a denser cut without retaining a full IR
// at each point. Bit zero marks an unsupported receiver. Subsequent bits
// identify the actual visible image paths, including the direct path.
internal sealed class PressureCut
{
    // An odd factor retains every observation centre. Limit the dense cut
    // to 512 samples on a side and at most seven times the section size.
    internal static int Side(int n) => n*Math.Max(1,(Math.Min(7,512/n)-1)|1);
    private static int Words(int paths)=>(1+paths+31)/32;
    internal static long Bytes(int n,int faces) =>
        (long)Side(n)*Side(n)*sizeof(uint)*Words(1+faces);

    private readonly PressurePlane section;
    private readonly StudioField field;
    private readonly Beam[] paths;
    private readonly uint[] visible;
    private readonly int words;
    private StudioSignal signal;
    internal readonly int Size;

    internal PressureCut(PressurePlane plane,StudioField field,ParallelOptions options)
    {
        section=plane;
        Size=Side(plane.Size);
        this.field=field;
        var source=field.Sources.Single();
        signal=source.Drive;
        var world=field.World!;
        var shell=field.Exterior;
        var direct=new Beam(source.Position);
        // For a convex exterior a specular ray can meet the body only
        // once. Use exactly the same supports, visibility and horizon as
        // DiffractionExterior.Kernel, including grazing-ray ownership.
        paths=[direct,..world.Mirrors
            .Where(m=>shell.SupportPlanes[m.Id].Side(source.Position)>PlaneFace.Epsilon)
            .Select(m=>new Beam(direct,m))];
        words=Words(paths.Length);
        visible=new uint[Size*Size*words];
        double range=StudioField.C*(field.Duration-source.Delay);
        Parallel.For(0,Size,options,y=>
        {
            for(int i=y*Size;i<(y+1)*Size;i++)
            {
                var point=Point(i);
                if (!shell.Supports(point) || (point-source.Position).Length<1e-10)
                {
                    visible[i*words]=1;
                    continue;
                }
                for(int j=0;j<paths.Length;j++)
                {
                    var path=paths[j];
                    if (path.Wall is { } m && shell.SupportPlanes[m.Id].Side(point)<=PlaneFace.Epsilon) continue;
                    if ((path.Image-point).Length<range && world.Visible(path,point))
                        visible[i*words+(j+1)/32]|=1u<<((j+1)%32);
                }
            }
        });
    }

    internal Metres Point(int i)
    {
        int step=Size/section.Size, x=i%Size,y=i/Size;
        return x%step==step/2 && y%step==step/2 ? section.Point(x/step+section.Size*(y/step))
            : section.Point(i,Size);
    }

    // Display samples only. Keep the signed, delayed pulse or tone at the
    // requested instant. Switching drive never changes visibility.
    internal float[] Read(double[] drive,int frame,int component)
    {
        if (component is not (1 or 3)) throw new ArgumentOutOfRangeException(nameof(component));
        if (signal.Data!=drive) signal=new(drive);
        var source=field.Sources[0];
        var output=new float[Size*Size];
        double At(double r)=>signal.At(frame-field.Rate*(source.Delay+r/StudioField.C))/r;
        Parallel.For(0,Size,y=>
        {
            for(int i=y*Size;i<(y+1)*Size;i++)
            {
                if ((visible[i*words]&1)!=0) { output[i]=float.NaN; continue; }
                var point=Point(i);
                if (component==1)
                {
                    output[i]=(float)At((source.Position-point).Length);
                    continue;
                }
                double sum=0;
                for(int j=0;j<words;j++)
                {
                    uint bits=visible[i*words+j];
                    while(bits!=0)
                    {
                        int k=j*32+BitOperations.TrailingZeroCount(bits)-1;
                        sum+=At((paths[k].Image-point).Length);
                        bits&=bits-1;
                    }
                }
                output[i]=(float)sum;
            }
        });
        return output;
    }
}
