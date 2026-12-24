using T80.Acoustics;
using static System.Math;

// Two parallel finite edges, both thin rigid sheets. See README for coordinates. The gap between edges is free air.
internal sealed partial class Doorway
{
    internal const double FarX = 1.5, TipX = 3.30, TipY = 1.12, TipHeight = 1.82;
    internal static double Boundary(double x, double jamb = low, double end = TipX) =>
        TipY + (x - end) * (jamb - TipY) / (plane - end);

    // Divide beta by the coordinate Jacobian's (1-t^2) denominator.
    // t=tanh(eta/4). Each of the four factors has a known primitive.
    private readonly struct Term(double angle)
    {
        private readonly double s = Abs(Sin(angle)) < 1e-14 ? 0 : Sin(angle);
        private readonly double k = Cos(angle);
        internal double At(double t2) => s == 0 ? 0 : s * k / (s * s + k * k * t2);
        internal double Integral(double t) => Abs(s) < 1e-14 ? 0 : Atan(t * k / s);
    }

    private readonly struct Directivity(double a, double b)
    {
        private readonly Term f1 = new((PI + a + b) / 4);
        private readonly Term f2 = new((PI + a - b) / 4);
        private readonly Term f3 = new((PI - a + b) / 4);
        private readonly Term f4 = new((PI - a - b) / 4);
        internal double Weight(double t2) => f1.At(t2) + f2.At(t2) + f3.At(t2) + f4.At(t2);
        internal double Primitive(double t) => f1.Integral(t) + f2.Integral(t) + f3.Integral(t) + f4.Integral(t);
    }

    // Isolate only the switching vertical rim. At the exact crossing use
    // the symmetric limit, consistent with the pole's principal value.
    internal double Rim(Metres p, double jamb = low, bool farEnd = false)
    {
        double end = farEnd ? FarX : TipX;
        int edge = farEnd ? 3 : 4;
        double clearance = Min(p.Y - Boundary(p.X, jamb, end), Boundary(p.X, high, end) - p.Y);
        if (clearance < -1e-13) return 0;
        double g = Edge(p, edge, frame, 1, S, 0, TipHeight) + Edge(p, edge, frame, 1, Floor, 0, TipHeight);
        return clearance > 1e-13 ? g : .5 * g;
    }

    internal double Pairs(Metres p, int refine = 2) =>
        Twice(p, low, refine) + Twice(p, low, refine, true)
        + Twice(p, high, refine) + Twice(p, high, refine, true);

    internal double Twice(Metres p, double jamb = low, int refine = 6, bool farEnd = false)
    {
        // a, b and d are horizontal radii. For a fixed first height z,
        // m, n and l are the physical leg lengths from S to E, E to J
        // and J to the receiver. The incident angle at E changes with
        // the source image. The outgoing elevation changes with J.
        double ex = farEnd ? FarX : TipX;
        double sx = ex - S.X, sy = S.Y - TipY;
        double bx = plane - ex, by = jamb - TipY;
        double dx = p.X - plane, dy = p.Y - jamb;
        double a = Sqrt(sx * sx + sy * sy), b = Sqrt(bx * bx + by * by), d = Sqrt(dx * dx + dy * dy);
        double range = frame * c / fs;
        if (a + b + d >= range) return 0;
        double screenDirection = farEnd ? 1 : -1, jambDirection = jamb == high ? 1 : -1;
        var first = new Directivity(Atan2(sy, -sx * screenDirection), Atan2(by, bx * screenDirection));
        double incoming = Atan2(bx, -by * jambDirection), outgoing = 2 * PI - Atan2(dx, dy * jambDirection);
        var last = new Directivity(incoming, outgoing);
        double width = Min(.025 / refine, Max(1e-14, Abs((PI + incoming - outgoing) / 4)));
        double order2 = 0;
        for (int image = 0; image < 2; image++)
        {
            double zs = image == 0 ? S.Z : -S.Z;
            if (Pow(a + b + d, 2) + Pow(zs - p.Z, 2) >= range * range) continue;
            int panels = 14 * refine;
            double half = TipHeight / (2 * panels);
            for (int j = 0; j < panels; j++)
                foreach (var (x, wt) in nodes)
                    order2 += wt * half * Inner((2 * j + 1 + x) * half, zs);
        }
        // (-1/8pi) on E and (-1/2pi) on J after substitution.
        return order2 / (16 * PI * PI);

        double Inner(double z, double zs)
        {
            double m = Sqrt(a * a + (z - zs) * (z - zs));
            double delta = p.Z - z, min2 = (b + d) * (b + d) + delta * delta;
            if (m + Sqrt(min2) >= range) return 0;
            // t is signed. z2 is the integration height on the jamb.
            double T(double z2) => Tanh(.25 * (Asinh((z2 - z) / b) + Asinh((z2 - p.Z) / d)));
            double limit = Tanh(.5 * Asinh(Sqrt(((range - m) * (range - m) - min2) / (4 * b * d))));
            double begin = Max(-limit, T(0)), end = Min(limit, T(top));
            if (begin >= end) return 0;
            double F(double t)
            {
                double t2 = t * t, h = 1 - t2, h2 = h * h;
                // L=n+l. Recover the elevation of the middle leg at E
                // from the SAME integration point as the direction at J.
                double extra = 8 * d * t2 / h2;
                double D2 = (b + d) * (b + d) + 2 * b * extra, L = Sqrt(D2 + delta * delta);
                double P = b + d + extra, Q = 4 * d * t * (1 + t2) / h2;
                double cosh = (P * L + Q * delta) / D2, sinh = (P * delta + Q * L) / D2;
                double coshEta = (m * cosh - (z - zs) * sinh) / a;
                double halfCosh = Sqrt(.5 * (1 + coshEta));
                double u2 = (halfCosh - 1) / (halfCosh + 1);
                return (1 - u2) * first.Weight(u2) * src.Drive.At(frame - (m + L) * fs / c) / L;
            }
            // Only the constant part of F experiences the whole pole.
            // Integrate this part exactly, including both finite ends.
            double center = F(0);
            double result = center * (last.Primitive(end) - last.Primitive(begin));
            // The remaining narrow part is small but not flat. Grow
            // panels outward from the peak, on both sides separately.
            for (int sign = -1; sign <= 1; sign += 2)
            {
                double stop = sign > 0 ? end : -begin;
                double from = Max(0, sign > 0 ? begin : -end);
                double step = width;
                while (from < stop)
                {
                    double to = Min(stop, from + step);
                    double h = .5 * (to - from);
                    foreach (var (x, wt) in nodes)
                    {
                        double t = sign * (from + h * (1 + x));
                        result += h * wt * last.Weight(t * t) * (F(t) - center);
                    }
                    from = to;
                    step = Min(.025 / refine, step * 3);
                }
            }
            return result / m;
        }
    }
}
