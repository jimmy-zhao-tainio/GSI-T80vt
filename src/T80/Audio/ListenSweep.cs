using System.Numerics;

namespace T80.Audio;

// Single-position magnitude measurement, independent of the waterfall's
// window, display gain and sample clock. Levels are relative to the median
// of the usable bands. The microphone and room are both in the signal path.
internal sealed class ListenSweep
{
    internal enum Inversion { Regularized, ReferenceV1 }

    // Acquisition (startHz) is independent of the inverse transition and
    // of the bands presented to the operator. Never change the excitation
    // to get more bandwidth during analysis of an existing recording.
    private const int GuardLow = 10, GuardHigh = 18, DisplayLow = 20;
    internal const int LimitedLow = 50;
    internal bool LimitedDecay { get; private set; }
    private readonly int rate, startHz;
    private readonly MicCalibration? calibration;
    internal double High { get; }
    internal float[] Signal { get; }

    internal double MedianDb { get; private set; } = double.NaN;
    internal double? BassTailDb { get; private set; }
    internal const int StepMs = 10;
    internal double[][] Decay { get; private set; } = [];
    internal const int WaterfallStepMs = 5;
    internal double[][] WaterfallDb { get; private set; } = [];
    // Same frequency axis and median as Analyze. One third, sixth,
    // twelfth, twenty-fourth of an octave, then variable bandwidth.
    internal double[][] Smoothed { get; private set; } = [];
    internal double[] Margins { get; private set; } = [];

    internal ListenSweep(int rate, MicCalibration? calibration = null, int startHz = 20)
    {
        this.rate = rate;
        this.calibration = calibration;
        this.startHz = startHz;
        Signal = SweepSignal.Create(rate, out double high, startHz);
        High = high;
    }

    // Optional inspection before the display reduces a row to band powers.
    // The spans are borrowed for one call. Sample zero in the FFT is the
    // start of the buffer, with the direct arrival at pressure[origin].
    internal delegate void InspectRow(int ms, int origin, ReadOnlySpan<double> pressure,
        ReadOnlySpan<Complex> spectrum);

    internal (double Hz, double Db)[] Analyze(float[] capture, CancellationToken token = default,
        InspectRow? inspect = null, Inversion inversion = Inversion.Regularized)
    {
        bool regularized = inversion == Inversion.Regularized;
        int inverseLow = regularized ? GuardLow : startHz;
        LimitedDecay = false;
        MedianDb = double.NaN;
        BassTailDb = null;
        Decay = [];
        WaterfallDb = [];
        Smoothed = [];
        Margins = [];
        token.ThrowIfCancellationRequested();
        if (capture.Length < 6.9 * rate || capture.Length > 20 * rate)
            throw new IOException("Incomplete sweep");
        foreach (float x in capture)
            if (!float.IsFinite(x) || Math.Abs(x) >= .999f)
                throw new IOException("Microphone clipped");

        int n = (int)BitOperations.RoundUpToPowerOf2((uint)capture.Length);
        var plan = new Spectral.Plan(n);
        var xform = new Complex[n];
        var yform = new Complex[n];
        void Forward(Complex[] data)
        {
            token.ThrowIfCancellationRequested();
            plan.Forward(data);
            token.ThrowIfCancellationRequested();
        }

        // All three spectra use the same zero padding. Scale the quiet
        // interval by its Hann window energy to predict full-record noise.
        int quiet = (int)(.45 * rate);
        for (int i = 0; i < quiet; i++)
            xform[i] = (float)(capture[i] * (.5 - .5 * Math.Cos(Math.Tau * i / quiet)));
        Forward(xform);
        calibration?.Correct(xform, rate, token, inverseLow);
        int steps = (int)Math.Ceiling(24 * Math.Log2(High / DisplayLow));
        var result = new (double Hz, double Db)[steps + 1];
        var noise = new double[1 + (int)Math.Floor(High * n / rate)];
        for (int k = 0; k < noise.Length; k++) noise[k] = Power(xform[k]);

        Array.Clear(xform);
        for (int i = 0; i < Signal.Length; i++) xform[i] = Signal[i];
        for (int i = 0; i < capture.Length; i++) yform[i] = capture[i];
        Forward(xform);
        Forward(yform);
        // Compensate both noise and measurement before summing band powers.
        // Leave the generated reference and the raw recording alone.
        calibration?.Correct(yform, rate, token, inverseLow);
        var levels = new List<double>();
        var margins = new double[result.Length];
        int bassBands = 0, usableBass = 0;
        for (int i = 0; i <= steps; i++)
        {
            double hz = DisplayLow * Math.Pow(High / DisplayLow, (double)i / steps);
            double db = Band(hz, 1d / 12, DisplayLow, High, out margins[i]);
            result[i] = (hz, db);
            bool bass = hz is >= 25 and <= 200;
            if (bass) bassBands++;
            if (!double.IsFinite(db)) continue;
            if (bass) usableBass++;
            levels.Add(db);
        }
        if (levels.Count * 3 < result.Length) throw new IOException("Sweep below noise floor");

        // Integrate the actual FFT bins for each view. Limit each window to
        // the contiguous run of reliable centres so a gap cannot leak signal
        // into its neighbours. The original twelfth-octave gate stays fixed.
        levels.Sort();
        double median = (levels[(levels.Count - 1) / 2] + levels[levels.Count / 2]) * .5;
        var views = new double[5][];
        for (int j = 0; j < views.Length; j++)
        {
            views[j] = new double[result.Length];
            Array.Fill(views[j], double.NaN);
        }
        for (int first = 0; first <= steps; first++)
        {
            if (!double.IsFinite(result[first].Db)) continue;
            int last = first;
            while (last < steps && double.IsFinite(result[last + 1].Db)) last++;
            double lo = first == 0 ? DisplayLow : Math.Sqrt(result[first - 1].Hz * result[first].Hz);
            double hi = last == steps ? High : Math.Sqrt(result[last].Hz * result[last + 1].Hz);
            for (int i = first; i <= last; i++)
            {
                token.ThrowIfCancellationRequested();
                double hz = result[i].Hz;
                result[i].Db -= median;
                views[0][i] = Band(hz, 1d / 3, lo, hi, out _) - median;
                views[1][i] = Band(hz, 1d / 6, lo, hi, out _) - median;
                views[2][i] = result[i].Db;
                views[3][i] = Band(hz, 1d / 24, lo, hi, out _) - median;
                views[4][i] = hz <= 250 ? views[2][i] : hz >= 4000 ? views[0][i] :
                    Band(hz, 1d / 12 + Math.Log2(hz / 250) / 16, lo, hi, out _) - median;
            }
            first = last;
        }

        double lambda = 0;
        if (regularized)
        {
            // Tikhonov inverse X*/(|X|^2 + lambda). Scale the penalty to
            // excitation power, independent of drive level and FFT length.
            double peakPower = 0;
            for (int k = 0; k < noise.Length; k++)
                peakPower = Math.Max(peakPower, Power(xform[k]));
            lambda = 1e-6 * peakPower;

            // The finite 20 Hz chirp contains energy below its nominal
            // start. Compare the pressure and expected noise AFTER the
            // inverse there. A strong 20 Hz response alone cannot clear
            // this check. On failure keep rumble out of the inverse and
            // withhold the lower decay readings affected by the new edge.
            double measured = 0, background = 0;
            for (int k = (int)Math.Ceiling(GuardLow * (double)n / rate); k * (double)rate / n < DisplayLow; k++)
            {
                double power = Power(xform[k]);
                double weight = Guard(k * (double)rate / n) / (power + lambda);
                double gain = power * weight * weight;
                measured += gain * Power(yform[k]);
                background += gain * noise[k];
            }
            LimitedDecay = measured <= 10 * background * capture.Length / (.375 * quiet);
            if (LimitedDecay) inverseLow = DisplayLow;
        }

        // A loud unrelated sound can pass the noise gate. Require a clear
        // arrival during the available latency interval. Whitening the
        // reference gives bass and treble the same weight per FFT bin.
        for (int k = 0; k < n; k++)
        {
            double hz = Math.Min(k, n - k) * (double)rate / n;
            var x = xform[k]; var y = yform[k];
            xform[k] = default;
            if (hz < Math.Min(startHz, inverseLow) || hz > High) { yform[k] = default; continue; }
            double power = Power(x);
            double norm = Math.Sqrt(power);
            if (norm == 0) { yform[k] = default; continue; }
            // Arrival detection always uses the emitted range. Conjugate
            // for the forward FFT used as an unnormalized inverse.
            var aligned = x * Complex.Conjugate(y) / norm;
            yform[k] = hz >= startHz ? aligned : default;
            // Pack two Hermitian spectra into one transform. Only the
            // full impulse uses regularization. Preserve the independent
            // bass-tail filter and the original response/grade calculation.
            double low = Fade((hz - 20) / 5);
            double edge = inverseLow == GuardLow ? Guard(hz) : low;
            double full = edge * Fade((High - hz) / (.04 * High));
            if (regularized) full *= power / (power + lambda);
            double bass = low * Fade((230 - hz) / 30);
            xform[k] = aligned * new Complex(full / norm, bass / norm);
        }
        Forward(yform);
        double energy = 0, peak = 0;
        int arrival = 0;
        for (int i = 0; i < n; i++)
        {
            double a = yform[i].Real;
            energy += a * a;
            if (i >= .4 * rate && i <= capture.Length - Signal.Length && Math.Abs(a) > peak)
            {
                arrival = i;
                peak = Math.Abs(a);
            }
        }
        if (!(peak > 7 * Math.Sqrt(energy / capture.Length)))
            throw new IOException("No clear sweep arrival");

        Forward(xform);
        int tail = capture.Length - Signal.Length - arrival;
        var decayBands = result;
        if (LimitedDecay)
        {
            decayBands = result.ToArray();
            for (int i = 0; i < decayBands.Length && decayBands[i].Hz < LimitedLow; i++)
                decayBands[i].Db = double.NaN;
        }
        Decay = LocalDecay(xform, arrival, tail, decayBands, token);
        WaterfallDb = TrailingSpectra(xform, arrival, tail, decayBands, token, inspect);

        // A band-limited impulse rings on both sides. Require the late
        // energy to clear its mirrored pre-arrival floor by at least 6 dB.
        if (usableBass * 3 >= bassBands * 2)
        {
            double Energy(int startMs, int stopMs)
            {
                double sum = 0;
                for (int i = arrival + startMs * rate / 1000; i < arrival + stopMs * rate / 1000; i++)
                    sum += xform[i].Imaginary * xform[i].Imaginary;
                return sum;
            }
            double before = Energy(-300, -100);
            double early = Energy(-25, 100);
            double late = Energy(100, 300);
            if (early > 10 * before && late > 4 * before)
                BassTailDb = 10 * Math.Log10(late / early);
        }

        MedianDb = median;
        Smoothed = views;
        Margins = margins;
        return result;

        double Band(double hz, double octaves, double lo, double hi, out double margin)
        {
            margin = double.NaN;
            double side = Math.Pow(2, octaves / 2);
            double left = Math.Max(DisplayLow, hz / side), right = Math.Min(High, hz * side);
            double from = Math.Max(lo, left), to = Math.Min(hi, right);
            // Require at least half the available logarithmic width.
            if (to / from < Math.Sqrt(right / left)) return double.NaN;
            int start = (int)Math.Ceiling(from * n / rate);
            int stop = (int)Math.Floor(to * n / rate);
            double reference = 0, measured = 0, floor = 0;
            for (int k = start; k <= stop; k++)
            {
                reference += Power(xform[k]);
                measured += Power(yform[k]);
                floor += noise[k];
            }
            floor = floor * capture.Length / (.375 * quiet);
            if (measured > 0) margin = 10 * Math.Log10(measured / floor);
            if (reference <= 0 || measured <= Math.Max(10 * floor, 1e-10 * reference))
                return double.NaN;
            return 10 * Math.Log10(measured / reference);
        }
    }

    // Display only. Let the left edge travel through the recovered impulse,
    // keeping the right edge fixed. Retain the noise floor in late slices.
    private double[][] TrailingSpectra(Complex[] impulse, int arrival, int tail,
        (double Hz, double Db)[] bands, CancellationToken token, InspectRow? inspect)
    {
        int ramp = 60 * rate / 1000, end = Math.Min(tail, rate / 2);
        int n = (int)BitOperations.RoundUpToPowerOf2((uint)(ramp + end));
        var plan = new Spectral.Plan(n);
        var buffer = new Complex[n];
        var window = new double[ramp];
        for (int i = 0; i < ramp; i++) window[i] = .5 - .5 * Math.Cos(Math.PI * i / ramp);
        var samples = new double[ramp + end];
        for (int i = 0; i < samples.Length; i++)
        {
            double fade = i < end ? 1 : window[samples.Length - 1 - i];
            // Undo the unnormalized inverse FFT once. Keep the signed full
            // impulse separate from the bass channel packed into Imaginary.
            samples[i] = impulse[arrival - ramp + i].Real / impulse.Length * fade;
        }

        var pressure = inspect == null ? null : new double[samples.Length];
        var rows = new double[300 / WaterfallStepMs + 1][];
        var initial = new double[bands.Length];
        double side = Math.Pow(2, 1d / 24);
        for (int r = 0; r < rows.Length; r++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[r] = new double[bands.Length];
            Array.Fill(row, double.NaN);
            int delay = (int)Math.Round(r * WaterfallStepMs * rate / 1000d);
            if (delay + ramp > end) continue;
            Array.Clear(buffer);
            for (int i = delay; i < samples.Length; i++)
                buffer[i] = samples[i] * (i < delay + ramp ? window[i - delay] : 1);
            if (pressure != null)
                for (int i = 0; i < pressure.Length; i++) pressure[i] = buffer[i].Real;
            plan.Forward(buffer);
            inspect?.Invoke(r * WaterfallStepMs, ramp, pressure, buffer);
            for (int b = 0; b < bands.Length; b++)
            {
                var (hz, level) = bands[b];
                if (!double.IsFinite(level)) continue;
                // Fractional bin overlap avoids empty narrow bands. Weight
                // by 1/f as the log sweep has equal energy per octave.
                double lo = Math.Max(DisplayLow, hz / side) * n / rate;
                double hi = Math.Min(High, hz * side) * n / rate;
                double power = 0;
                for (int k = (int)(lo + .5); k < hi + .5; k++)
                {
                    double width = Math.Min(hi, k + .5) - Math.Max(lo, k - .5);
                    power += width * Power(buffer[k]) / k;
                }
                // Anchor to the measured response, including the end bands
                // that were tapered in deconvolution. No per-band flattening.
                if (r == 0) initial[b] = power;
                if (initial[b] > 0 && power > 0)
                    row[b] = level + 10 * Math.Log10(power / initial[b]);
            }
        }
        return rows;
    }

    // Center a short Hann on each observation time. At low frequencies
    // use longer windows for frequency resolution. Zero padding reduces
    // rounding of the band edges. The window still sets the resolution.
    private double[][] LocalDecay(Complex[] impulse, int arrival, int tail,
        (double Hz, double Db)[] bands, CancellationToken token)
    {
        const int rows = 300 / StepMs + 1;
        var db = new double[rows][];
        for (int i = 0; i < rows; i++)
        {
            db[i] = new double[bands.Length];
            Array.Fill(db[i], double.NaN);
        }
        foreach (var (bottom, top, ms) in new[] { (20, 160, 120), (160, 640, 60), (640, 21000, 40) })
        {
            int radius = ms * rate / 2000;
            int n = (int)BitOperations.RoundUpToPowerOf2((uint)(8 * radius));
            var plan = new Spectral.Plan(n);
            var buffer = new Complex[n];
            var window = new double[2 * radius];
            for (int i = 0; i < window.Length; i++)
                window[i] = .5 - .5 * Math.Cos(Math.Tau * i / window.Length);

            // Include the corresponding times before the arrival to
            // measure background and the taper's symmetric ringing.
            var energy = new double[2 * rows - 1, bands.Length];
            double side = Math.Pow(2, 1d / 24);
            for (int row = 1 - rows; row < rows; row++)
            {
                token.ThrowIfCancellationRequested();
                int delay = (int)((long)row * rate * StepMs / 1000);
                if (delay + radius > tail) break;
                Array.Clear(buffer);
                for (int i = 0; i < window.Length; i++)
                    buffer[i] = window[i] * impulse[arrival + delay - radius + i].Real;
                plan.Forward(buffer);
                for (int b = 0; b < bands.Length; b++)
                {
                    var (hz, level) = bands[b];
                    if (hz < bottom || hz >= top || !double.IsFinite(level)) continue;
                    int start = (int)Math.Round(hz / side * n / rate);
                    int stop = (int)Math.Round(hz * side * n / rate);
                    double sum = 0;
                    for (int k = start; k <= stop; k++) sum += Power(buffer[k]);
                    energy[row + rows - 1, b] = sum;
                }
            }

            const int zero = rows - 1;
            for (int b = 0; b < bands.Length; b++)
            {
                double reference = energy[zero, b];
                if (reference <= 0) continue;
                double noise = 0;
                for (int j = 0; j < 20; j++) noise += energy[j, b] / 20;
                if (reference <= 10 * noise) continue;
                db[0][b] = 0;
                for (int row = 1; row < rows; row++)
                {
                    double power = energy[zero + row, b];
                    if (power > 10 * noise && power > 4 * energy[zero - row, b] && power > 1e-9 * reference)
                        db[row][b] = 10 * Math.Log10(power / reference);
                }
            }
        }
        return db;
    }

    private static double Fade(double fraction) => .5 - .5 * Math.Cos(Math.PI * Math.Clamp(fraction, 0, 1));
    private static double Guard(double hz) => Fade((hz - GuardLow) / (GuardHigh - GuardLow));
    private static double Power(Complex v) => v.Real * v.Real + v.Imaginary * v.Imaginary;
}
