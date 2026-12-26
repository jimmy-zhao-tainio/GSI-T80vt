namespace T80.Acoustics;

// Bounds are rejection tests only. A hole in a wall is still a hole in the
// union of its faces, even when it lies strictly inside every bounding volume.
internal readonly record struct Extent(Metres Lo, Metres Hi)
{
    internal static Extent Of(Metres a, Metres b) => new(
        new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z)),
        new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z)));

    internal static Extent Of(IEnumerable<Metres> points)
    {
        Metres lo=new(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity), hi=lo*(-1);
        foreach (var p in points) { lo=Of(lo,p).Lo; hi=Of(hi,p).Hi; }
        return new(lo,hi);
    }

    private const double E=PlaneFace.Epsilon;
    internal bool Contains(Metres p) =>
        p.X>=Lo.X-E && p.X<=Hi.X+E && p.Y>=Lo.Y-E && p.Y<=Hi.Y+E && p.Z>=Lo.Z-E && p.Z<=Hi.Z+E;
    internal bool Overlaps(Extent b) =>
        Lo.X<=b.Hi.X+E && Hi.X>=b.Lo.X-E && Lo.Y<=b.Hi.Y+E && Hi.Y>=b.Lo.Y-E &&
        Lo.Z<=b.Hi.Z+E && Hi.Z>=b.Lo.Z-E;
    internal double DistanceSquared(Metres p)
    {
        double x=p.X-Math.Clamp(p.X,Lo.X,Hi.X), y=p.Y-Math.Clamp(p.Y,Lo.Y,Hi.Y), z=p.Z-Math.Clamp(p.Z,Lo.Z,Hi.Z);
        return x*x+y*y+z*z;
    }
}

internal readonly record struct OrientedPlane(Metres Origin, Metres Normal)
{
    internal double Side(Metres p) => (p-Origin).Dot(Normal);
    internal Metres Mirror(Metres p) => p-Normal*(2*Side(p));
}

// Simple polygons, either winding, in metres. Only the outline defines the
// boundary. No triangles or pressure samples are introduced by this operation.
internal sealed class PlaneFace
{
    internal const double Epsilon = 1e-9;
    internal readonly Metres[] Vertices;
    internal readonly OrientedPlane Plane;
    internal readonly Extent Bounds;
    private readonly Metres[] inward;
    private readonly bool convex;
    internal bool Convex=>convex;
    private readonly Metres u,v;

    internal PlaneFace(Metres[] vertices)
    {
        if (vertices.Length<3 || vertices.Any(p=>!p.Finite))
            throw new IOException("FACE needs three or more finite vertices");
        Vertices=(Metres[])vertices.Clone();
        Bounds=Extent.Of(Vertices);
        var a=Vertices[0];
        var chord=Vertices.Select(p=>p-a).MaxBy(e=>e.Dot(e));
        var n=Vertices.Select(p=>chord.Cross(p-a)).MaxBy(e=>e.Dot(e));
        if (chord.Length<=Epsilon || n.Length<=Epsilon*chord.Length)
            throw new IOException("Collinear FACE vertices");
        u=chord*(1/chord.Length);
        n*=1/n.Length;
        int count=Vertices.Length;
        double area=0;
        for(int i=0;i<count;i++)
        {
            var p=Vertices[i]; var q=Vertices[(i+1)%count];
            if (Math.Abs(n.Dot(p-a))>Epsilon) throw new IOException("FACE is not planar");
            if ((p-q).Length<=Epsilon) throw new IOException("Repeated FACE vertex");
            area+=n.Dot((p-a).Cross(q-a));
        }
        if (Math.Abs(area)<=Epsilon*chord.Length) throw new IOException("Zero area or self-intersecting FACE");
        if (area<0) n*= -1;
        v=n.Cross(u);
        Plane=new(a,n);
        inward=new Metres[count];
        convex=true;
        for (int i=0;i<count;i++)
        {
            var p=Vertices[i]; var q=Vertices[(i+1)%count]; var next=Vertices[(i+2)%count];
            inward[i]=n.Cross(q-p)*(1/(q-p).Length);
            double bend=inward[i].Dot(next-q);
            if (Math.Abs(bend)<=Epsilon && (q-p).Dot(next-q)<0)
                throw new IOException("Overlapping FACE edges");
            if (bend<0) convex=false;
            for (int j=i+2;j<count;j++)
            {
                if (i==0 && j==count-1) continue;
                if (Intersects(p,q,Vertices[j],Vertices[(j+1)%count]))
                    throw new IOException("Self-intersecting FACE");
            }
        }
    }

    // Called with points in the supporting plane. Finite edges are closed.
    internal bool Contains(Metres p)
    {
        if (!Bounds.Contains(p)) return false;
        if (convex)
        {
            for(int i=0;i<Vertices.Length;i++)
                if (inward[i].Dot(p-Vertices[i]) < -Epsilon) return false;
            return true;
        }
        bool inside=false;
        for(int i=0;i<Vertices.Length;i++)
        {
            var a=Vertices[i]; var b=Vertices[(i+1)%Vertices.Length];
            if (Math.Abs(inward[i].Dot(p-a))<=Epsilon && Extent.Of(a,b).Contains(p)) return true;
            double ay=v.Dot(a-p), by=v.Dot(b-p);
            if ((ay>0)!=(by>0) && u.Dot(a-p)-ay*u.Dot(b-a)/(by-ay)>0) inside=!inside;
        }
        return inside;
    }

    private bool Intersects(Metres a,Metres b,Metres c,Metres d)
    {
        if (!Extent.Of(a,b).Overlaps(Extent.Of(c,d))) return false;
        bool Separates(Metres p,Metres q,Metres x,Metres y)
        {
            var m=Plane.Normal.Cross(q-p);
            double f=m.Dot(x-p),g=m.Dot(y-p),e=Epsilon*m.Length;
            return f>e && g>e || f< -e && g< -e;
        }
        return !Separates(a,b,c,d) && !Separates(c,d,a,b);
    }

    internal bool Along(Metres a,Metres b)
    {
        // Check the open part of the leg. Its endpoints may be legitimate
        // contacts on the rim of a different reflector.
        double length=(b-a).Length;
        if (length<=4*Epsilon) return false;
        var step=(b-a)*(2*Epsilon/length);
        a+=step; b-=step;
        if (Contains(a)||Contains(b)) return true;
        for (int i=0;i<Vertices.Length;i++)
            if (Intersects(a,b,Vertices[i],Vertices[(i+1)%Vertices.Length])) return true;
        return false;
    }

    // Conservative convex aperture for beam pruning. Final acceptance is
    // always tested against the original polygons, including concavities.
    internal Metres[] Hull(IEnumerable<Metres> points)
    {
        var plane=Plane;
        var sorted=points.Distinct().OrderBy(p=>u.Dot(p-plane.Origin)).ThenBy(p=>v.Dot(p-plane.Origin)).ToArray();
        var hull=new List<Metres>();
        void Side(IEnumerable<Metres> input)
        {
            int start=hull.Count;
            foreach(var p in input)
            {
                while(hull.Count>=start+2 && plane.Normal.Dot((hull[^1]-hull[^2]).Cross(p-hull[^1]))<=0)
                    hull.RemoveAt(hull.Count-1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count-1);
        }
        Side(sorted); Side(sorted.Reverse());
        return hull.ToArray();
    }
}
