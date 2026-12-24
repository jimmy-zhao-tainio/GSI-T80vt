using DotCL;
using static DotCL.DotclHost;
using Complex = System.Numerics.Complex;

namespace T80.Lisp;

// One bounded refinement per call. Lisp supplies the acoustic paths (already
// registered to one clock), target, initial sections and stereo weighting.
// No sample alignment, routing decisions or preset I/O happen in this kernel.
internal sealed class RoomFit
{
    private const int Lo = 20, Hi = 160, Count = Hi - Lo + 1;
    private const double W = Math.PI / 48000;
    private static readonly double LogGain = Math.Log(10) / 40;
    private readonly record struct Channel(Complex[] Main, Complex[] Sub);
    private readonly record struct Bin(double Tan, double Target, double Weight, double Limit, Complex Rotation);
    private readonly record struct Section(int Side, int Index, bool AllPass);
    private readonly record struct Variable(double Scale, double Lower, double Upper, double Grid, double Penalty);
    private readonly List<Section> sections = [];
    private readonly List<Variable> variables = [];
    private readonly List<double> initial = [];
    private readonly Channel[] channels;
    private readonly Bin[] bins = new Bin[Count];
    private readonly CancellationToken token;
    private readonly double boost, stereo, corner;

    internal static void Install(Func<CancellationToken> cancellation) =>
        Register("%room-stereo-refine", args => new RoomFit(args, cancellation()).Refine());

    private static double Number(object? x, double lo, double hi)
    {
        double value = Numerics.Real(x);
        if (value < lo || value > hi) throw new ArgumentException($"ROOM expects {lo} to {hi}.");
        return value;
    }

    private static LispVector Spectrum(object? input) =>
        input is LispVector { Rank: 1, Length: Count } v ? v :
            throw new ArgumentException("Expected 141 values at 20..160 Hz.");

    private static Complex[] Pressure(object? input)
    {
        var vector = Spectrum(input);
        var values = new Complex[Count];
        for (int i = 0; i < Count; ++i)
        {
            values[i] = vector[i] switch
            {
                DoubleComplex z => new Complex(z.RealValue, z.ImagValue),
                BoxedComplex z => new Complex(Numerics.Real(z.Real), Numerics.Real(z.Imaginary)),
                var real => new Complex(Numerics.Real(real), 0)
            };
            if (!Complex.IsFinite(values[i]) || values[i].Magnitude > 1e15)
                throw new ArgumentException("Invalid pressure.");
        }
        return values;
    }

    internal RoomFit(object?[] args, CancellationToken token)
    {
        if (args.Length is not (9 or 10))
            throw new ArgumentException("Expected two main/sub pairs, target, two banks, boost, weight and optional crossover.");
        this.token = token;
        channels = [new(Pressure(args[0]), Pressure(args[1])), new(Pressure(args[2]), Pressure(args[3]))];
        var target = Spectrum(args[4]);
        boost = Math.Floor(Number(args[7], 0, 6) * 10) / 10;
        stereo = Number(args[8], 0, 10);
        corner = args.Length == 10 ? Number(args[9], 40, 160) : 80;
        AddBank(args[5], 0);
        AddBank(args[6], 1);

        // Weight bass and the crossover overlap. Discourage gain at modes
        // below the crossover, allowing more lift where the LPF rolls off.
        for (int i = 0; i < Count; ++i)
        {
            int hz = Lo + i;
            double f = hz * 80 / corner;
            double weight = Math.Pow(65d / hz, .65) * Interpolate(f,
                [(55, 1), (72, 1.15), (80, 1.45), (96, 1.55), (110, 1)]);
            double limit = Interpolate(f, [(31, 2.7), (42, 0), (65, 1.25), (83, 2.9), (98, 5.75)]);
            bins[i] = new(Math.Tan(W * hz), Number(target[i], -300, 300), weight,
                Math.Min(boost, limit), Complex.FromPolarCoordinates(1, Math.Tau * hz * .00025));
        }
    }

    private static double Interpolate(double f, ReadOnlySpan<(double Hz, double Value)> points)
    {
        var a = points[0];
        if (f <= a.Hz) return a.Value;
        foreach (var b in points[1..])
        {
            if (f <= b.Hz) return a.Value + (b.Value - a.Value) * (f - a.Hz) / (b.Hz - a.Hz);
            a = b;
        }
        return a.Value;
    }

    private void AddBank(object? input, int side)
    {
        if (input is not LispVector { Rank: 1, Length: <= 10 } bank)
            throw new ArgumentException("Use at most 10 sections per output.");
        for (int i = 0; i < bank.Length; i++)
        {
            if (bank[i] is not LispVector { Rank: 1, Length: 4 } item ||
                item[0] is not LispString { Value: "PK" or "APF" } type)
                throw new ArgumentException("Expected a PK or APF section with Hz, dB, Q.");
            double hz = Number(item[1], Lo, Hi), db = Number(item[2], -12, 6), q = Number(item[3], .5, 10);
            bool ap = type.Value == "APF";
            if (ap && db != 0) throw new ArgumentException("All-pass gain must be zero.");
            if (db > 0 && boost == 0) continue;
            sections.Add(new(side, variables.Count, ap));
            if (ap)
            {
                Add(hz, 3, Math.Max(Lo, Math.Round(corner * .54)), Math.Min(Hi, Math.Round(corner * 1.5)), 1, 0);
                Add(q, .5, .6, 5, .1, 1.9);
            }
            else
            {
                // Refine a cut, low lift, or crossover lift within its class.
                bool low = db > 0 && hz < Math.Max(30, corner * .44);
                double start = db <= 0 || low ? Lo : Math.Min(Hi - 1, Math.Round(corner * 1.1875));
                Add(hz, 3, start, low ? Math.Max(Lo + 1, Math.Round(corner * .36)) : Hi, 1, 0);
                Add(db, 3, db <= 0 ? -12 : 0, db <= 0 ? 0 : low ? Math.Min(3, boost) : boost, .1, .17 * .17);
                Add(q, 1, 1, low ? 2.4 : 10, .1, .13 * .13);
            }
        }

        void Add(double value, double scale, double min, double max, double grid, double penalty)
        {
            variables.Add(new(scale, min, max, grid, penalty));
            initial.Add(Math.Clamp(value, min, max));
        }
    }
    // Bilinear transform at b=tan(pi*f/Fs)/tan(pi*fc/Fs). Differentiating
    // log(H) lets the section derivatives add through the cascade. All
    // complex differentials below use d(log|z|) = Re(dz / z).
    private readonly record struct Filter(double Tan, double Slope, double A, double Q)
    {
        internal static Filter At(Section s, double[] x)
        {
            int k = s.Index;
            double t = Math.Tan(W * x[k]);
            return new(t, W * (t + 1 / t), s.AllPass ? 1 : Math.Exp(x[k + 1] * LogGain),
                x[k + (s.AllPass ? 1 : 2)]);
        }

        internal Complex Transfer(double tan, Section s, Span<Complex> derivative)
        {
            double b = tan / Tan;
            Complex u = new(0, Q * (b - 1 / b));
            Complex num = u + (s.AllPass ? -1 : A), den = u + 1 / A;
            if (!derivative.IsEmpty)
            {
                Complex diff = 1 / num - 1 / den;
                derivative[s.Index] = new Complex(0, -Q * (b + 1 / b) * Slope) * diff;
                if (!s.AllPass)
                    derivative[s.Index + 1] = LogGain * (A / num + (1 / A) / den);
                derivative[s.Index + (s.AllPass ? 1 : 2)] = u / Q * diff;
            }
            return num / den;
        }
    }

    private static double Db(double v) => 20 * Math.Log10(Math.Max(1e-15, v));

    private static Complex Inverse(Complex v) => v.Magnitude > 1e-15 ? 1 / v : Complex.Zero;

    private static double PressureLoss(Complex v, double target, double weight, out Complex slope)
    {
        // Saturate the influence of a deep notch and penalize peaks more.
        double db = Db(v.Magnitude) - target, t = db / 6;
        double residual = db > 0 ? 1.24 * db : 6 * Math.Asinh(t);
        slope = weight * residual * (db > 0 ? 1.24 : 1 / Math.Sqrt(1 + t * t)) * Inverse(v);
        return weight * residual * residual;
    }

    private double Loss(double[] x, double[]? gradient = null, bool final = false)
    {
        token.ThrowIfCancellationRequested();
        Span<Filter> filters = stackalloc Filter[sections.Count];
        for (int j = 0; j < sections.Count; ++j) filters[j] = Filter.At(sections[j], x);
        Span<Complex> derivatives = gradient is null ? [] : stackalloc Complex[x.Length];
        Span<Complex> h = stackalloc Complex[2], sub = stackalloc Complex[2],
                      sum = stackalloc Complex[2], adj = stackalloc Complex[2];
        double result = 0;
        for (int i = 0; i < Count; ++i)
        {
            var bin = bins[i];
            h.Fill(Complex.One);
            for (int j = 0; j < sections.Count; ++j)
            {
                var s = sections[j];
                h[s.Side] *= filters[j].Transfer(bin.Tan, s, derivatives);
            }
            for (int side = 0; side < 2; ++side)
            {
                sub[side] = channels[side].Sub[i] * h[side];
                sum[side] = channels[side].Main[i] + sub[side];
                result += PressureLoss(sum[side], bin.Target, bin.Weight, out adj[side]);
            }
            // Shared bass at equal drive. Include +/- 0.25 ms of reference
            // uncertainty so a fragile cancellation is not an optimum.
            for (int offset = -1; offset <= 1; ++offset)
            {
                var phase = offset < 0 ? bin.Rotation : offset > 0 ? Complex.Conjugate(bin.Rotation) : Complex.One;
                var both = .5 * (sum[0] + phase * sum[1]);
                result += PressureLoss(both, bin.Target, bin.Weight * stereo * (offset == 0 ? .52 : .24), out var d);
                adj[0] += .5 * d;
                adj[1] += .5 * phase * d;
            }
            for (int side = 0; side < 2; ++side)
            {
                double excess = Math.Max(0, Db(h[side].Magnitude) - bin.Limit);
                double available = channels[side].Main[i].Magnitude + sub[side].Magnitude;
                double cancel = Db(available) - Db(sum[side].Magnitude);
                result += 24 * excess * excess + .19 * cancel * cancel;
                adj[side] = adj[side] * sub[side] + 24 * excess + .19 * cancel *
                    (sub[side].Magnitude / Math.Max(1e-15, available) - sub[side] * Inverse(sum[side]));
            }
            if (gradient == null) continue;
            foreach (var s in sections)
                for (int k = s.Index; k < s.Index + (s.AllPass ? 2 : 3); ++k)
                    gradient[k] += (derivatives[k] * adj[s.Side]).Real / LogGain;
        }
        for (int k = 0; k < x.Length; ++k)
        {
            double p = variables[k].Penalty;
            result += p * x[k] * x[k];
            if (gradient != null) gradient[k] = (gradient[k] + 2 * p * x[k]) * variables[k].Scale;
        }
        // A rounded zero-gain section is not sent to the device.
        if (final)
            foreach (var s in sections)
                if (!s.AllPass && x[s.Index + 1] == 0)
                    result -= variables[s.Index + 2].Penalty * x[s.Index + 2] * x[s.Index + 2];
        return result;
    }

    // A projected BFGS step in scaled units. The inverse Hessian has at most
    // 60 rows. A line search can meet an active bound or a symmetric null;
    // restart along the projected gradient when the curvature is unusable.
    private double[] Minimize()
    {
        int n = variables.Count;
        double[] x = initial.ToArray(), g = new double[n], trial = new double[n],
                 direction = new double[n], step = new double[n], y = new double[n], hy = new double[n];
        double[,] inverse = new double[n, n];
        double loss = Loss(x, g);
        bool restart = true;
        for (int iteration = 0; iteration < 220; iteration++)
        {
            if (restart)
            {
                Array.Clear(inverse);
                for (int i = 0; i < n; i++) inverse[i, i] = .005;
            }
            for (int i = 0; i < n; i++)
            {
                var v = variables[i];
                y[i] = (x[i] <= v.Lower && g[i] > 0) || (x[i] >= v.Upper && g[i] < 0) ? 0 : g[i];
            }
            for (int i = 0; i < n; i++)
            {
                direction[i] = 0;
                for (int j = 0; j < n; j++) direction[i] -= inverse[i, j] * y[j];
                if (y[i] == 0) direction[i] = 0;
            }

            double improvement = 0;
            for (double alpha = 1; alpha >= 1e-8; alpha *= .5)
            {
                double slope = 0;
                for (int i = 0; i < n; i++)
                {
                    var v = variables[i];
                    trial[i] = Math.Clamp(x[i] + alpha * v.Scale * direction[i], v.Lower, v.Upper);
                    step[i] = (trial[i] - x[i]) / v.Scale;
                    slope += step[i] * g[i];
                }
                if (!double.IsFinite(slope) || slope >= 0) break;
                double next = Loss(trial);
                if (next > loss + .0001 * slope) continue;
                improvement = loss - next;
                break;
            }
            if (improvement <= 0)
            {
                if (restart) break;
                restart = true;
                continue;
            }

            (x, trial) = (trial, x);
            (y, g) = (g, y);
            Array.Clear(g);
            loss = Loss(x, g);
            if (improvement < loss * 1e-9) break;
            for (int i = 0; i < n; i++) y[i] = g[i] - y[i];
            double sy = 0, yy = 0;
            for (int i = 0; i < n; i++)
            {
                hy[i] = 0;
                for (int j = 0; j < n; j++) hy[i] += inverse[i, j] * y[j];
                sy += step[i] * y[i];
                yy += y[i] * hy[i];
            }
            restart = sy <= 1e-12 || !double.IsFinite(yy);
            if (restart) continue;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    inverse[i, j] += ((1 + yy / sy) * step[i] * step[j] - hy[i] * step[j] - step[i] * hy[j]) / sy;
        }
        return x;
    }

    private void LimitCascade(double[] x, int side)
    {
        var peaks = sections.Where(s => s.Side == side && !s.AllPass).ToArray();
        if (!peaks.Any(s => x[s.Index + 1] > 0)) return;
        // A narrow boost can peak between integer bins. Check a finer grid
        // beyond the measurement band as well, after all parameter rounding.
        var filters = new Filter[peaks.Length];
        for (int reduction = 0; reduction <= 60; ++reduction)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < peaks.Length; i++) filters[i] = Filter.At(peaks[i], x);
            bool pass = true;
            for (double hz = 1; hz < 24000; hz += hz <= Hi ? .1 : hz / 500)
            {
                double tan = Math.Tan(W * hz);
                Complex h = Complex.One;
                for (int i = 0; i < peaks.Length; i++) h *= filters[i].Transfer(tan, peaks[i], []);
                if (Db(h.Magnitude) <= (hz <= 31 ? Math.Min(boost, 3) : boost) + 1e-8) continue;
                pass = false;
                break;
            }
            if (pass) return;
            foreach (var s in peaks)
                if (x[s.Index + 1] > 0) x[s.Index + 1] = Math.Round(x[s.Index + 1] - .1, 1);
        }
        throw new ArithmeticException("Unable to keep this output within its boost limit.");
    }

    internal LispVector Refine()
    {
        var x = Minimize();
        for (int k = 0; k < x.Length; k++)
            x[k] = Math.Round(x[k], variables[k].Grid == 1 ? 0 : 1);
        double loss = Loss(x);
        for (int pass = 0; pass < 10; pass++)
        {
            double before = loss;
            for (int i = 0; i < x.Length; i++)
            {
                var v = variables[i];
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    double old = x[i], trial = Math.Round(old + sign * v.Grid, 1);
                    if (trial < v.Lower || trial > v.Upper) continue;
                    x[i] = trial;
                    double score = Loss(x);
                    if (score < loss) loss = score;
                    else x[i] = old;
                }
            }
            if (before == loss) break;
        }
        LimitCascade(x, 0);
        LimitCascade(x, 1);
        var banks = new List<LispObject>[] { [], [] };
        foreach (var s in sections)
        {
            int k = s.Index;
            if (!s.AllPass && x[k + 1] == 0) continue;
            banks[s.Side].Add(new LispVector([new LispString(s.AllPass ? "APF" : "PK"),
                Fixnum.Make((int)x[k]), new DoubleFloat(s.AllPass ? 0 : x[k + 1]),
                new DoubleFloat(x[k + (s.AllPass ? 1 : 2)])]));
        }
        return new LispVector([new LispVector(banks[0].ToArray()), new LispVector(banks[1].ToArray()),
            new DoubleFloat(Loss(x, final: true))]);
    }
}
