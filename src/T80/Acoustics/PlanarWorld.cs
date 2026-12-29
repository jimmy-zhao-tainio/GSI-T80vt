namespace T80.Acoustics;

internal readonly record struct SurfaceHit(int FaceIndex,double Cosine);
internal readonly record struct SurfacePath(Metres Image,SurfaceHit[] Hits);

// A plane has a single mirror operation even if the boundary has seams,
// overlapping panels, opposite windings, or disconnected parts.
internal sealed class Reflector(int id,(PlaneFace Face,int Index)[] panels)
{
    internal readonly int Id=id;
    internal readonly OrientedPlane Plane=panels[0].Face.Plane;
    internal readonly Extent Bounds=Extent.Of(panels.SelectMany(p=>p.Face.Vertices));
    internal readonly Metres[] Aperture=panels[0].Face.Hull(panels.SelectMany(p=>p.Face.Vertices));

    // On a shared closed edge or overlap the first face in scene order owns
    // the reflection. The index is the original face, not the mirror number.
    internal int FaceAt(Metres p)
    {
        foreach(var panel in panels) if (panel.Face.Contains(p)) return panel.Index;
        return -1;
    }

    internal bool Silent(StudioMaterial?[]? laws) => laws!=null &&
        panels.All(p=>laws[p.Index] is { } law && law.Rows.All(row=>row.Taps.All(c=>c==0)));

    internal IEnumerable<PlaneFace> Panels => panels.Select(p=>p.Face);
    internal bool Composite => panels.Length>1;

    // One mirror per plane, but the footprint can land entirely in the
    // gap between its faces. Retain the union bounds of every candidate
    // panel, even if it contacts the footprint at a single edge.
    internal Extent? Reachable(Extent area)
    {
        Extent? result=null;
        foreach(var p in panels)
        {
            var b=p.Face.Bounds;
            if (!area.Overlaps(b)) continue;
            result=result is { } r
                ? new(Extent.Of(r.Lo,b.Lo).Lo,Extent.Of(r.Hi,b.Hi).Hi)
                : b;
        }
        return result;
    }

    internal bool Covers(Metres p) => FaceAt(p)>=0;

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
            else foreach(var panel in panels) if (panel.Face.Along(a,b)) return true;
        }
        return false;
    }
}

internal sealed class PlanarWorld
{
    internal readonly PlaneFace[] Faces;
    private readonly Reflector[] mirrors;
    internal Reflector[] Mirrors=>mirrors;
    private readonly CurvedPatch[] curves;
    private readonly Dictionary<Metres,(double Range,Beam[] Beams,int Planes)> plans=new();
    private readonly double radius;
    private readonly Dictionary<Metres,double> reach;
    private int beamCount, planeCount;

    internal PlanarWorld(PlaneFace[] faces,double duration,Radiator[] sources,CurvedPatch[]? curved=null)
    {
        curves=curved??[];
        radius=duration*StudioField.C;
        reach=sources.GroupBy(s=>s.Position).ToDictionary(g=>g.Key,
            g=>Math.Max(0,duration-g.Min(s=>s.Delay))*StudioField.C);
        Faces=(PlaneFace[])faces.Clone();
        var groups=new List<List<(PlaneFace Face,int Index)>>();
        for(int i=0;i<Faces.Length;i++)
        {
            var f=Faces[i];
            static bool Same(OrientedPlane p,PlaneFace f) =>
                p.Normal.Cross(f.Plane.Normal).Length<1e-12 &&
                f.Vertices.All(v=>Math.Abs(p.Side(v))<=PlaneFace.Epsilon);
            var group=groups.FirstOrDefault(g=>Same(g[0].Face.Plane,f));
            if (group==null) groups.Add([(f,i)]); else group.Add((f,i));
        }
        mirrors=groups.Select((g,i)=>new Reflector(i,g.ToArray())).ToArray();
    }

    internal bool OnSurface(Metres p)
    {
        foreach(var patch in curves) if (patch.OnSurface(p)) return true;
        foreach(var wall in mirrors)
            if (wall.Bounds.Contains(p) && Math.Abs(wall.Plane.Side(p))<=PlaneFace.Epsilon && wall.Covers(p))
                return true;
        return false;
    }

    internal bool OpenLeg(Metres a,Metres b,CurvedPatch? skip) =>
        (curves.Length==1 && skip!=null && mirrors.Length==0) || Clear(a,b,a,null,null,skip);

    private bool Clear(Metres a, Metres b, Metres after, Reflector? from, Reflector? to, CurvedPatch? skip=null)
    {
        foreach (var patch in curves)
            if (patch!=skip && patch.Blocks(a,b)) return false;
        var box=Extent.Of(a,b);
        foreach (var wall in mirrors)
            if (wall!=from && wall!=to && wall.Bounds.Overlaps(box) && wall.Blocks(a,b,after)) return false;
        return true;
    }

    // Test the actual folded legs, backwards from the receiver. An unobstructed
    // last leg alone says nothing about the path to the reflecting surface.
    internal bool Visible(Beam path,Metres receiver) => Trace(path,receiver,null);

    internal bool Trace(Beam path,Metres receiver,List<SurfaceHit>? hits)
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
            int index=wall.FaceAt(hit);
            if (index<0) return false;
            if (hits!=null)
            {
                // Use the entire unfolded ray to the image. Even when two
                // hits coincide at a corner, this direction is well-defined.
                var ray=path.Image-end;
                double cosine=Math.Abs(wall.Plane.Normal.Dot(ray))/ray.Length;
                hits.Add(new(index,Math.Min(1,cosine)));
            }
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

    // Adjacent display frames and probes share 10 ms of visibility work.
    // Avoid building a full-duration tree for an early observation.
    // Contributions are still clipped at the requested instant.
    internal static double Through(double seconds) =>
        Math.Max(seconds,Math.Ceiling(seconds*100)/100);

    internal Beam[] Beams(Metres source,CancellationToken token,double requested=double.PositiveInfinity)
    {
        lock(plans)
        {
            double range=Math.Min(reach.GetValueOrDefault(source,radius),Math.Max(0,requested));
            if (plans.TryGetValue(source,out var ready) && ready.Range>=range) return ready.Beams;
            // Publish only after a successful search. Cancellation or an
            // exhausted budget leaves the last complete prefix available.
            int used=beamCount-(ready.Beams?.Length??0), constraints=planeCount-ready.Planes;
            var paths=Search(source,range,token,used,constraints,out int planes);
            beamCount=used+paths.Length;
            planeCount=constraints+planes;
            plans[source]=(range,paths,planes);
            return paths;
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

    internal IEnumerable<Metres> Images(Radiator source, Metres point, double seconds, CancellationToken token) =>
        Images(source,point,seconds,token,null);

    // A single receiver does not need the display's complete
    // tree. Keep just the active branch and test every candidate with the
    // same folded visibility and face-ownership checks as the display.
    internal const int ReceiverLimit = 10_000_000;

    internal static Beam? ReceiverChild(Beam path, Reflector wall, double back, double range, Metres receiver)
    {
        if (path.Wall==wall ||
            Math.Sqrt(wall.Bounds.DistanceSquared(path.Image))+back>range+Beam.Pad) return null;
        return path.Reflect(wall,range,receiver);
    }

    internal IEnumerable<SurfacePath> ReceiverPaths(Radiator source, Metres receiver,
        double seconds, StudioMaterial?[]? laws, CancellationToken token)
    {
        double range=(seconds-source.Delay)*StudioField.C;
        if (range<=0) yield break;
        // A completely absorbing plane is still a blocker in Trace.
        var active=mirrors.Where(m=>!m.Silent(laws))
            .Select(m=>(Wall:m,Return:Math.Sqrt(m.Bounds.DistanceSquared(receiver)))).ToArray();
        var hits=new List<SurfaceHit>();
        var pending=new Stack<(Beam Path,int Next)>();
        pending.Push((new(source.Position),0));
        // Keep the field solver's breadth-first accumulation order without
        // retaining an entire frontier of candidate reflection sequences.
        var orders=new SortedDictionary<int,List<SurfacePath>>();
        int visited=0, contacts=0;
        while(pending.TryPop(out var branch))
        {
            token.ThrowIfCancellationRequested();
            var (path,next)=branch;
            if (next==0)
            {
                if (++visited>ReceiverLimit || pending.Count>2048)
                    throw new IOException("Receiver search too large. Reduce the response horizon.");
                // Any later broken path is at least as long as the straight
                // line from the unfolded image to the receiver.
                var d=receiver-path.Image;
                if (d.Dot(d)>(range+Beam.Pad)*(range+Beam.Pad)) continue;
                hits.Clear();
                if (d.Dot(d)<=range*range && path.Admits(receiver) && Trace(path,receiver,hits))
                {
                    hits.Reverse();
                    contacts+=hits.Count;
                    if (contacts>4_000_000) throw new IOException("Too many receiver contacts.");
                    if (!orders.TryGetValue(hits.Count,out var order))
                        orders.Add(hits.Count,order=[]);
                    order.Add(new(path.Image,hits.ToArray()));
                }
            }
            for(int i=next;i<active.Length;i++)
            {
                var (wall,back)=active[i];
                if (ReceiverChild(path,wall,back,range,receiver) is not { } child) continue;
                pending.Push((path,i+1));
                pending.Push((child,0));
                break;
            }
        }
        foreach (var paths in orders.Values)
            foreach(var path in paths)
            {
                token.ThrowIfCancellationRequested();
                yield return path;
            }
    }

    internal IEnumerable<SurfacePath> SurfacePaths(Radiator source,Metres receiver,double seconds,CancellationToken token)
    {
        List<SurfaceHit> hits=[];
        foreach(var image in Images(source,receiver,seconds,token,hits))
        {
            hits.Reverse(); // Publish the physical source-to-receiver order.
            yield return new(image,hits.ToArray());
        }
    }

    private IEnumerable<Metres> Images(Radiator source,Metres point,double seconds,CancellationToken token,
                                        List<SurfaceHit>? hits)
    {
        double r=(seconds-source.Delay)*StudioField.C;
        if (r<=0) yield break;
        double requested=(Through(seconds)-source.Delay)*StudioField.C;
        foreach (var beam in Beams(source.Position,token,requested))
        {
            token.ThrowIfCancellationRequested();
            var d=point-beam.Image;
            if (d.Dot(d)<=r*r && beam.Admits(point))
            {
                hits?.Clear();
                if (Trace(beam,point,hits)) yield return beam.Image;
            }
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
    internal const double Pad=8*PlaneFace.Epsilon;
    private readonly record struct Constraint(Metres Normal,bool Strict);
    private readonly Constraint[] order;

    internal int ConstraintCount => limits.Length+order.Length;

    // Replay a complete candidate from the axial search for folded
    // visibility checks only. No angular decision depends on this object.
    internal Beam(Beam parent,Reflector wall):this(wall.Plane.Mirror(parent.Image))
    {
        Parent=parent;
        Wall=wall;
        ImageSide=wall.Plane.Side(Image);
    }

    internal Beam(Metres source)
    {
        Image=source;
        limits=[];
        order=[];
    }

    private Beam(Beam parent,Reflector wall,Metres image,Metres[] aperture,bool tighten)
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
        // Narrow footprints can have almost collinear edges. Add the
        // cone of their enclosing box for long receiver searches. A ray d
        // hits at image + d*|ImageSide|/(d.n), so either bound on a hit
        // coordinate gives a linear inequality on d. Check every vertex.
        if (tighten)
        {
            var bounds=Extent.Of(aperture);
            void Bound(Metres axis,Metres limit)
            {
                var n=axis*Math.Abs(ImageSide)-planes[0].Normal*axis.Dot(limit-image);
                double length=n.Length;
                if (length<1e-10) return;
                var edge=new OrientedPlane(image,n*(1/length));
                if (aperture.All(p=>edge.Side(p)>=-1e-12)) planes.Add(edge);
            }
            foreach(var axis in Axes)
            {
                Bound(axis,bounds.Lo);
                Bound(axis*(-1),bounds.Hi);
            }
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

    private static Metres[] Clip(Metres[] points,OrientedPlane clip,double margin)
    {
        int inside=0;
        foreach(var p in points) if (clip.Side(p)>=-margin) inside++;
        if (inside==0) return [];
        if (inside==points.Length) return points;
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
        return result.ToArray();
    }

    private static readonly Metres[] Axes=[new(1,0,0),new(0,1,0),new(0,0,1)];

    internal Beam? Reflect(Reflector wall,double radius,Metres? receiver=null)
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
            points=Clip(points,clip,margin);
            if (points.Length==0) return null;
        }
        if (wall.Composite)
        {
            // The six half-spaces can only tighten this *convex* bound.
            // Trace still checks the exact panel and coplanar ownership.
            var bounds=Extent.Of(points);
            var pad=new Metres(Pad,Pad,Pad);
            if (wall.Reachable(new(bounds.Lo-pad,bounds.Hi+pad)) is not { } box) return null;
            if (box!=wall.Bounds)
                foreach(var axis in Axes)
                {
                    points=Clip(points,new(box.Lo,axis),Pad);
                    points=Clip(points,new(box.Hi,axis*(-1)),Pad);
                    if (points.Length==0) return null;
                }
        }
        var footprint=Extent.Of(points);
        double squared=footprint.DistanceSquared(Image);
        if (squared>radius*radius) return null;
        if (receiver is { } target && Math.Sqrt(squared)+
            Math.Sqrt(footprint.DistanceSquared(target))>radius+Pad) return null;
        return new(this,wall,plane.Mirror(Image),points,receiver!=null);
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
