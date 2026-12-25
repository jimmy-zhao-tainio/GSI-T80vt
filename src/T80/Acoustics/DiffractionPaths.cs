using static System.Math;

namespace T80.Acoustics;

// One finite diffraction, any number of specular contacts on either leg.
// Compile illumination once. A receiver traces reciprocal beams, then
// pairs only the intervals of a sector seen from both directions.
internal sealed class DiffractionPaths(PlanarWorld world,int rate,double duration)
{
    internal readonly record struct Polar(double Radius,double Axial,double Angle);
    private readonly record struct Incident(Polar Source,double From,double To);
    private sealed class Sector(DiffractionEdge edge)
    {
        internal readonly DiffractionEdge Edge=edge;
        internal readonly double Length=(edge.B-edge.A).Length;
        internal readonly Extent Bounds=Extent.Of(edge.A,edge.B);
        internal readonly List<Incident> Rays=[];
        internal double Minimum=double.PositiveInfinity;
        internal Metres Point(double z) => Edge.A+(Edge.B-Edge.A)*(z/Length);

        internal bool Locate(Metres image,out Polar p)
        {
            var d=image-Edge.A;
            double x=d.Dot(Edge.Radial),y=d.Dot(Edge.Normal);
            double angle=Atan2(y,x);
            if (angle<0) angle+=Tau;
            p=new(Sqrt(x*x+y*y),d.Dot(Edge.B-Edge.A)/Length,angle);
            // Points on the axis outside a finite segment have zero
            // diffracted pressure in the axial limit. Points on the
            // segment itself are excluded with the supporting surfaces.
            return p.Radius>1e-12 && angle<=Edge.Angle+1e-12;
        }
    }

    private sealed record Plan(Sector[] Sectors,double Minimum);
    private readonly Dictionary<Metres,Plan> plans=[];
    private DiffractionEdge[]? edges;

    private Plan Illuminate(Metres source,CancellationToken token)
    {
        lock(plans)
        {
            if (plans.TryGetValue(source,out var ready)) return ready;
            token.ThrowIfCancellationRequested();
            edges??=DiffractionEdge.Build(world.Faces,token);
            var beams=world.Beams(source,token);
            var sectors=new List<Sector>();
            double minimum=double.PositiveInfinity;
            double range=duration*StudioField.C;
            var trace=new Visibility(world);
            foreach (var edge in edges)
            {
                var sector=new Sector(edge);
                foreach(var beam in beams)
                {
                    token.ThrowIfCancellationRequested();
                    if (sector.Bounds.DistanceSquared(beam.Image)>=range*range ||
                        !sector.Locate(beam.Image,out var s) || !trace.Find(sector,beam,token)) continue;
                    foreach (var (lo,hi) in trace.Visible)
                    {
                        double dz=s.Axial-Clamp(s.Axial,lo,hi);
                        double shortest=Sqrt(s.Radius*s.Radius+dz*dz);
                        if (shortest>=range) continue;
                        sector.Minimum=Min(sector.Minimum,shortest);
                        sector.Rays.Add(new(s,lo,hi));
                    }
                }
                if (sector.Rays.Count==0) continue;
                sectors.Add(sector);
                minimum=Min(minimum,sector.Minimum);
            }
            return plans[source]=new(sectors.ToArray(),minimum);
        }
    }

    // A null kernel evaluates a probe at the requested time. A non-null
    // kernel deposits all delays for later convolution with any excitation.
    internal double Evaluate(Radiator source,Metres point,double time,CancellationToken token,
                             double[]? kernel=null,bool integral=false)
    {
        double range=StudioField.C*(time-source.Delay);
        if (range<=0 || (point-source.Position).Length>=range) return 0;
        var plan=Illuminate(source.Position,token);
        if (range<=plan.Minimum) return 0;
        var trace=new Visibility(world);
        var sum=new DiffractionIntegral(rate,source,time,kernel,integral,token);
        foreach (var receiver in world.Reverse(point,range-plan.Minimum,token))
        {
            token.ThrowIfCancellationRequested();
            foreach (var sector in plan.Sectors)
            {
                double remaining=range-sector.Minimum;
                if (remaining<=0 || sector.Bounds.DistanceSquared(receiver.Image)>=remaining*remaining ||
                    !receiver.MayReach(sector.Edge.A,sector.Edge.B) ||
                    !sector.Locate(receiver.Image,out var p) || !trace.Find(sector,receiver,token)) continue;
                foreach (var ray in sector.Rays)
                {
                    var s=ray.Source;
                    double r=s.Radius+p.Radius,z=s.Axial-p.Axial;
                    if (r*r+z*z>=range*range) continue;
                    foreach (var (a,b) in trace.Visible)
                    {
                        double lo=Max(a,ray.From),hi=Min(b,ray.To);
                        if (hi>lo) sum.Add(sector.Edge.Angle,s,p,lo,hi);
                    }
                }
            }
        }
        return sum.Value;
    }

    // A face can clip an arbitrary part of an edge, including a hole between
    // two blocked ends. Subdivide only at geometric events. The midpoint
    // classifies an open interval, it is not a pressure quadrature point.
    private sealed class Visibility(PlanarWorld world)
    {
        private readonly List<double> splits=new(32);
        internal readonly List<(double From,double To)> Visible=new(4);

        internal bool Find(Sector sector,Beam beam,CancellationToken token)
        {
            var a=sector.Edge.A;
            var b=sector.Edge.B;
            if (beam.Wall is { } w && w.Plane.Side(a)*Sign(beam.ImageSide)>=-PlaneFace.Epsilon &&
                                      w.Plane.Side(b)*Sign(beam.ImageSide)>=-PlaneFace.Epsilon) return false;
            Visible.Clear();
            splits.Clear();
            splits.Add(sector.Length);
            for (var leg=beam;leg!=null;leg=leg.Parent)
            {
                token.ThrowIfCancellationRequested();
                var i=leg.Image;
                var ab=Extent.Of(a,b);
                var extent=new Extent(Extent.Of(ab.Lo,i).Lo,Extent.Of(ab.Hi,i).Hi);
                foreach (var f in world.Faces)
                {
                    if (!f.Bounds.Overlaps(extent)) continue;
                    Split(f.Plane.Side(a),f.Plane.Side(b));
                    Split(f.Plane.Normal.Dot(a-i),f.Plane.Normal.Dot(b-i));
                    var last=f.Vertices[^1];
                    foreach (var v in f.Vertices)
                    {
                        var n=(last-i).Cross(v-i);
                        Split(n.Dot(a-i),n.Dot(b-i));
                        last=v;
                    }
                }
                if (leg.Wall==null) break;
                a=leg.Wall.Plane.Mirror(a);
                b=leg.Wall.Plane.Mirror(b);
            }
            splits.Sort();
            double left=0;
            foreach(double right in splits)
            {
                if (right-left<1e-11) continue;
                var p=sector.Point((left+right)*.5);
                if (beam.Admits(p) && world.Visible(beam,p))
                {
                    if (Visible.Count>0 && Visible[^1].To==left) Visible[^1]=(Visible[^1].From,right);
                    else Visible.Add((left,right));
                }
                left=right;
            }
            return Visible.Count>0;

            void Split(double l,double r)
            {
                if (l*r<0) splits.Add(sector.Length*l/(l-r));
            }
        }
    }
}
