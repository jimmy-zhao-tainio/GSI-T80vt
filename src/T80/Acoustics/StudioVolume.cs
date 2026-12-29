using System.Numerics;

namespace T80.Acoustics;

// Write-only consumer of the retarded solution. Neither a recording nor an
// exact probe is allowed to query this display cache.
internal sealed record StudioVolume(int Frame, int Nx, int Ny, int Nz, float[] Cloud, float[] Slice, double Scale, int SectionFactor=2)
{
    // Compiled studies can sample any orthogonal section independently
    // of the size and orientation of the volume.
    internal Size? SectionSize { get; init; }
    internal int SectionWidth => SectionSize?.Width ?? Nx*SectionFactor;
    internal int SectionHeight => SectionSize?.Height ?? Ny*SectionFactor;
    internal static StudioVolume Sample(StudioField field, int frame, double height, int resolution,
        CancellationToken token = default,bool buffer=false)
    {
        if (frame < 0 || frame >= field.Length || resolution is < 8 or > 192)
            throw new ArgumentOutOfRangeException();
        var box = field.Box;
        double pitch = Math.Max(box.X,Math.Max(box.Y,box.Z))/resolution;
        int N(double l) => Math.Max(2,(int)Math.Round(l/pitch));
        int nx=N(box.X), ny=N(box.Y), nz=N(box.Z);
        return field.Display.Sample(frame,height,nx,ny,nz,token,buffer);
    }
}

// Pinhole camera in coordinates relative to the centre of the observation box.
// The eye stays outside its bounding sphere throughout orbit and zoom. Scale
// is pixels per metre on the centre plane. An off-axis pan shifts all depths
// together and does not change the direction of the centre ray.
internal readonly record struct MistProjection(Vector3 Right,Vector3 Up,Vector2 Center,
                                                float Scale,float Distance)
{
    // STL rotates the model after transforming it into view space. MIST
    // keeps the field fixed, so use the columns of that same rotation for
    // the camera axes. The shader rays and all overlays share this basis.
    internal static (Vector3 Right,Vector3 Up) Axes(float yaw,float pitch,Quaternion rotation)
    {
        var (s,c)=MathF.SinCos(yaw);
        var (sp,cp)=MathF.SinCos(pitch);
        var right=new Vector3(c,s,0);
        var up=new Vector3(-s*sp,c*sp,cp);
        if (rotation==Quaternion.Identity) return (right,up);
        var eye=Vector3.Cross(right,up);
        var r=Matrix4x4.CreateFromQuaternion(rotation);
        return (right*r.M11+up*r.M21+eye*r.M31,
                right*r.M12+up*r.M22+eye*r.M32);
    }

    internal static float EyeDistance(Vector3 size,float geometryRadius=0) =>
        1.35f*Math.Max(size.Length(),geometryRadius);
    internal Vector3 Eye => Vector3.Cross(Right,Up);
    internal float Magnification(Vector3 p) => Distance/(Distance-Vector3.Dot(p,Eye));
    internal Vector2 Project(Vector3 p)
    {
        float s=Scale*Magnification(p);
        return new(Center.X+s*Vector3.Dot(p,Right),Center.Y-s*Vector3.Dot(p,Up));
    }

    // Fit the eight corners in the opening orientation. Keep that focal
    // length while orbiting instead of rescaling as a corner approaches.
    internal static float Fit(Rectangle port,Vector3 size,Vector3 right,Vector3 up,float geometryRadius=0)
    {
        var lens=new MistProjection(right,up,default,1,EyeDistance(size,geometryRadius));
        Vector2 extent=default;
        for(int i=0;i<8;i++)
        {
            var p=size*new Vector3((i&1)-.5f,((i>>1)&1)-.5f,((i>>2)&1)-.5f);
            extent=Vector2.Max(extent,Vector2.Abs(lens.Project(p)));
        }
        return .5f*Math.Min(port.Width/extent.X,port.Height/extent.Y);
    }
}

internal readonly record struct StudioCamera(Rectangle Port, Rectangle Slice, Vector3 Box,
    float Yaw, float Pitch, float Zoom, float Exposure, Vector2 Offset=default, float GeometryRadius=0)
{
    // Surfaces can extend beyond VIEW. Keep the eye outside them
    // throughout the orbit while framing only the sampling window.
    internal static StudioCamera ForField(Rectangle port,Rectangle slice,StudioField field,
        float yaw,float pitch,float zoom,float exposure,Vector2 offset=default)
    {
        var b=field.Box;
        var centre=b*.5;
        double radius=0;
        if (field.World is { } world)
            foreach(var face in world.Faces)
            {
                var lo=centre-face.Bounds.Lo;
                var hi=face.Bounds.Hi-centre;
                var far=new Metres(Math.Max(lo.X,hi.X),Math.Max(lo.Y,hi.Y),Math.Max(lo.Z,hi.Z));
                radius=Math.Max(radius,far.Length);
            }
        if (field.Curves is { } curves)
            foreach(var surface in curves.Surfaces)
            {
                // A cap or circular arc of at most 90 degrees on either
                // side of its crown fits in a ball centred on the rim plane.
                var p=surface.Shape;
                var rim=p.Center+p.Crown*(p.Radius*Math.Cos(p.HalfAngle));
                double r=p.Radius*Math.Sin(p.HalfAngle);
                double h=p.Length*.5;
                radius=Math.Max(radius,(rim-centre).Length+Math.Sqrt(r*r+h*h));
            }
        return new(port,slice,new((float)b.X,(float)b.Y,(float)b.Z),yaw,pitch,zoom,exposure,offset,(float)radius);
    }

    internal Vector2 Center => new Vector2(Port.Width*.5f,Port.Height*.5f)+Offset;
    internal Quaternion Rotation { get; init; } = Quaternion.Identity;
    private (Vector3 Right,Vector3 Up) Axes => MistProjection.Axes(-Yaw,Pitch,Rotation);
    internal Vector3 Right => Axes.Right;
    internal Vector3 Up => Axes.Up;
    internal const float InitialYaw=-.48f, InitialPitch=.48f;
    private static readonly StudioCamera Initial=new(default,default,default,InitialYaw,InitialPitch,1,1);
    internal float Distance => MistProjection.EyeDistance(Box,GeometryRadius);
    internal float Scale => .95f*Zoom*MistProjection.Fit(Port,Box,Initial.Right,Initial.Up,GeometryRadius);
    internal MistProjection Lens => new(Right,Up,Center,Scale,Distance);
    internal PointF Project(Metres p)
    {
        var pixel=Lens.Project(new Vector3((float)p.X,(float)p.Y,(float)p.Z)-Box*.5f);
        return new(pixel.X,pixel.Y);
    }
}
