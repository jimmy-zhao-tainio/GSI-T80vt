using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;

namespace T80.Audio;

internal static class Spectral
{
    // Plans are immutable and shared between display and audition. Only the
    // seven supported window sizes can enter the cache. No samples live here.
    private static readonly ConcurrentDictionary<int, Plan> Plans = new();

    private static Plan ForSize(int n)
    {
        if (n is < 256 or > 16384 || !BitOperations.IsPow2(n))
            throw new ArgumentOutOfRangeException(nameof(n), "Expected a power of two from 256 to 16384");
        return Plans.GetOrAdd(n, static size => new Plan(size));
    }

    internal sealed class Plan
    {
        internal readonly double[] Window;
        private readonly int[] reversal;
        private readonly Complex[] roots;

        internal Plan(int n)
        {
            Window = new double[n];
            reversal = new int[n];
            roots = new Complex[n / 2];
            for (int i = 0; i < n; i++)
            {
                double angle = Math.Tau * i / n;
                Window[i] = .5 - .5 * Math.Cos(angle);
                reversal[i] = (reversal[i / 2] >> 1) | ((i & 1) * (n / 2));
                if (i < n / 2) roots[i] = Complex.FromPolarCoordinates(1, -angle);
            }
        }

        // Single-threaded radix-2 FFT. Repeated short frames share twiddles
        // and scratch space without scheduling work on the thread pool.
        internal void Forward(Complex[] data)
        {
            int n = Window.Length;
            for (int i = 0; i < n; i++)
            {
                int j = reversal[i];
                if (j > i) (data[i], data[j]) = (data[j], data[i]);
            }
            for (int half = 1; half < n; half *= 2)
            {
                int stride = n / (2 * half);
                for (int block = 0; block < n; block += 2 * half)
                    for (int j = 0; j < half; j++)
                    {
                        int a = block + j, b = a + half;
                        Complex even = data[a], odd = data[b] * roots[j * stride];
                        data[a] = even + odd;
                        data[b] = even - odd;
                    }
            }
        }
    }

    private static double Power(Complex v) => v.Real * v.Real + v.Imaginary * v.Imaginary;

    internal static void Analyze(ReadOnlySpan<float> input, Span<float> db)
    {
        int n = input.Length;
        var plan = ForSize(n);
        if (db.Length != n / 2 + 1) throw new ArgumentException("Expected N/2+1 bins", nameof(db));
        var bins = ArrayPool<Complex>.Shared.Rent(n);
        try
        {
            for (int i = 0; i < n; i++)
                bins[i] = float.IsFinite(input[i]) ? input[i] * plan.Window[i] : 0;
            plan.Forward(bins);
            // The periodic Hann sums to N/2. Fold the negative frequencies
            // onto the positive ones except at DC and Nyquist.
            double gain = 4.0 / n;
            for (int k = 0; k < db.Length; k++)
            {
                double g = k == 0 || k == n / 2 ? gain / 2 : gain;
                db[k] = (float)Math.Max(-144, 10 * Math.Log10(Power(bins[k]) * g * g));
            }
        }
        finally { ArrayPool<Complex>.Shared.Return(bins, clearArray: true); }
    }

    // Estimate a harmonic spacing from prominent local maxima. Interpolate
    // the tops of Hann lobes in log amplitude to resolve fractional bins.
    internal static double Fundamental(ReadOnlySpan<float> db, int rate)
    {
        if (db.Length < 3 || rate <= 0) return 0;
        double hz = rate / (2.0 * (db.Length - 1));
        Span<(double Bin, double Db)> peaks = stackalloc (double, double)[12];
        int count = 0;
        double total = 0;
        for (int k = 1; k < db.Length - 1; k++)
        {
            double a = db[k - 1], b = db[k], c = db[k + 1];
            total += b;
            if (b < -90 || b <= a || b < c) continue;
            double bin = k + .5 * (a - c) / (a + c - 2 * b);
            if (bin * hz < 20) continue;
            int at = count;
            while (at > 0 && b > peaks[at - 1].Db)
            {
                if (at < peaks.Length) peaks[at] = peaks[at - 1];
                at--;
            }
            if (at == peaks.Length) continue;
            peaks[at] = (bin, b);
            count = Math.Min(peaks.Length, count + 1);
        }
        if (count == 0 || peaks[0].Db - total / (db.Length - 2) < 14) return 0;

        double best = 0, frequency = 0;
        for (int i = 0; i < count; i++)
            for (int divisor = 1; divisor <= 2; divisor++)
            {
                double pitch = peaks[i].Bin / divisor;
                if (pitch < 1 || pitch * hz < 20) continue;
                double score = 0, sum = 0;
                int mask = 0;
                for (int j = 0; j < count; j++)
                {
                    var (bin, level) = peaks[j];
                    if (level < peaks[0].Db - 32) break;
                    int h = (int)Math.Round(bin / pitch);
                    if (h is < 1 or > 10 || (mask & (1 << h)) != 0 ||
                        Math.Abs(bin - h * pitch) > Math.Max(.35, bin * .01)) continue;
                    mask |= 1 << h;
                    double weight = Math.Pow(10, (level - peaks[0].Db) / 40) / Math.Sqrt(h);
                    score += weight;
                    sum += weight * bin / h;
                }
                // A missing first harmonic needs both a second and a third.
                if ((mask & 2) == 0 && (mask & 12) != 12) continue;
                if (score > best) { best = score; frequency = hz * sum / score; }
            }
        return frequency;
    }

    internal static float[] Extract(float[] samples, int rate, int fftSize, double lowHz, double highHz,
        double speed, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (rate <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        if (speed is not (.5 or 1 or 2)) throw new ArgumentOutOfRangeException(nameof(speed));
        if (!double.IsFinite(lowHz) || !double.IsFinite(highHz) ||
            Math.Max(0, lowHz) >= Math.Min(rate * .5, highHz))
            throw new ArgumentException("Empty frequency selection");
        int n = fftSize;
        var plan = ForSize(n);
        if (samples.Length == 0) return [];
        int first = (int)Math.Round(Math.Max(0, lowHz) * n / rate);
        int last = (int)Math.Round(Math.Min(rate * .5, highHz) * n / rate);
        int inputHop = speed == .5 ? n / 8 : n / 4;
        int outputHop = (int)(inputHop / speed);
        var vocoder = speed == 1 ? null : new Vocoder(n, first, last, inputHop, outputHop);
        var output = new float[checked((int)Math.Ceiling(samples.Length / speed))];
        var bins = new Complex[n];
        // Periodic Hann squared sums to 3N/(8H) at the synthesis hops
        // used here. Padding both ends keeps that sum constant at the edges.
        double scale = (8.0 * outputHop) / (3.0 * n * n);
        for (int dst = outputHop - n; dst < output.Length; dst += outputHop)
        {
            cancel.ThrowIfCancellationRequested();
            int src = (int)((dst + n / 2) * speed) - n / 2;
            for (int i = 0; i < n; i++)
                bins[i] = (uint)(src + i) < (uint)samples.Length && float.IsFinite(samples[src + i])
                    ? samples[src + i] * plan.Window[i] : 0;
            plan.Forward(bins);
            vocoder?.Advance(bins);

            // For a real inverse use a forward transform of the conjugate
            // spectrum. Its 1/N normalization is included in scale above.
            for (int k = 0; k <= n / 2; k++)
            {
                Complex v = k >= first && k <= last ? bins[k] : Complex.Zero;
                if (k == 0 || k == n / 2) bins[k] = v.Real;
                else { bins[k] = Complex.Conjugate(v); bins[n - k] = v; }
            }
            plan.Forward(bins);
            int end = Math.Min(n, output.Length - dst);
            for (int i = Math.Max(0, -dst); i < end; i++)
                output[dst + i] += (float)(bins[i].Real * plan.Window[i] * scale);
        }
        // Taper only the outer edges of the selected time interval. Attenuate
        // the whole excerpt if filtering exposed a peak above full scale.
        int fade = Math.Min(rate / 200, output.Length / 4);
        for (int i = 0; i < fade; i++)
        {
            float gain = (float)(.5 - .5 * Math.Cos(Math.PI * i / fade));
            output[i] *= gain;
            output[^(i + 1)] *= gain;
        }
        float peak = 1;
        foreach (float sample in output) peak = Math.Max(peak, Math.Abs(sample));
        if (peak > 1)
            for (int i = 0; i < output.Length; i++) output[i] /= peak;
        return output;
    }

    // Identity phase locking. Advance each peak by its measured frequency
    // and rotate the bins in its lobe together to preserve their relative phase.
    private sealed class Vocoder(int n, int first, int last, int inputHop, int outputHop)
    {
        private readonly Complex[] previous = new Complex[last + 1];
        private readonly double[] correction = new double[last + 1], power = new double[last + 1];

        internal void Advance(Complex[] bins)
        {
            for (int k = first; k <= last; k++) power[k] = Power(bins[k]);
            int peak = -1, start = first;
            for (int k = first; k <= last; k++)
            {
                if (k > first && power[k] < power[k - 1] || k < last && power[k] <= power[k + 1]) continue;
                if (peak >= 0)
                {
                    int split = (peak + k) / 2;
                    Rotate(bins, peak, start, split);
                    start = split + 1;
                }
                peak = k;
            }
            Rotate(bins, peak, start, last);
        }

        private void Rotate(Complex[] bins, int peak, int from, int to)
        {
            double shift = 0;
            if (power[peak] > 1e-18 && Power(previous[peak]) > 1e-18)
            {
                var motion = bins[peak] * Complex.Conjugate(previous[peak]);
                double phase = Math.Atan2(motion.Imaginary, motion.Real);
                // Unwrap to the nearest turn at the bin's centre frequency.
                phase += Math.Tau * Math.Round(peak * (double)inputHop / n - phase / Math.Tau);
                shift = correction[peak] + phase * (outputHop / (double)inputHop - 1);
            }
            Complex rotation = Complex.FromPolarCoordinates(1, shift);
            for (int k = from; k <= to; k++)
            {
                previous[k] = bins[k];
                correction[k] = shift;
                bins[k] *= rotation;
            }
        }
    }
}
