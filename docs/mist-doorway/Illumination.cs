using T80.Acoustics;
using static System.Math;

// Geometry-specific visibility for the 14.792 ms horizontal section.
// Edge numbers: lower and upper jamb, lintel, screen left, right, top.
internal sealed partial class Doorway
{
    // Source and receiver share one side of the screen. Clip the screen
    // rims to the portion visible from the receiver through the doorway.
    double Screen(Metres p)
    {
        if (p.Y <= low) return 0;
        double Cross(double y) => plane - (p.X - plane) * (y - TipY) / (p.Y - y);
        double left = p.Y > high ? Cross(high) : double.NegativeInfinity, right = Cross(low);
        double s = Rim(p) + Rim(p, low, true);
        double start = Max(FarX, left), stop = Min(right, TipX);
        if (stop > start)
        {
            s += Edge(p, 5, frame, 1, S, start, stop);
            s += Edge(p, 5, frame, 1, Floor, start, stop);
        }
        return s;
    }
    double Direct(Metres p) => Edge(p, 0, frame, 1) + Edge(p, 1, frame, 1) + Edge(p, 2, frame, 1);
    // Both floor and ceiling illumination are unobstructed for the three edges.
    // Their rays remain in y = [1.9,3.3], between the screen and shelf.
    double Bounce(Metres p)
    {
        double val = 0;
        for (int k = 0; k < 3; k++)
        {
            val += Edge(p, k, frame, 1, new(S.X, S.Y, -S.Z));
            val += Edge(p, k, frame, 1, new(S.X, S.Y, 2 * field.Box.Z - S.Z));
        }
        return val;
    }
    // The faces in THIS specimen meet on polygon rims, never cutting through
    // one another. Partition a rim at projections of every unfolded polygon
    // edge, then use MIST's specular backtrace for each open interval.
    private readonly List<(Metres image, int edge, double from, double to)> incident = [];
    private void LocateImages()
    {
        var world = field.World!;
        for (int j = 0; j < 3; j++)
        {
            double z0 = j < 2 ? 0 : low, z1 = j < 2 ? top : high;
            Metres Rim(double q) => new(plane, j == 2 ? q : j == 0 ? low : high, j == 2 ? top : q);
            var A = Rim(z0); var B = Rim(z1);
            foreach (var beam in world.Beams(src.Position, default))
            {
                var I = beam.Image;
                if (I.X >= plane - 1e-8 || Extent.Of(A, B).DistanceSquared(I) > Pow(c * frame / fs, 2)) continue;
                if (beam.Wall == null || beam.Parent!.Wall == null && Abs(I.X - S.X) < 1e-10 && Abs(I.Y - S.Y) < 1e-10) continue;
                var knots = new SortedSet<double> { z0, z1 };
                var a = A; var b = B;
                for (var leg = beam; leg != null; leg = leg.Parent)
                {
                    var i = leg.Image;
                    foreach (var f in world.Faces)
                    {
                        void Split(double l, double r) { if (l * r < 0) knots.Add(z0 + (z1 - z0) * l / (l - r)); }
                        Split(f.Plane.Side(a), f.Plane.Side(b));
                        Split(f.Plane.Normal.Dot(a - i), f.Plane.Normal.Dot(b - i));
                        var last = f.Vertices[^1];
                        foreach (var v in f.Vertices)
                        {
                            var n = (last - i).Cross(v - i);
                            Split(n.Dot(a - i), n.Dot(b - i));
                            last = v;
                        }
                    }
                    if (leg.Wall == null) break;
                    a = leg.Wall.Plane.Mirror(a);
                    b = leg.Wall.Plane.Mirror(b);
                }
                var runs = new List<(double l, double r)>();
                bool Valid(double z) => beam.Admits(Rim(z)) && world.Visible(beam, Rim(z));
                double left = z0;
                foreach (double right in knots)
                {
                    if (right - left < 1e-10) continue;
                    if (Valid((left + right) * .5))
                    {
                        if (runs.Count > 0 && runs[^1].r == left) runs[^1] = (runs[^1].l, right);
                        else runs.Add((left, right));
                    }
                    left = right;
                }
                for (int k = 0; k < 200; k++)
                {
                    double z = z0 + (k + .378) / 200 * (z1 - z0);
                    if (Valid(z) != runs.Any(run => run.l <= z && z <= run.r)) throw new Exception("visibility");
                }
                foreach (var run in runs)
                {
                    if (Extent.Of(Rim(run.l), Rim(run.r)).DistanceSquared(I) > Pow(c * frame / fs, 2)) continue;
                    incident.Add((I, j, run.l, run.r));
                }
            }
        }
    }
    double OtherReflections(Metres p)
    {
        double sum = 0;
        foreach (var v in incident) sum += Edge(p, v.edge, frame, 1, v.image, v.from, v.to);
        return sum;
    }

    internal (double specular, double direct, double reflected, double screen) Layers(Metres p) =>
        (Geo(p, frame), Direct(p), Bounce(p) + OtherReflections(p), Screen(p));
}
