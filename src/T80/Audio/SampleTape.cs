namespace T80.Audio;

// Absolute frame numbers survive wrap. Allocate a second at a time so that
// a quick look doesn't leave a minute of empty floats in scrollback.
internal sealed class SampleTape(int rate)
{
    internal const int Seconds = 60;
    private readonly float[][] pages = new float[Seconds][];
    private readonly object gate = new();
    private long end;
    internal int Rate { get; } = rate;
    internal long End => Interlocked.Read(ref end);
    internal long First => Math.Max(0, End - Seconds * Rate);

    internal void Append(ReadOnlySpan<float> input)
    {
        lock (gate)
        {
            long at = end;
            while (!input.IsEmpty)
            {
                var page = pages[at / Rate % Seconds] ??= new float[Rate];
                int offset = (int)(at % Rate);
                int n = Math.Min(input.Length, Rate - offset);
                input[..n].CopyTo(page.AsSpan(offset));
                input = input[n..];
                at += n;
            }
            Interlocked.Exchange(ref end, at);
        }
    }

    // Zero-pad FFT windows at either edge without reading a newer revolution.
    internal void Read(long at, Span<float> output)
    {
        lock (gate)
        {
            var first = First;
            if (at < first)
            {
                int n = (int)Math.Min(first - at, output.Length);
                output[..n].Clear();
                output = output[n..];
                at += n;
            }
            while (at < end && !output.IsEmpty)
            {
                int offset = (int)(at % Rate);
                int n = (int)Math.Min(Math.Min(output.Length, Rate - offset), end - at);
                pages[at / Rate % Seconds].AsSpan(offset, n).CopyTo(output);
                output = output[n..];
                at += n;
            }
            output.Clear();
        }
    }

    internal float[] Slice(long from, long to)
    {
        lock (gate)
        {
            from = Math.Clamp(from, First, end);
            var samples = new float[Math.Clamp(to, from, end) - from];
            Read(from, samples);
            return samples;
        }
    }

    // A repeatable set of partials, wideband impulses, and opposing sweeps.
    // The operator can listen to the same selection at different FFT lengths.
    internal static SampleTape Calibration()
    {
        const int rate = 48000;
        const double tau = Math.Tau;
        var tape = new SampleTape(rate);
        float[] samples = new float[rate * 12];
        int[] steps = [0, 7, 12, 14, 3, 10, 7, 12, 0, 5, 15, 14, 12, 10, 7, 3];
        var noise = new Random(80);
        double carrier = 0, up = 0, down = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double t = (double)i / rate;
            double beat = t % .75;
            double hz = 110 * Math.Pow(2, steps[(int)(t / .75)] / 12d);
            carrier += tau * hz * (1 + .004 * Math.Sin(t * tau * 5)) / rate;
            double sound = 0;
            for (int k = 1; k <= 18; k++)
                sound += Math.Sin(carrier * k) * Math.Exp(-beat * (2 + k * .5)) / k;
            sound *= .23 * Math.Min(1, beat * 150) * Math.Min(1, (.75 - beat) * 55);
            sound += .085 * (noise.NextDouble() * 2 - 1) * Math.Exp(-65 * (t % .375));
            double sweep = .5 - .5 * Math.Cos(tau * t / 12);
            up += tau * (340 * Math.Pow(36, sweep)) / rate;
            down += tau * (85 * Math.Pow(64, 1 - sweep)) / rate;
            sound += .038 * Math.Sin(up) + .05 * Math.Sin(down);
            samples[i] = (float)(sound * Math.Min(1, Math.Min(t, 12 - t) * 50));
        }
        tape.Append(samples);
        return tape;
    }
}
