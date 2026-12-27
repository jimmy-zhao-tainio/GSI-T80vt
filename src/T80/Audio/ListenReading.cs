using System.Numerics;

namespace T80.Audio;

// All readings are in the recorded channel. No compensation for the playback
// chain, mic, room or display settings. Times are measured on the input clock.
internal sealed record ListenReading(float Peak, int Cursor, double QuietDb, string? Issue = null)
{
    internal double[]? TailDb { get; init; }
    internal double[]? BandsDb { get; init; }
    internal float[]? MeanSpectrum { get; init; }
    internal double LevelDb { get; init; }
    internal double Frequency { get; init; }
    internal double?[]? HarmonicDb { get; init; }
    internal double? ThdPercent { get; init; }
    internal double[]? ToneSpectrum { get; init; }
    internal double[]? QuietSpectrum { get; init; }

    private static double Db(double amplitude) => 20 * Math.Log10(Math.Max(1e-12, amplitude));

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double power = 0;
        foreach (double x in samples) power += x * x;
        return Math.Sqrt(power / samples.Length);
    }

    internal static ListenReading Measure(float[] input, int rate, int emission, Stimulus test, int hz)
    {
        if (emission < rate / 2 || emission >= input.Length || input.Any(x => !float.IsFinite(x)))
            throw new IOException("Invalid microphone samples");
        var quiet = input.AsSpan(emission - rate / 2, rate / 2);
        double floor = Rms(quiet);
        // The largest event near the launch is an inspection cursor, not a
        // time-of-flight estimate. The strongest reflection can arrive later.
        int cursor = emission;
        for (int i = emission; i < Math.Min(input.Length, emission + rate / 2); i++)
            if (Math.Abs(input[i]) > Math.Abs(input[cursor])) cursor = i;
        var reading = new ListenReading(input.Max(Math.Abs), cursor, Db(floor));
        if (reading.Peak >= .999f) return reading with { Issue = "CLIPPED" };

        if (test is Stimulus.Pulse or Stimulus.Burst)
        {
            int length = rate / 20;
            if (cursor + 4 * length > input.Length) return reading with { Issue = "SHORT TAKE" };
            var levels = new double[4];
            for (int i = 0; i < levels.Length; i++)
                levels[i] = Db(Rms(input.AsSpan(cursor + i * length, length)));
            if (levels[0] < reading.QuietDb + 10) return reading with { Issue = "LOW MARGIN" };
            return reading with { TailDb = levels };
        }

        // Skip 50 ms source lead and 500 ms for transport, ramp and settling.
        int first = emission + (int)(.55 * rate);
        int size = test == Stimulus.Tone ? rate : 2 * rate;
        if (first + size > input.Length) return reading with { Issue = "SHORT TAKE" };
        var segment = input.AsSpan(first, size);
        double level = Rms(segment);
        reading = reading with { Cursor = first + size / 2, LevelDb = Db(level) };
        if (level <= Math.Max(1e-10, 4 * floor)) return reading with { Issue = "LOW MARGIN" };
        if (test == Stimulus.Tone) return reading.Tone(segment, quiet, rate, hz);
        return reading.Noise(segment, rate);
    }

    private ListenReading Noise(ReadOnlySpan<float> samples, int rate)
    {
        const int n = 4096;
        var values = new float[n/2+1];
        var power = new double[values.Length];
        int windows = 0;
        for (int i = 0; i + n <= samples.Length; i += n/2)
        {
            Spectral.Analyze(samples.Slice(i, n), values);
            for (int k = 1; k < values.Length; k++) power[k] += Math.Pow(10, values[k] / 10d);
            windows++;
        }
        // Analyze returns peak bin amplitude. Convert to mean-square using
        // the Hann noise bandwidth (1.5 bins) and peak-to-RMS factor (2).
        var bands = new double[3];
        for (int k = 0; k < values.Length; k++)
        {
            double hz = k * (double)rate / n;
            double mean = power[k] / windows;
            values[k] = (float)Db(Math.Sqrt(mean));
            if (hz >= 20 && hz <= Math.Min(.45 * rate, 20000))
                bands[hz < 200 ? 0 : hz < 2000 ? 1 : 2] += mean / 3;
        }
        return this with { MeanSpectrum = values, BandsDb = bands.Select(p => Db(Math.Sqrt(p))).ToArray() };
    }

    private ListenReading Tone(ReadOnlySpan<float> samples, ReadOnlySpan<float> quiet, int rate, int hz)
    {
        if (5 * hz >= rate * .45) return this with { Issue = "BAND TOO LOW" };
        // Optimize the frequency of H1 before evaluating its multiples.
        // Independent USB clocks rarely put the tone on an integer FFT bin.
        var window = new Projection(samples, rate);
        double f = hz, best = 0;
        for (int i = -4; i <= 4; i++)
        {
            double candidate = hz + i * .5;
            double value = window.At(candidate).Magnitude;
            if (value > best) { best = value; f = candidate; }
        }
        foreach (double d in new[] { .5, .1, .02 })
        {
            double l = window.At(f-d).Magnitude, m = window.At(f).Magnitude, r = window.At(f+d).Magnitude;
            if (2*m <= l+r) return this with { Issue = "NO LOCK" };
            f += d * Math.Clamp(.5 * (r-l) / (2*m-l-r), -.5, .5);
        }
        var fundamental = window.At(f);
        double a = fundamental.Magnitude;
        var background = new Projection(quiet, rate);
        if (Math.Abs(f-hz) > 2 || a < 10 * background.At(f).Magnitude || a < Math.Pow(10, LevelDb/20))
            return this with { Issue = "NO LOCK" };
        for (int i = 0; i < 4; i++)
        {
            int start = i * samples.Length / 4;
            var section = new Projection(samples.Slice(start, samples.Length / 4), rate, start);
            if ((section.At(f) - fundamental).Magnitude > .12 * a)
                return this with { Issue = "UNSTEADY" };
        }

        var early = new Projection(samples[..(samples.Length / 2)], rate);
        var late = new Projection(samples[(samples.Length / 2)..], rate, samples.Length / 2);
        var levels = new double?[4];
        double sum = 0, uncertainty = 0;
        for (int h = 2; h <= 5; h++)
        {
            double center = f * h;
            double line = window.At(center).Magnitude;
            // Keep the uncertainty at least as large as the strongest quiet
            // line, local skirt or half-record disagreement. Never subtract it.
            double limit = Math.Max(1e-6 * a, background.At(center).Magnitude);
            for (int j = 6; j <= 12; j += 3)
                limit = Math.Max(limit, Math.Max(window.At(center-j).Magnitude, window.At(center+j).Magnitude));
            limit = Math.Max(limit, .5 * (early.At(center) - late.At(center)).Magnitude);
            if (line > 4 * limit) levels[h-2] = Db(line / a);
            sum += line * line;
            uncertainty += limit * limit;
        }
        return this with
        {
            Frequency = f, HarmonicDb = levels,
            ToneSpectrum = window.Spectrum(a, rate),
            QuietSpectrum = background.Spectrum(a, rate),
            ThdPercent = sum > 16 * uncertainty ? 100 * Math.Sqrt(sum) / a : null
        };
    }

    // Hann-weighted complex amplitude. Preserve absolute phase across subwindows.
    private sealed class Projection
    {
        private readonly double[] weighted;
        private readonly double step;
        private readonly int offset;
        internal Projection(ReadOnlySpan<float> samples, int rate, int offset = 0)
        {
            this.offset = offset;
            step = -Math.Tau / rate;
            weighted = new double[samples.Length];
            for (int i = 0; i < samples.Length; i++)
                weighted[i] = samples[i] * (1 - Math.Cos(Math.Tau * i / samples.Length)) * 2 / samples.Length;
        }

        // Same window and amplitude convention as At(), sampled on a regular
        // grid for display. The fitted harmonic readings use the exact frequencies.
        internal double[] Spectrum(double reference, int rate)
        {
            int n = (int)BitOperations.RoundUpToPowerOf2((uint)(2*rate));
            var bins = new Complex[n];
            for (int i = 0; i < weighted.Length; i++) bins[i] = weighted[i];
            new Spectral.Plan(n).Forward(bins);
            double[] levels = new double[n/2+1];
            for (int i = 0; i < levels.Length; i++) levels[i] = Db(bins[i].Magnitude / reference);
            return levels;
        }

        internal Complex At(double frequency)
        {
            var advance = Complex.FromPolarCoordinates(1, step * frequency);
            var phase = Complex.FromPolarCoordinates(1, step * frequency * offset);
            var result = Complex.Zero;
            foreach (double x in weighted) { result += phase * x; phase *= advance; }
            return result;
        }
    }
}
