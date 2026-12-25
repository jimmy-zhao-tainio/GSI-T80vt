namespace T80.Acoustics;

// A cross-section perpendicular to B-A contains a set of rigid half-lines.
// Each consecutive pair bounds one air sector. Angle increases from Radial
// towards Normal, and a single half-line gives both sides of a thin sheet.
internal readonly record struct DiffractionEdge(Metres A,Metres B,Metres Radial,Metres Normal,double Angle)
{
    private const double E=PlaneFace.Epsilon;

    internal static DiffractionEdge[] Build(PlaneFace[] faces,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var result=new List<DiffractionEdge>();
        for(int i=0;i<faces.Length;i++)
        {
            var face=faces[i];
            for(int j=0;j<i;j++)
            {
                token.ThrowIfCancellationRequested();
                if (CrossThrough(face,faces[j]))
                    throw new IOException($"Diffraction: split FACE {j+1} or {i+1} along their intersection");
            }
            var a=face.Vertices[^1];
            foreach(var b in face.Vertices)
            {
                token.ThrowIfCancellationRequested();
                SplitRim(a,b,i,faces,result,token);
                a=b;
            }
        }
        return result.ToArray();
    }

    private static void SplitRim(Metres a,Metres b,int owner,PlaneFace[] faces,List<DiffractionEdge> result,
                                CancellationToken token)
    {
        var length=(b-a).Length;
        var axis=(b-a)*(1/length);
        var bounds=Extent.Of(a,b);
        var cuts=new List<double> { length };
        var adjacent=new List<int>();
        for(int i=0;i<faces.Length;i++)
        {
            var f=faces[i];
            if (i==owner || !f.Bounds.Overlaps(bounds)) continue;
            double da=f.Plane.Side(a),db=f.Plane.Side(b);
            if (Math.Abs(da)>E || Math.Abs(db)>E)
            {
                if (da*db<0)
                {
                    double t=length*da/(da-db);
                    if (f.Contains(a+axis*t)) cuts.Add(t);
                }
                continue;
            }

            // The plane contains this line. Cut at every entry or exit of
            // its polygon, including the ends of coincident boundary spans.
            adjacent.Add(i);
            var side=f.Plane.Normal.Cross(axis);
            var p=f.Vertices[^1];
            double d=side.Dot(p-a);
            foreach(var q in f.Vertices)
            {
                double h=side.Dot(q-a);
                if (Math.Abs(h)<=E) Cut(q);
                else if (Math.Abs(d)>E && d*h<0) Cut(p+(q-p)*(d/(d-h)));
                p=q; d=h;
            }
        }

        void Cut(Metres point)
        {
            double t=axis.Dot(point-a);
            if (t>E && t<length-E) cuts.Add(t);
        }

        cuts.Sort();
        double start=0;
        var radial=faces[owner].Plane.Normal.Cross(axis);
        radial*=1/radial.Length;
        var normal=axis.Cross(radial);
        var angles=new List<double>();
        foreach(double stop in cuts)
        {
            token.ThrowIfCancellationRequested();
            if (stop-start<=E) continue;
            var middle=a+axis*((start+stop)*.5);
            angles.Clear();
            angles.Add(0);
            bool emit=true;
            foreach(int i in adjacent)
            {
                var f=faces[i];
                if (!f.Contains(middle)) continue;
                if (OnRim(f,middle,out var dir))
                {
                    // Only the first boundary covering this open span owns it.
                    if (i<owner) { emit=false; break; }
                    Add(f.Plane.Normal.Cross(dir));
                }
                else
                {
                    // A shelf ending in a wall meets both halves of that wall.
                    var through=f.Plane.Normal.Cross(axis);
                    Add(through);
                    Add(through*(-1));
                }
            }
            if (emit)
            {
                angles.Sort();
                for(int i=0;i<angles.Count;i++)
                {
                    double from=angles[i];
                    double angle=(i+1==angles.Count ? Math.Tau : angles[i+1])-from;
                    // At pi/n the rigid image solution has zero edge term.
                    if (Math.Abs(Math.PI-Math.Round(Math.PI/angle)*angle)<1e-12) continue;
                    var r=radial*Math.Cos(from)+normal*Math.Sin(from);
                    result.Add(new(a+axis*start,a+axis*stop,r,axis.Cross(r),angle));
                }
            }
            start=stop;
        }

        void Add(Metres ray)
        {
            double angle=Math.Atan2(normal.Dot(ray),radial.Dot(ray));
            if (angle<0) angle+=Math.Tau;
            if (Math.Tau-angle<1e-12) return;
            foreach(double x in angles) if (Math.Abs(x-angle)<1e-12) return;
            angles.Add(angle);
        }
    }

    private static bool OnRim(PlaneFace f,Metres p,out Metres dir)
    {
        var a=f.Vertices[^1];
        foreach(var b in f.Vertices)
        {
            var side=b-a;
            if (Extent.Of(a,b).Contains(p) && (p-a).Cross(side).Length<=E*side.Length)
            {
                dir=side;
                return true;
            }
            a=b;
        }
        dir=default;
        return false;
    }

    // Visibility changes on the projected polygon rims. Crossing through
    // both interiors would introduce an unrepresented line of contact.
    private static bool CrossThrough(PlaneFace f,PlaneFace g)
    {
        if (!f.Bounds.Overlaps(g.Bounds)) return false;
        var axis=f.Plane.Normal.Cross(g.Plane.Normal);
        if (axis.Length<1e-12) return false;
        var hits=new List<Metres>();
        if (!Cut(f,g.Plane) || !Cut(g,f.Plane)) return false;
        hits.Sort((a,b)=>a.Dot(axis).CompareTo(b.Dot(axis)));
        for(int i=1;i<hits.Count;i++)
        {
            var a=hits[i-1]; var b=hits[i];
            if ((b-a).Length<=E) continue;
            var p=(a+b)*.5;
            if (f.Contains(p) && g.Contains(p) && !OnRim(f,p,out _) && !OnRim(g,p,out _)) return true;
        }
        return false;

        bool Cut(PlaneFace face,OrientedPlane plane)
        {
            bool plus=false,minus=false;
            var a=face.Vertices[^1];
            double x=plane.Side(a);
            foreach(var b in face.Vertices)
            {
                double y=plane.Side(b);
                if (y>E) plus=true;
                else if (y< -E) minus=true;
                if (Math.Abs(y)<=E) hits.Add(b);
                else if (Math.Abs(x)>E && x*y<0) hits.Add(a+(b-a)*(x/(x-y)));
                a=b; x=y;
            }
            return plus && minus;
        }
    }
}
