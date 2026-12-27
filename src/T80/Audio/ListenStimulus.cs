using System.Numerics;

namespace T80.Audio;

internal enum Stimulus { Sweep, Pulse, White, Pink, Burst, Tone }

internal static class ListenStimulus
{
    internal static readonly Stimulus[] Choices = Enum.GetValues<Stimulus>();
    internal static string Label(this Stimulus test) => test switch
    {
        Stimulus.Sweep => "SWEEP",
        Stimulus.Pulse => "PULSE",
        Stimulus.White => "WHITE",
        Stimulus.Pink => "PINK",
        Stimulus.Burst => "BURST",
        Stimulus.Tone => "TONE",
        _ => throw new ArgumentOutOfRangeException(nameof(test))
    };

    // The sweep has its own exact reference. All other tests are raw
    // microphone captures. Peak normalization is applied to the drive only.
    internal static float[] Create(Stimulus test, int rate, int frequency)
    {
        if (rate is < 8000 or > 192000) throw new IOException("Test requires an 8-192 kHz input");
        double[] samples = test switch
        {
            Stimulus.Pulse => Pulse(rate),
            Stimulus.White or Stimulus.Pink => Noise(rate, test == Stimulus.Pink),
            Stimulus.Burst => Burst(rate, frequency),
            Stimulus.Tone => Tone(rate, frequency),
            _ => throw new ArgumentOutOfRangeException(nameof(test))
        };
        // Include silence before and after the transient in the render buffer.
        var signal = new float[samples.Length + rate / 5];
        double gain = Math.Pow(10, -36 / 20d) / samples.Max(Math.Abs);
        for (int i = 0; i < samples.Length; i++)
            signal[rate / 20 + i] = (float)(samples[i] * gain);
        return signal;
    }

    // A flat middle section for H2-H5, with a raised-cosine gate on each end.
    private static double[] Tone(int rate, int hz)
    {
        var tone = new double[2 * rate];
        int ramp = rate / 20;
        for (int i = 0; i < tone.Length; i++)
        {
            int edge = Math.Min(i, tone.Length - 1 - i);
            double gain = edge >= ramp ? 1 : .5 - .5 * Math.Cos(Math.PI * edge / ramp);
            tone[i] = gain * Math.Sin(Math.Tau * hz * i / rate);
        }
        return tone;
    }

    private static double[] Burst(int rate, int hz)
    {
        int count = (int)Math.Round(6d * rate / hz);
        var burst = new double[count + 1];
        for (int i = 0; i <= count; i++)
        {
            double phase = Math.Tau * i / count;
            burst[i] = Math.Sin(6 * phase) * (.5 - .5 * Math.Cos(phase));
        }
        return burst;
    }

    // Deterministic random phase. Unit power per bin for white, 1/f
    // power per bin for pink. Use conjugate pairs for a real waveform.
    private static double[] Noise(int rate, bool pink)
    {
        var samples = new double[3 * rate];
        int n = (int)BitOperations.RoundUpToPowerOf2((uint)samples.Length);
        var bins = new Complex[n];
        var random = new Random(80);
        int start = (int)Math.Ceiling(20d * n / rate);
        int stop = (int)Math.Floor(Math.Min(20000, .45 * rate) * n / rate);
        for (int k = start; k <= stop; k++)
        {
            bins[k] = Complex.FromPolarCoordinates(pink ? 1 / Math.Sqrt(k) : 1, Math.Tau * random.NextDouble());
            bins[n-k] = Complex.Conjugate(bins[k]);
        }
        new Spectral.Plan(n).Forward(bins);
        int ramp = rate / 50;
        for (int i = 0; i < samples.Length; i++)
        {
            int edge = Math.Min(i, samples.Length - 1 - i);
            double gain = edge >= ramp ? 1 : .5 - .5 * Math.Cos(Math.PI * edge / ramp);
            samples[i] = bins[i].Real * gain;
        }
        return samples;
    }

    // Hann windowed sinc with a smooth zero-mean correction.
    private static double[] Pulse(int rate)
    {
        int radius = rate / 100; // 20 ms total window
        double cutoff = Math.Min(12000d / rate, .4);
        var pulse = new double[2 * radius + 1];
        double sum = 0, weight = 0;
        double Window(int i) => .5 + .5 * Math.Cos(Math.PI * i / radius);
        for (int i = -radius; i <= radius; i++)
        {
            double w = Window(i);
            double tap = i == 0 ? 2 * cutoff : Math.Sin(Math.Tau * cutoff * i) / (Math.PI * i);
            pulse[i + radius] = w * tap;
            sum += w * tap;
            weight += w;
        }
        for (int i = -radius; i <= radius; i++)
            pulse[i + radius] -= Window(i) * (sum / weight);
        return pulse;
    }
}
