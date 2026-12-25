namespace T80.Acoustics;

// A plane has a single mirror operation even if the boundary has seams,
// overlapping panels, opposite windings, or disconnected parts.
internal sealed class Reflector(int id, PlaneFace[] faces)
{
    internal readonly int Id=id;
    internal readonly OrientedPlane Plane=faces[0].Plane;
    internal readonly Extent Bounds=Extent.Of(faces.SelectMany(f=>f.Vertices));
    internal readonly Metres[] Aperture=faces[0].Hull(faces.SelectMany(f=>f.Vertices));
    internal bool Covers(Metres p)
    {
        foreach(var f in faces) if (f.Contains(p)) return true;
        return false;
    }

    internal bool Blocks(Metres a,Metres b,Metres after)
    {
        const double e=PlaneFace.Epsilon;
        double x=Plane.Side(a),y=Plane.Side(b);
        if (x>e && y< -e || y>e && x< -e) return Covers(a+(b-a)*(x/(x-y)));
        if (Math.Abs(x)<=e)
        {
            // A bounce on a floor/divider seam must not teleport the ray
            // across the divider. Test both sides of the complete contact.
            if (Math.Abs(y)>e)
            {
                double z=Plane.Side(after);
                if (y*z<0 && Math.Abs(z)>e && Covers(a)) return true;
            }
            else foreach(var face in faces) if (face.Along(a,b)) return true;
        }
        return false;
    }
}

internal sealed class PlanarWorld
{
    internal readonly PlaneFace[] Faces;
    private readonly Reflector[] mirrors;
    private readonly Dictionary<Metres,Beam[]> plans=new();
    private readonly double radius;
    private readonly Dictionary<Metres,double> reach;
    private int beamCount, planeCount;

    internal PlanarWorld(PlaneFace[] faces,double duration,Radiator[] sources)
    {
        radius=duration*StudioField.C;
        reach=sources.GroupBy(s=>s.Position).ToDictionary(g=>g.Key,
            g=>Math.Max(0,duration-g.Min(s=>s.Delay))*StudioField.C);
        Faces=(PlaneFace[])faces.Clone();
        var groups=new List<List<PlaneFace>>();
        foreach(var f in Faces)
        {
            static bool Same(OrientedPlane p,PlaneFace f) =>
                p.Normal.Cross(f.Plane.Normal).Length<1e-12 &&
                f.Vertices.All(v=>Math.Abs(p.Side(v))<=PlaneFace.Epsilon);
            var group=groups.FirstOrDefault(g=>Same(g[0].Plane,f));
            if (group==null) groups.Add([f]); else group.Add(f);
        }
        mirrors=groups.Select((g,i)=>new Reflector(i,g.ToArray())).ToArray();
    }

    internal bool OnSurface(Metres p)
    {
        foreach(var wall in mirrors)
            if (wall.Bounds.Contains(p) && Math.Abs(wall.Plane.Side(p))<=PlaneFace.Epsilon && wall.Covers(p))
                return true;
        return false;
    }

    private bool Clear(Metres a, Metres b, Metres after, Reflector? from, Reflector? to)
    {
        var box=Extent.Of(a,b);
        foreach (var wall in mirrors)
            if (wall!=from && wall!=to && wall.Bounds.Overlaps(box) && wall.Blocks(a,b,after)) return false;
        return true;
    }

    // Test the actual folded legs, backwards from the receiver. An unobstructed
    // last leg alone says nothing about the path to the reflecting surface.
    internal bool Visible(Beam path,Metres receiver)
    {
        const double e=PlaneFace.Epsilon;
        var end=receiver;
        var after=end;
        Reflector? last=null, prior=null;
        while (path.Wall is { } wall)
        {
            double d=wall.Plane.Side(end);
            Metres hit;
            if (Math.Abs(d)<=e)
            {
                // A zero length leg at a rectangular edge/corner represents
                // commuting mirrors. Admit one permutation of that contact.
                if (last==null || wall.Id>=last.Id ||
                    Math.Abs(wall.Plane.Normal.Dot(last.Plane.Normal))>1e-12 ||
                    prior!=null && Math.Abs(wall.Plane.Normal.Dot(prior.Plane.Normal))>1e-12) return false;
                hit=end;
                prior=last;
            }
            else
            {
                if (d*path.ImageSide>=0) return false;
                hit=end+(path.Image-end)*(d/(d-path.ImageSide));
                prior=null;
            }
            if (!wall.Covers(hit)) return false;
            if (hit!=end)
            {
                if (!Clear(end,hit,after,last,wall)) return false;
                after=end;
            }
            end=hit;
            last=wall;
            path=path.Parent!;
        }
        return Clear(end,path.Image,after,last,null);
    }

    // Reuse a source's reflection sequences across all receivers, clocks and
    // display resolutions. This cache contains no audio or pressure samples.
    internal Beam[] Beams(Metres source,CancellationToken token)
    {
        lock(plans)
        {
            if (plans.TryGetValue(source,out var ready)) return ready;
            double range=reach.GetValueOrDefault(source,radius);
            var paths=Search(source,range,token,beamCount,planeCount,out int planes);
            beamCount+=paths.Length;
            planeCount+=planes;
            return plans[source]=paths;
        }
    }

    // Reciprocal paths to an edge are local to one receiver. Caching them
    // in the source dictionary would keep the whole display grid alive.
    internal Beam[] Reverse(Metres receiver,double range,CancellationToken token) =>
        Search(receiver,range,token,0,0,out _);

    private Beam[] Search(Metres source,double range,CancellationToken token,
                          int usedBeams,int usedPlanes,out int planes)
    {
        List<Beam> pending=[new(source)];
        planes=0;
        for(int i=0;i<pending.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var path=pending[i];
            foreach(var wall in mirrors)
            {
                if (path.Wall==wall || range==0 || wall.Bounds.DistanceSquared(path.Image)>range*range) continue;
                if (path.Reflect(wall,range) is not { } child) continue;
                planes+=child.ConstraintCount;
                if (pending.Count+usedBeams>=100_000 || usedPlanes+planes>2_000_000)
                    throw new IOException("Reflection search too large. Reduce VIEW duration or split the experiment.");
                pending.Add(child);
            }
        }
        return pending.ToArray();
    }

    internal IEnumerable<Metres> Images(Radiator source, Metres point, double seconds, CancellationToken token)
    {
        double r=(seconds-source.Delay)*StudioField.C;
        if (r<=0) yield break;
        foreach (var beam in Beams(source.Position,token))
        {
            token.ThrowIfCancellationRequested();
            var d=point-beam.Image;
            if (d.Dot(d)<=r*r && beam.Admits(point) && Visible(beam,point)) yield return beam.Image;
        }
    }
}

// One virtual source and the ordered surface sequence which generated it.
// A beam encloses all rays arriving via that sequence. It is not a ray fan:
// a failed containment test may reject a path, a successful one proves nothing.
internal sealed class Beam
{
    internal readonly Beam? Parent;
    internal readonly Reflector? Wall;
    internal readonly Metres Image;
    internal readonly double ImageSide;
    private readonly OrientedPlane[] limits;
    private const double Pad=8*PlaneFace.Epsilon;
    private readonly record struct Constraint(Metres Normal,bool Strict);
    private readonly Constraint[] order;

    internal int ConstraintCount => limits.Length+order.Length;

    internal Beam(Metres source)
    {
        Image=source;
        limits=[];
        order=[];
    }

    private Beam(Beam parent,Reflector wall,Metres image,Metres[] aperture)
    {
        Parent=parent;
        Wall=wall;
        Image=image;
        var plane=wall.Plane;
        ImageSide=plane.Side(image);
        // Keep only the outgoing half space of the last reflector. Every
        // subsequent contact must also be inside the cone of its footprint.
        List<OrientedPlane> planes=[new(plane.Origin,plane.Normal*(-Math.Sign(ImageSide)))];
        for (int i=0;i<aperture.Length;i++)
        {
            var a=aperture[i]-image;
            var b=aperture[(i+1)%aperture.Length]-image;
            var n=a.Cross(b);
            double length=n.Length;
            if (length<1e-14) continue;
            n*= -Math.Sign(ImageSide)/length;
            var edge=new OrientedPlane(image,n);
            // Reject numerically ill-conditioned clipping planes, never
            // discard the vertices they were supposed to enclose.
            if (aperture.All(p=>edge.Side(p)>=-1e-12)) planes.Add(edge);
        }
        limits=planes.ToArray();

        // Unfold every earlier pair of contacts into this image's frame.
        // On a ray u the crossing time of plane i is Di / dot(ni,u).
        // Requiring i before j is thus a linear constraint on directions.
        // Keep it separately from the conservative footprint: expanding a
        // clipped polygon by roundoff at every turn otherwise lets spurious
        // beams wind indefinitely around the intersection of two plates.
        if (parent.Wall==null) { order=[]; return; }
        Metres ReflectVector(Metres p)=>p-plane.Normal*(2*p.Dot(plane.Normal));
        order=new Constraint[parent.order.Length+1];
        for(int i=0;i<parent.order.Length;i++)
            order[i]=new(ReflectVector(parent.order[i].Normal),parent.order[i].Strict);
        var normal=ReflectVector(parent.limits[0].Normal)
            -limits[0].Normal*Math.Abs(parent.ImageSide/ImageSide);
        order[^1]=new(normal,!parent.CanCoincide(wall));
    }

    internal bool Admits(Metres p)
    {
        foreach (var bound in limits) if (bound.Side(p)< -Pad) return false;
        return true;
    }

    // Reject a segment only if it lies entirely outside a limiting plane.
    internal bool MayReach(Metres a,Metres b)
    {
        foreach (var bound in limits)
            if (bound.Side(a)< -Pad && bound.Side(b)< -Pad) return false;
        return true;
    }

    private bool CanCoincide(Reflector wall)=>Wall!=null && Wall.Id<wall.Id &&
        Math.Abs(wall.Plane.Normal.Dot(Wall.Plane.Normal))<=1e-12;

    internal Beam? Reflect(Reflector wall,double radius)
    {
        var plane=wall.Plane;
        double side=plane.Side(Image);
        if (Math.Abs(side)<=PlaneFace.Epsilon) return null;
        // The last physical hit lies on the line from this virtual source
        // to the next face. It must lie on the virtual source's side of
        // that plane. Otherwise only a simultaneous contact is possible.
        if (Wall!=null && !CanCoincide(wall) &&
            !Wall.Aperture.Any(p=>Math.Sign(side)*plane.Side(p)>PlaneFace.Epsilon)) return null;
        // A ray leaving a plane cannot hit it again while every intervening
        // mirror preserves its normal component. This also cuts off cycles
        // of zero-length contacts around a shared edge or vertex.
        for (var leg=this; leg.Wall!=null; leg=leg.Parent!)
        {
            if (leg.Wall==wall) return null;
            if (Math.Abs(plane.Normal.Dot(leg.Wall.Plane.Normal))>1e-14) break;
        }
        var points=wall.Aperture;
        for(int i=0;i<limits.Length+order.Length;i++)
        {
            bool inherited=i>=limits.Length;
            var clip=inherited ? new OrientedPlane(Image,order[i-limits.Length].Normal) : limits[i];
            bool strict=inherited ? order[i-limits.Length].Strict : i==0 && !CanCoincide(wall);
            // A noncoincident leg passed by the backtrace has > epsilon
            // normal clearance. Its unfolded extension has at least as much.
            double margin=strict ? -PlaneFace.Epsilon*.25 : Pad;
            int inside=0;
            foreach(var p in points) if (clip.Side(p)>=-margin) inside++;
            if (inside==0) return null;
            if (inside==points.Length) continue;
            // Clip the entire aperture, not just its vertices. A ray can hit
            // a finite polygon even when all of its corners miss the beam.
            var result=new List<Metres>(inside+2);
            var a=points[^1]; double x=clip.Side(a)+margin;
            foreach (var b in points)
            {
                double y=clip.Side(b)+margin;
                if ((x>=0)!=(y>=0)) result.Add(a+(b-a)*(x/(x-y)));
                if (y>=0) result.Add(b);
                a=b; x=y;
            }
            points=result.ToArray();
        }
        if (Extent.Of(points).DistanceSquared(Image)>radius*radius) return null;
        return new(this,wall,plane.Mirror(Image),points);
    }

    // Conservative scanline clipping for display samples only.
    internal bool Span(double y,double z,double r,ref double left,ref double right)
    {
        double dy=y-Image.Y,dz=z-Image.Z;
        double r2=r*r-dy*dy-dz*dz;
        if (r2<0) return false;
        double dx=Math.Sqrt(r2);
        left=Math.Max(left,Image.X-dx);
        right=Math.Min(right,Image.X+dx);
        if (left>right) return false;
        foreach (var bound in limits)
        {
            var n=bound.Normal;
            double offset=bound.Side(new(0,y,z))+Pad;
            if (n.X>0) left=Math.Max(left,-offset/n.X);
            else if (n.X<0) right=Math.Min(right,-offset/n.X);
            else if (offset<0) return false;
            if (left>right) return false;
        }
        return true;
    }
}
