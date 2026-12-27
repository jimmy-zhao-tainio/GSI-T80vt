using System.Numerics;

namespace T80.Audio;

internal sealed record ModeFit(bool Conclusive, string Reason, DecayMode[] Modes, double DelayMs,
    double Direct, double ResidualDb, ModeBin[] Bins);

internal readonly record struct ModeBin(double Hz, Complex Measured, Complex Predicted, double DrivePower);

internal readonly record struct DecayMode(double Hz, double Alpha, double Amplitude, double Phase,
    double HzSpread, double AlphaSpread)
{
    internal double TauMs => 1000 / Alpha;
    internal double DbPerSecond => -20 * Math.Log10(Math.E) * Alpha;
    internal double T60Ms => 3000 * Math.Log(10) / Alpha;
}

// The input boundary is intentional. No scene, path list, arrival marker,
// deconvolved impulse, waterfall or other source of simulation truth.
internal static class ModeInference
{
    private static double Dot(Complex a, Complex b) => a.Real * b.Real + a.Imaginary * b.Imaginary;
    private static double Power(Complex a) => Dot(a, a);
    private static Complex Rotate(double angle) => Complex.FromPolarCoordinates(1, angle);
    private static ModeFit Unknown(string why) => new(false, why, [], double.NaN, double.NaN, double.NaN, []);

    internal static ModeFit Estimate(float[] excitation, float[] recording, int rate,
        MicCalibration? calibration = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rate is < 8000 or > 192000 || excitation.Length < rate || recording.Length < excitation.Length ||
            recording.Length > 2097152 || excitation.Any(v => !float.IsFinite(v)) ||
            recording.Any(v => !float.IsFinite(v))) return Unknown("INVALID INPUT");
        if (recording.Any(v => Math.Abs(v) >= .999f)) return Unknown("CLIPPING");

        int n = (int)BitOperations.RoundUpToPowerOf2((uint)recording.Length);
        var plan = new Spectral.Plan(n);
        var x = new Complex[n];
        var y = new Complex[n];
        var scratch = new Complex[n];
        for (int i = 0; i < excitation.Length; i++) x[i] = excitation[i];
        for (int i = 0; i < recording.Length; i++) y[i] = recording[i];
        plan.Forward(x);
        token.ThrowIfCancellationRequested();
        plan.Forward(y);
        token.ThrowIfCancellationRequested();
        calibration?.Correct(y, rate, token, 10);

        // Align on the broadband arrival outside the modal search band.
        // Forward FFT of X conj(Y) gives positive recording lags. Only
        // positive frequencies are needed for the real correlation peak.
        double df = (double)rate / n;
        for (int i = (int)Math.Ceiling(300 / df); i * df < Math.Min(18000, .43 * rate); i++)
            if (x[i].Magnitude > 0) scratch[i] = x[i] / x[i].Magnitude * Complex.Conjugate(y[i]);
        plan.Forward(scratch);
        int lag = 0;
        double total = 0;
        for (int i = 0; i < n; i++)
        {
            double a = scratch[i].Real;
            total += a * a;
            if (i <= recording.Length - excitation.Length && Math.Abs(a) > Math.Abs(scratch[lag].Real)) lag = i;
        }
        if (!(Math.Abs(scratch[lag].Real) > 8 * Math.Sqrt(total / n))) return Unknown("NO ARRIVAL");

        // Estimate expected full-record bin power from the quiet lead.
        // Use the identical mic correction and account for window energy.
        Array.Clear(scratch);
        int lead = Math.Min(lag - rate / 100, rate / 2);
        double noiseScale = 0;
        if (lead >= rate / 5)
        {
            for (int i = 0; i < lead; i++)
                scratch[i] = recording[i] * (.5 - .5 * Math.Cos(Math.Tau * i / lead));
            noiseScale = recording.Length / (.375 * lead);
            plan.Forward(scratch);
            calibration?.Correct(scratch, rate, token, 10);
        }

        int low = (int)Math.Ceiling(10 / df), high = (int)(240 / df);
        double peak = 0;
        for (int i = low; i <= high; i++) peak = Math.Max(peak, Power(x[i]));
        var bins = new List<Bin>();
        double energy = 0, noise = 0;
        for (int i = low; i <= high; i++)
        {
            double weight = Power(x[i]);
            if (weight <= 1e-4 * peak) continue;
            double omega = Math.Tau * i / n;
            bins.Add(new(i * df, Rotate(-omega), y[i] * Rotate(omega * lag) / x[i], weight));
            energy += Power(y[i]);
            noise += Power(scratch[i]) * noiseScale;
        }
        if (bins.Count * df < 150 || energy <= 0) return Unknown("NARROW BAND");
        return new Search(bins.ToArray(), rate, lag, token).Identify(noise / energy);
    }

    // Working in transfer units is just a change of coordinates.
    // |X|^2 |Y/X - H|^2 = |Y - X H|^2, including phase and polarity.
    private readonly record struct Bin(double Hz, Complex Q, Complex Value, double Weight)
    {
        internal int Fold => (int)Hz % 2;
    }

    // Exact z transform of the two causal sampled quadratures divided by fs.
    // The first moments give analytic derivatives wrt damping and frequency.
    private readonly struct Pole(double hz, double alpha, int rate)
    {
        private readonly Complex p = Complex.FromPolarCoordinates(Math.Exp(-alpha / rate), Math.Tau * hz / rate);
        private readonly double dt = 1.0 / rate;

        internal (Complex Sin, Complex Cos) Basis(Complex q, out Complex sinT, out Complex cosT)
        {
            var a = 1 / (1 - p * q);
            var b = 1 / (1 - Complex.Conjugate(p) * q);
            var at = a * (a - 1) * dt;
            var bt = b * (b - 1) * dt;
            sinT = (at - bt) * new Complex(0, -.5 * dt);
            cosT = (at + bt) * (.5 * dt);
            return ((a - b) * new Complex(0, -.5 * dt), (a + b) * (.5 * dt));
        }
    }

    // Parameters: signed direct gain, fractional delay in seconds,
    // followed by (frequency, decay constant, sine gain, cosine gain).
    private sealed class Search(Bin[] bins, int rate, int lag, CancellationToken token)
    {
        private const int All = -1;
        private const double NumericFloor = 1e-10; // Relative squared residual for clean float tapes.

        internal ModeFit Identify(double noise)
        {
            double gain = bins.Sum(b => b.Value.Real * b.Weight) / bins.Sum(b => b.Weight);
            double[] start = [gain, 0];
            var direct = Refine(start, All);
            if (noise > .01) return Report(direct, "LOW MARGIN", false);
            double limit = Math.Max(NumericFloor, 3 * noise);
            double directLoss = Loss(direct, All);
            if (directLoss <= NumericFloor) return Report(direct, "DIRECT ONLY", true);

            // Estimate on alternating 1 Hz blocks. Only accept extra poles
            // that predict unseen signed bins and survive a separate refit.
            var train = Refine(start, 0);
            var check = Refine(start, 1);
            double previous = Loss(train, 1), reverse = Loss(check, 0);
            for (int count = 1; count <= 2; count++)
            {
                train = Refine(Seed(train, 0), 0);
                check = Refine(Seed(check, 1), 1);
                double holdout = Loss(train, 1), back = Loss(check, 0);
                if (count == 1 && directLoss <= limit && holdout >= .99 * previous && back >= .99 * reverse)
                    return Report(direct, "DIRECT ONLY", true);
                if (holdout >= .8 * previous || back >= .8 * reverse) break;
                previous = holdout;
                reverse = back;
                if (holdout > limit || back > limit) continue;

                SortModes(train);
                SortModes(check);
                var fit = Refine(train, All);
                SortModes(fit);
                if (Loss(fit, All) > limit) return Report(direct, "UNSTABLE", false);
                if (count == 1 && Loss(fit, All) > NumericFloor && BetterSplit(train, check))
                    return Report(direct, "AMBIGUOUS", false);
                var modes = new List<DecayMode>();
                for (int j = 2; j < fit.Length; j += 4)
                {
                    double f = fit[j], alpha = fit[j + 1];
                    double df = Math.Abs(train[j] - check[j]), da = Math.Abs(train[j + 1] - check[j + 1]);
                    if (f is < 15 or > 200 || alpha is <= 1 or >= 100)
                        return Report(direct, "OUT OF RANGE", false);
                    if (!bins.Any(b => b.Fold == 0 && Math.Abs(b.Hz - f) <= 1.5) ||
                        !bins.Any(b => b.Fold == 1 && Math.Abs(b.Hz - f) <= 1.5))
                        return Report(direct, "NO LOCAL DRIVE", false);
                    if (df > .2 || da > .15 * alpha)
                        return Report(direct, "UNSTABLE", false);
                    var residue = new Complex(fit[j + 2], fit[j + 3]);
                    modes.Add(new(f, alpha, residue.Magnitude, residue.Phase, df, da));
                }
                if (count == 2 && modes[1].Hz - modes[0].Hz < (modes[0].Alpha + modes[1].Alpha) / Math.Tau)
                    return Report(direct, "UNRESOLVED PAIR", false);
                return Report(fit, "RESOLVED", true, modes.ToArray());
            }
            return Report(direct, "UNEXPLAINED", false);
        }

        private static void SortModes(double[] p)
        {
            if (p.Length == 10 && p[2] > p[6])
                for (int i = 2; i < 6; i++) (p[i], p[i + 4]) = (p[i + 4], p[i]);
        }

        // A close pair can leave less energy than the noise budget yet
        // produce a reproducible signed residual. Challenge an accepted
        // pole with a local split. A win in both directions vetoes the
        // single-pole claim. The rival alone cannot establish two modes.
        private bool BetterSplit(double[] a, double[] b)
        {
            bool Wins(double[] p, int fold)
            {
                double offset = .5 * p[3] / Math.Tau;
                double[] pair = [p[0], p[1],
                    p[2] - offset, p[3], .5 * p[4], .5 * p[5],
                    p[2] + offset, p[3], .5 * p[4], .5 * p[5]];
                var alternative = Refine(pair, fold);
                return Loss(alternative, 1 - fold) < .99 * Loss(p, 1 - fold);
            }
            return Wins(a, 0) && Wins(b, 1);
        }

        private ModeFit Report(double[] p, string reason, bool conclusive, DecayMode[]? modes = null)
        {
            var poles = Poles(p);
            var view = new ModeBin[bins.Length];
            for (int i = 0; i < bins.Length; i++)
            {
                var b = bins[i];
                var align = Rotate(Math.Tau * b.Hz * p[1]);
                view[i] = new(b.Hz, b.Value * align, Predict(b, p, poles, []) * align, b.Weight);
            }
            return new(conclusive, reason, modes ?? [], 1000 * (lag / (double)rate + p[1]), p[0],
                10 * Math.Log10(Math.Max(1e-30, Loss(p, All))), view);
        }

        // Project the complex residual onto both real quadratures at each
        // seed. Only the starting point is on a grid.
        private double[] Seed(double[] p, int fold)
        {
            var poles = Poles(p);
            var train = bins.Where(b => b.Fold == fold).ToArray();
            var residual = train.Select(b => (b.Value - Predict(b, p, poles, [])) * Rotate(Math.Tau * b.Hz * p[1])).ToArray();
            double[] next = [.. p, 0, 0, 0, 0];
            double best = 0;
            foreach (double alpha in new[] { 4.0, 12, 32 })
            for (int hz = 14; hz <= 201; hz++)
            {
                token.ThrowIfCancellationRequested();
                var pole = new Pole(hz, alpha, rate);
                double ss = 0, sc = 0, cc = 0, sy = 0, cy = 0;
                for (int i = 0; i < train.Length; i++)
                {
                    var b = train[i];
                    var (s, c) = pole.Basis(b.Q, out _, out _);
                    ss += b.Weight * Power(s);
                    sc += b.Weight * Dot(s, c);
                    cc += b.Weight * Power(c);
                    sy += b.Weight * Dot(s, residual[i]);
                    cy += b.Weight * Dot(c, residual[i]);
                }
                double det = ss * cc - sc * sc;
                if (det <= 0) continue;
                double a = (sy * cc - cy * sc) / det, d = (cy * ss - sy * sc) / det;
                double improvement = a * sy + d * cy;
                if (improvement <= best) continue;
                best = improvement;
                next[^4] = hz;
                next[^3] = alpha;
                next[^2] = a;
                next[^1] = d;
            }
            return next;
        }

        private Pole[] Poles(double[] p)
        {
            var poles = new Pole[(p.Length - 2) / 4];
            for (int i = 0; i < poles.Length; i++) poles[i] = new(p[2 + 4 * i], p[3 + 4 * i], rate);
            return poles;
        }

        private static Complex Predict(Bin b, double[] p, Pole[] poles, Span<Complex> jac)
        {
            var phase = Rotate(-Math.Tau * b.Hz * p[1]);
            Complex h = p[0];
            for (int i = 0; i < poles.Length; i++)
            {
                var (s, c) = poles[i].Basis(b.Q, out var st, out var ct);
                int j = 2 + 4 * i;
                double a = p[j + 2], d = p[j + 3];
                h += a * s + d * c;
                if (jac.IsEmpty) continue;
                jac[j] = Math.Tau * (a * ct - d * st) * phase;
                jac[j + 1] = -(a * st + d * ct) * phase;
                jac[j + 2] = s * phase;
                jac[j + 3] = c * phase;
            }
            if (!jac.IsEmpty)
            {
                jac[0] = phase;
                jac[1] = new Complex(0, -Math.Tau * b.Hz) * h * phase;
            }
            return h * phase;
        }

        private double Loss(double[] p, int fold, double[,]? normal = null)
        {
            token.ThrowIfCancellationRequested();
            var poles = Poles(p);
            int m = p.Length;
            Span<Complex> jac = stackalloc Complex[normal == null ? 0 : m];
            double sum = 0, energy = 0;
            foreach (var b in bins)
            {
                if (fold != All && b.Fold != fold) continue;
                var error = b.Value - Predict(b, p, poles, jac);
                sum += b.Weight * Power(error);
                energy += b.Weight * Power(b.Value);
                if (normal == null) continue;
                for (int i = 0; i < m; i++)
                {
                    var v = b.Weight * jac[i];
                    for (int j = i; j < m; j++) normal[i, j] += Dot(v, jac[j]);
                    normal[i, m] += Dot(v, error);
                }
            }
            return energy > 0 ? sum / energy : double.PositiveInfinity;
        }

        private double[] Refine(double[] initial, int fold)
        {
            var p = (double[])initial.Clone();
            int m = p.Length;
            double lambda = .001;
            for (int iteration = 0; iteration < 32; iteration++)
            {
                var normal = new double[m, m + 1];
                double loss = Loss(p, fold, normal);
                if (loss < 1e-24) break;
                while (true)
                {
                    var step = Step(normal, lambda);
                    for (int i = 0; i < m; i++) step[i] += p[i];
                    step[1] = Math.Clamp(step[1], -1.5 / rate, 1.5 / rate);
                    for (int j = 2; j < m; j += 4)
                    {
                        step[j] = Math.Clamp(step[j], 12, 215);
                        step[j + 1] = Math.Clamp(step[j + 1], 1, 100);
                    }
                    double trial = Loss(step, fold);
                    if (trial < loss)
                    {
                        p = step;
                        if (loss - trial < 1e-10 * loss) return p;
                        lambda = Math.Max(1e-10, .25 * lambda);
                        break;
                    }
                    if ((lambda *= 8) > 1e8) return p;
                }
            }
            return p;
        }

        // Eliminate the symmetric positive definite damped normal equations
        // in place on the upper triangle. At most ten real unknowns.
        private static double[] Step(double[,] normal, double lambda)
        {
            var a = (double[,])normal.Clone();
            int m = a.GetLength(0);
            for (int i = 0; i < m; i++)
            {
                a[i, i] += lambda * Math.Max(normal[i, i], 1e-24);
                for (int j = i + 1; j < m; j++)
                {
                    double ratio = a[i, j] / a[i, i];
                    for (int k = j; k <= m; k++) a[j, k] -= ratio * a[i, k];
                }
            }
            var step = new double[m];
            for (int i = m - 1; i >= 0; i--)
            {
                double d = a[i, m];
                for (int j = i + 1; j < m; j++) d -= a[i, j] * step[j];
                step[i] = d / a[i, i];
            }
            return step;
        }
    }
}
