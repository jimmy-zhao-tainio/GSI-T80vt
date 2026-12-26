namespace T80.Acoustics;

// A circular barrel or spherical cap. The axis and crown define an orthonormal
// frame. There are no end plates, and no flat facets in the acoustic model.
internal sealed class CurvedPatch
{
    internal readonly Metres Center, Crown, Axis;
    internal readonly double Radius, HalfAngle, Length, SpanU, SpanV;
    private readonly Metres across;
    private readonly double sinHalf, cosHalf;
    private const double E=PlaneFace.Epsilon;

    internal CurvedPatch(Metres center, Metres crown, Metres axis,
        double radius, double halfAngle, double length)
    {
        if (!center.Finite || !(radius>0 && double.IsFinite(radius)) ||
            !(halfAngle>0 && halfAngle<=Math.PI/2) || !(length>=0 && double.IsFinite(length)))
            throw new IOException("Expected a finite centre, positive radius, half-angle up to 90 degrees and nonnegative length");

        static Metres Unit(Metres p)
        {
            double n=p.Length;
            if (!(n>1e-12 && double.IsFinite(n)))
                throw new IOException("Use nonzero, independent crown and axis directions");
            return p*(1/n);
        }

        Center=center;
        Crown=Unit(crown);
        across=Unit(Unit(axis).Cross(Crown));
        Axis=Crown.Cross(across);
        Radius=radius;
        HalfAngle=halfAngle;
        Length=length;
        (sinHalf,cosHalf)=Math.SinCos(halfAngle);
        SpanU=radius*halfAngle*(length==0?1:2);
        SpanV=length==0?Math.Tau*radius*sinHalf:length;
    }

    private Metres Radial(double angle)
    {
        var (s,c)=Math.SinCos(angle);
        return Crown*c+across*s;
    }

    // Unit-square parameter domain. Jacobian is in square metres.
    internal (Metres Point, Metres Inward, double Jacobian) Sample(double u,double v)
    {
        if (Length>0)
        {
            var n=Radial((2*u-1)*HalfAngle);
            return (Center+n*Radius+Axis*((v-.5)*Length),n*(-1),SpanU*SpanV);
        }
        var (sin,cos)=Math.SinCos(u*HalfAngle);
        var (y,x)=Math.SinCos(v*Math.Tau);
        var radial=Crown*cos+(Axis*x+across*y)*sin;
        return (Center+radial*Radius,radial*(-1),SpanU*(Math.Tau*Radius*sin));
    }

    // Clip a point already on the underlying sphere/cylinder by its rim.
    private bool Covers(Metres p)
    {
        double axial=p.Dot(Axis);
        if (Length>0 && Math.Abs(axial)>Length*.5+E) return false;
        double side=p.Dot(across);
        double lateral=Length>0?Math.Abs(side):Math.Sqrt(side*side+axial*axial);
        return p.Dot(Crown)*sinHalf>=lateral*cosHalf-E;
    }

    // A segment from the interior of a convex sphere or solid cylinder to
    // its boundary cannot intersect that same boundary again en route.
    internal bool Interior(Metres point)
    {
        var p=point-Center;
        if (Length>0) p-=Axis*p.Dot(Axis);
        return p.Dot(p)<Radius*Radius;
    }

    internal bool OnSurface(Metres point)
    {
        var p=point-Center;
        var radial=Length>0 ? p-Axis*p.Dot(Axis) : p;
        return Math.Abs(radial.Length-Radius)<=E && Covers(p);
    }

    // Solve against the full quadric before clipping. A tangent touches
    // without crossing. Leave a 10 nm open interval at either endpoint.
    internal bool Blocks(Metres a,Metres b)
    {
        var p=a-Center;
        var delta=b-a;
        double distance=delta.Length;
        if (distance<=2e-8) return false;
        double end=1e-8/distance;
        bool Hit(double t) => t>end && t<1-end && Covers(p+delta*t);
        var q=Length>0 ? p-Axis*p.Dot(Axis) : p;
        var d=Length>0 ? delta-Axis*delta.Dot(Axis) : delta;
        double d2=d.Dot(d);
        if (d2<=1e-28*distance*distance) return false;

        // Snap exact contacts before solving, particularly at shallow angles
        // where a tiny radial error can become a large error along the ray.
        double r2=Radius*Radius;
        double centre=-q.Dot(d)/d2;
        if (Math.Abs(q.Dot(q)-r2)<=1e-14*r2) return Hit(2*centre);
        var last=q+d;
        if (Math.Abs(last.Dot(last)-r2)<=1e-14*r2) return Hit(2*centre-1);
        var foot=q+d*centre;
        double gap2=r2-foot.Dot(foot);
        if (gap2<=1e-14*r2) return false;
        double span=Math.Sqrt(gap2/d2);
        return Hit(centre-span) || Hit(centre+span);
    }

    // Display only. Find section limits analytically, then draw each visible
    // interval separately so no line bridges disjoint sides of the arch.
    internal IEnumerable<(Metres A,Metres B)> Outline(double? height=null)
    {
        var lines=new List<(Metres,Metres)>();
        void Arc(double lo,double hi,Func<double,Metres> at)
        {
            int steps=(int)Math.Ceiling((hi-lo)*64/Math.PI);
            var p=at(lo);
            for(int i=1;i<=steps;i++)
            {
                var q=at(lo+(hi-lo)*i/steps);
                if ((p-q).Length>E) lines.Add((p,q));
                p=q;
            }
        }
        Metres Barrel(double angle,double t) => Center+Radial(angle)*Radius+Axis*t;
        double h=Length/2;
        if (height==null)
        {
            if (Length==0)
            {
                Arc(0,Math.Tau,a=>Sample(1,a/Math.Tau).Point);
                for(int i=0;i<4;i++) Arc(0,HalfAngle,a=>Sample(a/HalfAngle,i*.25).Point);
            }
            else
            {
                foreach(double t in new[]{-h,h}) Arc(-HalfAngle,HalfAngle,a=>Barrel(a,t));
                foreach(double a in new[]{-HalfAngle,0,HalfAngle}) lines.Add((Barrel(a,-h),Barrel(a,h)));
            }
            return lines;
        }

        double z=height.Value, dz=z-Center.Z;
        if (Length==0)
        {
            // A horizontal circle clipped by the cap's rim plane.
            if (Math.Abs(dz)>=Radius) return lines;
            double r=Math.Sqrt((Radius-dz)*(Radius+dz));
            double reach=r*Math.Sqrt(Crown.X*Crown.X+Crown.Y*Crown.Y);
            double cut=Radius*cosHalf-dz*Crown.Z;
            if (cut>reach+E) return lines;
            double phi=Math.Atan2(Crown.Y,Crown.X);
            double arc=cut<=-reach+E ? Math.PI : Math.Acos(Math.Min(1,cut/reach));
            Arc(phi-arc,phi+arc,a=>new(Center.X+r*Math.Cos(a),Center.Y+r*Math.Sin(a),z));
            return lines;
        }

        // Barrel height along each generator is affine. Intersections with
        // either end arc solve A cos(angle-phase) = constant.
        double phase=Math.Atan2(across.Z,Crown.Z);
        double scale=Radius*Math.Sqrt(Crown.Z*Crown.Z+across.Z*across.Z);
        var cuts=new List<double>();
        void Roots(double t)
        {
            double k=dz-t*Axis.Z;
            if (scale==0 || Math.Abs(k)>scale+E) return;
            double offset=Math.Acos(Math.Clamp(k/scale,-1,1));
            foreach(double angle in new[]{phase-offset,phase+offset})
            {
                double a=Math.IEEERemainder(angle,Math.Tau);
                if (Math.Abs(a)<=HalfAngle+1e-12 && cuts.All(b=>Math.Abs(a-b)>1e-12))
                    cuts.Add(a);
            }
        }
        if (Math.Abs(Axis.Z)*Length<=E)
        {
            Roots(0);
            foreach(double a in cuts) lines.Add((Barrel(a,-h),Barrel(a,h)));
        }
        else
        {
            cuts.Add(-HalfAngle);
            cuts.Add(HalfAngle);
            Roots(-h);
            Roots(h);
            cuts.Sort();
            double T(double a) => (dz-Radius*Radial(a).Z)/Axis.Z;
            for(int i=1;i<cuts.Count;i++)
                if (Math.Abs(T((cuts[i-1]+cuts[i])*.5))<=h+E)
                    Arc(cuts[i-1],cuts[i],a=>Barrel(a,T(a)));
        }
        return lines;
    }
}
