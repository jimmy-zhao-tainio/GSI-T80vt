using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class Calculus
{
    internal static void Install(Func<CancellationToken> token)
    {
        Register("%integrate", a => Integrate((LispFunction)a[0]!, Numerics.Real(a[1]), Numerics.Real(a[2]),
            Numerics.Real(a[3]), ViSearch.Index(a[4]), token()));
        Register("%rk4", a => RungeKutta((LispFunction)a[0]!, a[1], Numerics.Real(a[2]), Numerics.Real(a[3]),
            ViSearch.Index(a[4]), token()));
    }

    private static double Finite(double x) => double.IsFinite(x) ? x :
        throw new ArithmeticException("Calculation outside double precision range.");

    private static double Integrate(LispFunction fn, double a, double b, double tolerance, int depth,
        CancellationToken token)
    {
        if (depth > 30 || tolerance <= 0) throw new ArgumentException("Expected positive tolerance and max-depth 0 to 30.");
        if (a == b) return 0;
        int budget = 262_145;
        double Sample(double x)
        {
            token.ThrowIfCancellationRequested();
            if (--budget < 0) throw new ArithmeticException("Integration sample limit reached.");
            return Numerics.Real(MultipleValues.Primary(fn.Invoke1(new DoubleFloat(x))));
        }

        static double Panel(double dx, double l, double m, double r) =>
            Finite(dx * (l / 6 + m * (2d / 3) + r / 6));

        // Pass both endpoints and the midpoint down the tree. Each Simpson
        // refinement needs just two new calls to the user's integrand.
        double Refine(double x, double m, double y, double fx, double fm, double fy,
            double whole, double tol, int remaining)
        {
            double l = x + (m - x) / 2, r = m + (y - m) / 2;
            if (l == x || l == m || r == m || r == y)
                throw new ArithmeticException("Integration interval below double precision.");
            double fl = Sample(l), fr = Sample(r);
            double left = Panel(m - x, fx, fl, fm), right = Panel(y - m, fm, fr, fy);
            double fine = Finite(left + right), correction = (fine - whole) / 15;
            if (Math.Abs(correction) <= tol) return Finite(fine + correction);
            if (remaining == 0) throw new ArithmeticException("Integration did not converge.");
            return Finite(Refine(x, l, m, fx, fl, fm, left, tol / 2, remaining - 1) +
                Refine(m, r, y, fm, fr, fy, right, tol / 2, remaining - 1));
        }

        double span = Finite(b - a), mid = a + span / 2;
        double fa = Sample(a), center = Sample(mid), fb = Sample(b);
        return Refine(a, mid, b, fa, center, fb, Panel(span, fa, center, fb), tolerance, depth);
    }

    private static LispVector RungeKutta(LispFunction fn, object? initial, double a, double b, int steps,
        CancellationToken token)
    {
        if (initial is LispVector { Rank: not 1 })
            throw new ArgumentException("Expected a scalar or vector initial state.");
        bool system = initial is LispVector;
        int width = initial is LispVector v ? v.Length : 1;
        if (steps < 1 || width < 1 || (steps + 1L) * (width + 1L) > Numerics.Limit)
            throw new ArgumentException("Expected positive steps and at most 1048576 output scalars including times.");

        double[] y = system ? Numerics.Samples(initial) : [Numerics.Real(initial)];
        var states = new LispObject[steps + 1];
        var times = new double[steps + 1];
        double h = Finite(b - a) / steps;
        var work = new double[width];
        var k1 = new double[width];
        var k2 = new double[width];
        var k3 = new double[width];
        var k4 = new double[width];

        LispObject State(double[] data) => system ? Numerics.Vector(data) : new DoubleFloat(data[0]);

        // Reuse stage storage, but never let a mutable Lisp argument alias a saved sample.
        void Slope(double x, double[] state, double[] output)
        {
            token.ThrowIfCancellationRequested();
            var value = MultipleValues.Primary(fn.Invoke2(new DoubleFloat(x), State(state)));
            if (!system) output[0] = Numerics.Real(value);
            else
            {
                if (value is not LispVector vector || vector.Rank != 1 || vector.Length != width)
                    throw new ArgumentException("Derivative must match the initial state dimension.");
                for (int j = 0; j < width; j++) output[j] = Numerics.Real(vector[j]);
            }
        }

        void Shift(double[] slope, double scale)
        {
            for (int j = 0; j < width; j++) work[j] = Finite(y[j] + scale * slope[j]);
        }

        times[0] = a;
        states[0] = State(y);
        for (int i = 1; i <= steps; i++)
        {
            double x = times[i - 1], next = i == steps ? b : a + i * h;
            double dt = next - x, mid = x + dt / 2;
            if (a != b && (mid == x || mid == next))
                throw new ArithmeticException("Runge-Kutta step below double precision.");
            Slope(x, y, k1);
            Shift(k1, dt / 2);
            Slope(mid, work, k2);
            Shift(k2, dt / 2);
            Slope(mid, work, k3);
            Shift(k3, dt);
            Slope(next, work, k4);
            for (int j = 0; j < width; j++)
                y[j] = Finite(y[j] + dt * (k1[j] / 6 + k2[j] / 3 + k3[j] / 3 + k4[j] / 6));
            times[i] = next;
            states[i] = State(y);
        }
        return new LispVector(new LispObject[] { new LispVector(states), Numerics.Vector(times) });
    }
}
