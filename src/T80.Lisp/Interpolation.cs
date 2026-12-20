using DotCL;
using MathNet.Numerics.Interpolation;

namespace T80.Lisp;

internal static class Interpolation
{
    internal static void Install()
    {
        DotclHost.Register("%linspace", a => Grid(Numerics.Real(a[0]), Numerics.Real(a[1]), ViSearch.Index(a[2])));
        DotclHost.Register("%interpolate", a => Sample(Numerics.Samples(a[0]), Numerics.Samples(a[1]),
            a[2], ViSearch.Index(a[3]) == 1));
    }

    private static double Between(double a, double b, double u) =>
        // The difference between opposite signs can overflow even at the midpoint.
        (a < 0) == (b < 0) ? a + u * (b - a) : (1 - u) * a + u * b;

    private static LispVector Grid(double start, double stop, int count)
    {
        if (count is < 2 or > Numerics.Limit)
            throw new ArgumentException("Expected between 2 and 1048576 samples.");
        var xs = new double[count];
        xs[0] = start;
        xs[^1] = stop;
        double last = count - 1;
        for (int i = 1; i < count - 1; i++) xs[i] = Between(start, stop, i / last);
        return Numerics.Vector(xs);
    }

    private static object Sample(double[] xs, double[] ys, object? query, bool pchip)
    {
        if (xs.Length < 2 || xs.Length != ys.Length)
            throw new ArgumentException("Expected at least two matching X and Y samples.");
        for (int i = 1; i < xs.Length; i++)
            if (xs[i] <= xs[i - 1]) throw new ArgumentException("Expected strictly increasing X samples.");

        // Fit once even for an unsorted batch. A two-knot PCHIP is linear.
        bool cubic = pchip && xs.Length > 2;
        bool wide = !cubic && !double.IsFinite(xs[^1] - xs[0]);
        IInterpolation curve = cubic
            ? CubicSpline.InterpolatePchipSorted(xs, ys)
            : LinearSpline.InterpolateSorted(xs, ys);

        double At(double x)
        {
            if (x < xs[0] || x > xs[^1]) throw new ArgumentException("Sample outside interpolation interval.");
            if (x == xs[^1]) return ys[^1];
            double y = curve.Interpolate(x);
            if (!wide && double.IsFinite(y)) return y;
            int k = Array.BinarySearch(xs, x);
            if (k >= 0) return ys[k];
            if (cubic) throw new ArithmeticException("Cubic coefficients outside floating-point range.");
            // Recover a representable linear blend if the width or fitted secant overflowed.
            int hi = ~k;
            double a = xs[hi - 1], b = xs[hi];
            double u = double.IsFinite(b - a) ? (x - a) / (b - a)
                : (x * .5 - a * .5) / (b * .5 - a * .5);
            return Between(ys[hi - 1], ys[hi], u);
        }

        if (query is null or Nil or LispVector { Length: 0 }) return Numerics.Vector([]);
        if (query is not (Cons or LispVector)) return At(Numerics.Real(query));
        var samples = Numerics.Samples(query);
        for (int i = 0; i < samples.Length; i++) samples[i] = At(samples[i]);
        return Numerics.Vector(samples);
    }
}
