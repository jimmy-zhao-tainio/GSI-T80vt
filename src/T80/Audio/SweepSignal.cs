namespace T80.Audio;

// LISTEN playback, its analysis reference and MIST's offline excitation
// all use these exact float samples. No playback device participates here.
internal static class SweepSignal
{
    internal static float[] Create(int rate, out double high)
    {
        if (rate is < 8000 or > 192000) throw new IOException("Sweep requires an 8-192 kHz input");
        high = Math.Min(20000, rate * .45);
        var signal = new float[6 * rate];
        double slope = Math.Log(high / 20) / 6;
        double level = Math.Pow(10, -36 / 20d);
        for (int i = 0; i < signal.Length; i++)
        {
            double phase = Math.Tau * 20 / slope * (Math.Exp(slope * i / rate) - 1);
            double edge = Math.Min(i, signal.Length - 1 - i) / (.04 * rate);
            double fade = edge < 1 ? .5 - .5 * Math.Cos(Math.PI * edge) : 1;
            signal[i] = (float)(level * fade * Math.Sin(phase));
        }
        return signal;
    }
}
