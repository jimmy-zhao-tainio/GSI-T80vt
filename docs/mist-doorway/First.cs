using T80.Acoustics;
using static System.Math;

internal sealed partial class Doorway
{
    private readonly StudioField field;
    private readonly Radiator src;
    private readonly Metres S;
    private Metres Floor => new(S.X, S.Y, -S.Z);
    internal const double c = 343, fs = 48000, H = 1.30, plane = 4.4, low = 1.9, high = 3.3, top = 2.1;
    internal const int frame = 710;
    public Doorway()
    {
        using var r = new StreamReader(typeof(Doorway).Assembly.GetManifestResourceStream("scene")!);
        field = StudioScene.Read(r.ReadToEnd()).Field;
        src = field.Sources.Single();
        S = src.Position;
        LocateImages();
    }

    // Eight-point Gauss-Legendre on each subinterval.
    private static readonly (double x, double w)[] nodes = [
        (-.9602898564975363, .1012285362903763), (-.7966664774136267, .2223810344533745),
        (-.5255324099163290, .3137066458778873), (-.1834346424956498, .3626837833783620),
        (.1834346424956498, .3626837833783620), (.5255324099163290, .3137066458778873),
        (.7966664774136267, .2223810344533745), (.9602898564975363, .1012285362903763)
    ];

    double Geo(Metres p, int frame) => field.At(p, frame / fs).Pressure;

    // Finite edge integral. z runs along the edge. Angle zero points
    // into the sheet. Source and receiver share one side at the screen
    // and occupy opposite sides at the jambs. Air angle 2pi, nu = 1/2.
    double Edge(Metres p, int edge, int frame, int step, Metres? image = null, double? start = null, double? stop = null)
    {
        var S0 = image ?? S;
        bool vertical = edge < 2;
        double origin = edge == 0 ? low : edge == 1 ? high : top, side = edge == 0 ? -1 : 1;
        double a = plane - S0.X, b = p.X - plane;
        double u = side * ((vertical ? S0.Y : S0.Z) - origin), w = side * ((vertical ? p.Y : p.Z) - origin);
        double zs = vertical ? S0.Z : S0.Y, zr = vertical ? p.Z : p.Y;
        if (edge >= 3)
        {
            vertical = edge != 5;
            origin = edge == 3 ? FarX : edge == 4 ? TipX : TipHeight;
            side = edge == 3 ? 1 : -1;
            a = S0.Y - TipY; b = TipY - p.Y;
            u = side * ((vertical ? S0.X : S0.Z) - origin); w = side * ((vertical ? p.X : p.Z) - origin);
            zs = vertical ? S0.Z : S0.X; zr = vertical ? p.Z : p.X;
        }
        double rs = Sqrt(a * a + u * u), rr = Sqrt(b * b + w * w);
        double r0 = Sqrt((rs + rr) * (rs + rr) + (zs - zr) * (zs - zr));
        double n0 = frame - fs * r0 / c;
        if (n0 <= 0) return 0;
        double theta = Atan2(a, u), phi = b < 0 ? Atan2(-b, w) : 2 * PI - Atan2(b, w);
        double V(double z) => .25 * (Asinh((z - zs) / rs) + Asinh((z - zr) / rr));
        double lo = V(start ?? (vertical ? 0 : low)), hi = V(stop ?? (vertical ? top : high));
        double Vspan(double n)
        {
            double extra = c * n / fs;
            return .5 * Asinh(Sqrt(extra * (2 * r0 + extra) / (4 * rs * rr)));
        }
        double vMax = Vspan(n0), vMin = n0 > 125 ? Vspan(n0 - 125) : 0;
        if (hi < -vMax || lo > vMax || (lo >= -vMin && hi <= vMin)) return 0;
        double Q(double d) => IEEERemainder(d, 4 * PI) * .25;
        var q1 = Q(PI + theta + phi); var q2 = Q(PI + theta - phi);
        var q3 = Q(PI - theta + phi); var q4 = Q(PI - theta - phi);
        double s1 = Sin(q1), s2 = Sin(q2), s3 = Sin(q3), s4 = Sin(q4);
        double h1 = s1 * Cos(q1), h2 = s2 * Cos(q2), h3 = s3 * Cos(q3), h4 = s4 * Cos(q4);
        double onset = src.Drive.At(n0) / r0;
        // v = eta_signed / 4. In v coordinates, distance L is even and
        // dz/(m*l) = 4 dv/L. Subtract the onset to isolate the singular part.
        double Part(double left, double right)
        {
            left = Max(left, vMin); right = Min(right, vMax);
            if (right <= left) return 0;
            double Primitive(double v)
            {
                double t = Tanh(v);
                double K(double q) => Abs(q) < 1e-14 ? 0 : Atan(t / Tan(q));
                return K(q1) + K(q2) + K(q3) + K(q4);
            }
            double sum = onset == 0 ? 0 : onset * (Primitive(right) - Primitive(left));
            double Length(double v) { double l = Sinh(2 * v); return Sqrt(r0 * r0 + 4 * rs * rr * l * l); }
            int parts = Max(1, (int)Ceiling((Length(right) - Length(left)) * fs / c / step));
            double width = (right - left) / parts;
            for (int i = 0; i < parts; i++)
            {
                double mid = left + (i + .5) * width;
                foreach (var (x, wt) in nodes)
                {
                    double v = mid + .5 * x * width;
                    double A = Sinh(v); double U = A * A;
                    double beta = h1 / (s1 * s1 + U) + h2 / (s2 * s2 + U) + h3 / (s3 * s3 + U) + h4 / (s4 * s4 + U);
                    double l = Sqrt(r0 * r0 + 16 * rs * rr * U * (1 + U));
                    sum += .5 * width * wt * beta * (src.Drive.At(frame - l * fs / c) / l - onset);
                }
            }
            return sum;
        }
        return -(Part(lo, hi) + Part(-hi, -lo)) / (2 * PI);
    }
}
