using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // Statistics follow the held time selection, including the full bandwidth
    // stored in a saved file. Cache against the tape and its absolute extent.
    private (long Start, long End) seen;
    private long waveformEnd;
    private double heldRms;
    private float heldPeak, waveformPeak;

    private void HeldLevels()
    {
        if (waveformEnd != tape.End)
        {
            waveformEnd = tape.End;
            (waveformPeak, heldRms) = Levels(tape.First, tape.End);
            heldPeak = waveformPeak;
            seen = (tape.First, tape.End);
        }
        var extent = (Selection?.Start ?? tape.First, Selection?.End ?? tape.End);
        if (seen == extent) return;
        seen = extent;
        (heldPeak, heldRms) = Levels(seen.Start, seen.End);
    }

    private (float Peak, double Rms) Levels(long first, long end)
    {
        double energy = 0;
        float peak = 0;
        Span<float> chunk = stackalloc float[2048];
        for (long at = first; at < end; at += chunk.Length)
        {
            var samples = chunk[..(int)Math.Min(end-at, chunk.Length)];
            tape.Read(at, samples);
            foreach (float x in samples)
            {
                peak = Math.Max(peak, Math.Abs(x));
                energy += (double)x * x;
            }
        }
        return (peak, Math.Sqrt(energy / Math.Max(1, end - first)));
    }

    private void DrawReadings(VgaSurface font, int top, int height)
    {
        int row = font.CellHeight, cell = font.CellWidth, columns = spectrum.Width / cell;
        if (height < 2 * row || columns < 10) return;
        int line = top;
        void Pair(string label, string value, bool bright = false)
        {
            if (line + row > top + height) return;
            int x = spectrum.Right - value.Length * cell;
            if (x - spectrum.Left >= (label.Length + 1)*cell)
                font.Print(label, spectrum.Left, line, x - spectrum.Left - cell, bright ? White : Dim);
            font.Print(value, Math.Max(x,spectrum.Left), line, spectrum.Width, bright ? White : Dim);
            line += row;
        }
        string Db(double db) => db <= -200 ? "--" : $"{db:0.0}";
        string Level(double x) => x > 0 ? Db(20 * Math.Log10(x)) : "--";
        if (Reading is not { } r)
        {
            Pair(Selection == null ? "TAKE" : "TIME", "dBFS", true);
            Pair("PEAK", Level(heldPeak));
            Pair("RMS", Level(heldRms));
            if (heldRms > 0) Pair("CREST", Level(heldPeak/heldRms)+" dB");
            return;
        }

        if (r.Issue is { } issue)
        {
            Pair("", issue, true);
            Pair("PEAK", Level(r.Peak)+" dBFS");
            Pair("QUIET", Db(r.QuietDb)+" dBFS");
        }
        else if (r.HarmonicDb is { } harmonics)
        {
            Pair("THD", r.ThdPercent is double p ? p < .001 ? "<0.001%" : $"{p:0.###}%" : "UNRESOLVED", true);
            for (int i = 0; i < harmonics.Length; i++)
                Pair($"H{i+2}", harmonics[i] is double h ? $"{h:0.0} dBc" : "--");
            Pair("F0", $"{r.Frequency:0.00} Hz");
        }
        else if (r.BandsDb is { } bands)
        {
            string high = SweepHigh >= 10000 ? $"{SweepHigh/1000:0.#}k" : $"{(int)SweepHigh}";
            Pair(columns < 16 ? "RMS" : "2 s RMS", "dBFS", true);
            Pair("20-200", Db(bands[0]));
            Pair("200-2k", Db(bands[1]));
            Pair($"2k-{high}", Db(bands[2]));
            Pair("TOTAL", Db(r.LevelDb), true);
            Pair("QUIET", Db(r.QuietDb));
        }
        else if (r.TailDb is { } tail)
        {
            Pair(columns < 16 ? "ms" : "RMS", "dBFS", true);
            for (int i = 0; i < 4; i++)
                Pair(columns < 16 ? $"{50*i}" : $"{50*i}-{50*(i+1)} ms", Db(tail[i]));
            Pair("QUIET", Db(r.QuietDb));
        }
    }
}
