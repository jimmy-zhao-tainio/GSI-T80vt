using System.Numerics;

namespace T80.Acoustics;

// Write-only consumer of the retarded solution. Neither a recording nor an
// exact probe is allowed to query this display cache.
internal sealed record StudioVolume(int Frame, int Nx, int Ny, int Nz, float[] Cloud, float[] Slice, double Scale, int SectionFactor=2)
{
    internal int SectionWidth => Nx*SectionFactor;
    internal int SectionHeight => Ny*SectionFactor;
    internal static StudioVolume Sample(StudioField field, int frame, double height, int resolution,
        CancellationToken token = default)
    {
        if (frame < 0 || frame >= field.Length || resolution is < 8 or > 192)
            throw new ArgumentOutOfRangeException();
        var box = field.Box;
        double pitch = Math.Max(box.X,Math.Max(box.Y,box.Z))/resolution;
        int N(double l) => Math.Max(2,(int)Math.Round(l/pitch));
        int nx=N(box.X), ny=N(box.Y), nz=N(box.Z);
        if (field.Display is { } display) return display.Sample(frame,height,nx,ny,nz,token);
        var cloud = new float[nx*ny*nz];
        var slice = new float[4*nx*ny];
        double t = (double)frame/field.Rate;
        var options = new ParallelOptions { CancellationToken=token, MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount-2) };
        double level = 0;
        foreach (var s in field.Sources)
        {
            token.ThrowIfCancellationRequested();
            level += s.Drive.Data.Max(Math.Abs);
            double u = frame - s.Delay*field.Rate, radius = (t-s.Delay)*StudioField.C;
            if (radius <= 0) continue;
            var images = field.Images(s,t).ToArray();
            double rate = field.Rate/StudioField.C;
            // Each worker accumulates all images for one scan line. Reject
            // entire line segments outside the arrival sphere before sqrt.
            Parallel.For(0,ny*nz+2*ny,options,index =>
            {
                bool section = index >= ny*nz;
                int width = section ? nx*2 : nx;
                int y = section ? index-ny*nz : index%ny;
                double Y = box.Y*(y+.5)/(section ? 2*ny : ny);
                double Z = section ? height : box.Z*(index/ny+.5)/nz;
                double dx = box.X/width;
                int offset = section ? y*width : index*width;
                float[] target = section ? slice : cloud;
                Span<double> sum = stackalloc double[width];
                sum.Clear();
                int ticks = 0;
                foreach (var p in images)
                {
                    if ((ticks++ & 1023)==0) token.ThrowIfCancellationRequested();
                    double yz = (Y-p.Y)*(Y-p.Y)+(Z-p.Z)*(Z-p.Z);
                    double inside = radius*radius-yz;
                    if (inside <= 0) continue;
                    double half = Math.Sqrt(inside);
                    int left = Math.Max(0,(int)Math.Floor((p.X-half)/dx));
                    int right = Math.Min(width,(int)Math.Ceiling((p.X+half)/dx));
                    for (int i=left;i<right;i++)
                    {
                        double x = (i+.5)*dx-p.X;
                        double r = Math.Sqrt(yz+x*x);
                        // No finite measurement exists at an ideal monopole.
                        if (r > 1e-10) sum[i] += s.Drive.At(u-rate*r)/r;
                    }
                }
                for (int i=0;i<width;i++) target[offset+i] += (float)sum[i];
            });
        }
        return new(frame,nx,ny,nz,cloud,slice,level>0 ? 2/level : 1);
    }
}

internal readonly record struct StudioCamera(Rectangle Port, Rectangle Slice, Vector3 Box,
    float Yaw, float Pitch, float Zoom, float Exposure)
{
    internal Vector3 Right => new(MathF.Cos(Yaw),-MathF.Sin(Yaw),0);
    internal Vector3 Up => new(MathF.Sin(Yaw)*MathF.Sin(Pitch),MathF.Cos(Yaw)*MathF.Sin(Pitch),MathF.Cos(Pitch));
    internal float Scale => .95f*Zoom*Math.Min(Port.Width/Vector3.Dot(Vector3.Abs(Right),Box),
        Port.Height/Vector3.Dot(Vector3.Abs(Up),Box));
    internal PointF Project(Metres p)
    {
        var q = new Vector3((float)p.X,(float)p.Y,(float)p.Z)-Box*.5f;
        return new(Port.Width*.5f+Scale*Vector3.Dot(Right,q),Port.Height*.5f-Scale*Vector3.Dot(Up,q));
    }
}
