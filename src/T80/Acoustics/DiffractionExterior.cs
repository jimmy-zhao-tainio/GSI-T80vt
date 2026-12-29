using static System.Math;
using Polar = T80.Acoustics.DiffractionPaths.Polar;
using Leg = T80.Acoustics.DiffractionPair.Leg;

namespace T80.Acoustics;

// Exterior of a closed convex shell. Every supporting plane has the whole
// solid behind it. A specular return cannot encounter the obstacle again,
// and two distinct open edges see one another only across a common face.
// Compile this incidence once, independently of the source and microphones.
internal sealed class DiffractionExterior
{
    private const double E=PlaneFace.Epsilon;
    private readonly int rate;
    private readonly double duration;
    private readonly PlanarWorld world;
    private readonly OrientedPlane[] planes;
    internal ReadOnlySpan<OrientedPlane> SupportPlanes => planes;
    internal IEnumerable<(Metres A,Metres B,int Face,int Other)> Edges =>
        rims.Where(r=>r.Face<r.Other).Select(r=>(r.A,r.B,r.Face,r.Other));
    private readonly List<Rim> rims=[];
    private readonly List<int>[] boundaries;
    private readonly record struct Rim(Metres A,Metres B,Metres Axis,Metres Inward,double Length,
                                         double Angle,int Face,int Other);
    private sealed record Endpoint(bool[] Front,Leg?[] Legs);
    private readonly Dictionary<Metres,Endpoint> endpoints=[];

    internal DiffractionExterior(PlanarWorld world,int rate,double duration)
    {
        this.world=world;
        this.rate=rate;
        this.duration=duration;
        planes=new OrientedPlane[world.Mirrors.Length];
        boundaries=planes.Select(_=>new List<int>()).ToArray();
        if (world.Faces.Length==0) return; // Empty VIEW is the free-field control.
        var vertices=world.Faces.SelectMany(f=>f.Vertices).Distinct().ToArray();
        var sides=new Dictionary<(Metres A,Metres B),int>();
        const string invalid="DIFFRACTION 2 needs one closed convex polyhedron with matching FACE edges";
        foreach (var wall in world.Mirrors)
        {
            var plane=wall.Plane;
            double low=0,high=0;
            foreach (var p in vertices)
            {
                double d=plane.Side(p);
                low=Min(low,d);
                high=Max(high,d);
                if (low< -E && high>E) throw new IOException(invalid);
            }
            if (low>=-E && high<=E) throw new IOException(invalid);
            if (high>E) plane=new(plane.Origin,plane.Normal*(-1));
            planes[wall.Id]=plane;
            foreach (var panel in wall.Panels)
            {
                bool forward=plane.Normal.Dot(panel.Plane.Normal)>0;
                var a=panel.Vertices[^1];
                foreach (var b in panel.Vertices)
                {
                    if (!sides.TryAdd(forward ? (a,b) : (b,a),wall.Id)) throw new IOException(invalid);
                    a=b;
                }
            }
        }
        var contours=planes.Select(_=>new Dictionary<Metres,(Metres End,int Other)>()).ToArray();
        foreach (var ((a,b),i) in sides)
        {
            if (!sides.TryGetValue((b,a),out int j)) throw new IOException(invalid);
            if (i==j) continue; // Internal seam, e.g. a triangulated panel.
            if (!contours[i].TryAdd(a,(b,j))) throw new IOException(invalid);
        }
        // Each supporting plane cuts a single convex polygon. Walk it
        // once and join any subdivisions of the same physical wedge.
        for(int i=0;i<planes.Length;i++)
        {
            var next=contours[i];
            if (next.Count<3) throw new IOException(invalid);
            var corners=new List<(Metres End,int Other)>();
            var start=next.Keys.First();
            var point=start;
            do
            {
                if (!next.Remove(point,out var side)) throw new IOException(invalid);
                point=side.End;
                if (corners.Count>0 && corners[^1].Other==side.Other) corners[^1]=side;
                else corners.Add(side);
            } while (point!=start);
            if (corners[^1].Other==corners[0].Other) corners.RemoveAt(corners.Count-1);
            if (next.Count!=0 || corners.Count<3 || corners.Select(c=>c.Other).Distinct().Count()!=corners.Count)
                throw new IOException(invalid);

            var n=planes[i].Normal;
            var a=corners[^1].End;
            foreach (var (b,j) in corners)
            {
                var other=planes[j].Normal;
                double length=(b-a).Length;
                var axis=(b-a)*(1/length);
                double angle=PI+Atan2(n.Cross(other).Length,n.Dot(other));
                if (angle<=PI+1e-12 || angle>=Tau-1e-12) throw new IOException(invalid);
                boundaries[i].Add(rims.Count);
                rims.Add(new(a,b,axis,n.Cross(axis),length,angle,i,j));
                a=b;
            }
        }
    }

    // Plane samples may number in the thousands. Only retain source
    // and capsule frames, never a dictionary of the display grid.
    internal bool Supports(Metres point) =>
        planes.Length==0 || planes.Any(p=>p.Side(point)>E) && planes.All(p=>Abs(p.Side(point))>E);

    private Endpoint Locate(Metres point)
    {
        lock(endpoints)
        {
            if (endpoints.TryGetValue(point,out var ready)) return ready;
            return endpoints[point]=Coordinates(point);
        }
    }

    private Endpoint Coordinates(Metres point)
    {
        var front=planes.Select(p=>p.Side(point)>E).ToArray();
        if (planes.Length>0 && !front.Contains(true))
            throw new IOException("DIFFRACTION 2 requires exterior sources and capsules");
        if (planes.Any(p=>Abs(p.Side(point))<=E))
            throw new IOException("DIFFRACTION 2 does not support a source or capsule on an extended face plane");
        var legs=new Leg?[rims.Count];
        for(int i=0;i<rims.Count;i++)
        {
            var rim=rims[i];
            if (!front[rim.Face] && !front[rim.Other]) continue;
            var v=point-rim.A;
            double x=v.Dot(rim.Inward), y=v.Dot(planes[rim.Face].Normal);
            double theta=Atan2(y,x);
            if (theta<0) theta+=Tau;
            var p=new Polar(Sqrt(x*x+y*y),v.Dot(rim.Axis),theta);
            legs[i]=new(rim.A,rim.Axis,rim.Inward,rim.Length,rim.Angle,p,rim.B);
        }
        return new(front,legs);
    }

    internal double[] Kernel(Radiator source,Metres point,int frames,CancellationToken token,
                             double[]? geometric=null,double[]? throughFirst=null)
    {
        token.ThrowIfCancellationRequested();
        if (point==source.Position) throw new ArgumentException("Point monopole singularity");
        var s=Locate(source.Position);
        var r=geometric==null ? Locate(point) : Coordinates(point);
        var h=new double[frames];
        double range=StudioField.C*(duration-source.Delay);
        if ((point-source.Position).Length>=range) return h;

        // Keep the existing finite-polygon trace and wedge quadrature. Convexity
        // lets us bypass enumeration of all interior mirror sequences.
        var direct=new Beam(source.Position);
        void Arrival(Beam beam)
        {
            double length=(beam.Image-point).Length;
            if (length<range && world.Visible(beam,point))
            {
                double d=(source.Delay+length/StudioField.C)*rate;
                StudioField.Deposit(h,d,1/length);
                if (geometric!=null) StudioField.Deposit(geometric,d,1/length);
            }
        }
        Arrival(direct);
        // Optional observation layers retain the two partial sums. The
        // final pressure follows exactly the capsule accumulation order.
        var first=new DiffractionIntegral(rate,source,duration,h,false,token);
        var pairs=new List<DiffractionPair>();
        for(int face=0;face<planes.Length;face++)
        {
            token.ThrowIfCancellationRequested();
            if (s.Front[face] && r.Front[face]) Arrival(new(direct,world.Mirrors[face]));
            foreach (int i in boundaries[face])
            {
                if (s.Legs[i] is not { } from) continue;
                var rim=rims[i];
                // Each physical edge has two frames, one per supporting face.
                if (face<rim.Other && r.Legs[i] is { } same)
                    first.Add(rim.Angle,from.Values.Point,same.Values.Point,0,rim.Length);
                if (from.Minimum>=range) continue;
                foreach (int j in boundaries[face])
                {
                    if (i==j || r.Legs[j] is not { } to || from.Minimum+to.Minimum>=range) continue;
                    pairs.Add(new(from,to));
                }
            }
        }
        if (throughFirst!=null) h.CopyTo(throughFirst,0);
        DiffractionPair.Deposit(pairs,h,rate,source.Delay,token,parallel:geometric==null);
        return h;
    }
}
