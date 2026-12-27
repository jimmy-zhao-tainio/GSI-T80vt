using System.Runtime.InteropServices;
using T80.Lisp;
using static T80.VgaSurface;

namespace T80.Audio;

// A ROOM take uses the same spectrum, waterfall and time base as LISTEN.
// This view receives a copy of the input. It never opens an audio endpoint.
internal sealed partial class ListenView
{
    private string? sweepLabel;
    private bool Sweeping => sweepLabel != null;
    private float sweepPeak;
    private byte[] wavePixels = [];
    private (long Start, long Length, long End, int W, int H, int Scale) waveCache;

    internal void AppendSweep(SweepFrame frame)
    {
        if (disposed || frame.Total is < 1 or > 518400 || frame.Offset != tape.End ||
            (Sweeping && to != frame.Total) || frame.Samples is not { Length: > 0 } bytes ||
            bytes.Length % sizeof(float) != 0 || bytes.Length / sizeof(float) > frame.Total - frame.Offset)
            return;
        if (!Sweeping)
        {
            sweepLabel = (frame.Simulated ? "SIM" : "MIC") + "  " + frame.Label;
            Plan = new ListenPlan(Size: 8192, Gain: 42, Range: 58);
            upper = Scale(2500);
            to = frame.Total;
        }
        var values = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        foreach (float x in values) sweepPeak = Math.Max(sweepPeak, Math.Abs(x));
        tape.Append(values);
        // Keep the floor at -100 dBFS and expand the scale for loud inputs.
        if (sweepPeak > 0)
        {
            double gain = Math.Clamp(-6 * Math.Ceiling(20 * Math.Log10(sweepPeak) / 6), 0, 42);
            if (gain != Plan.Gain) Plan = Plan with { Gain = gain, Range = 100 - gain };
        }
    }

    private void SweepReadout(VgaSurface font, Rectangle area, int wave)
    {
        long end = tape.End;
        int cell = font.CellWidth, row = font.CellHeight, bottom = area.Bottom - row;
        int cursor = (int)Math.Round(X(end));
        DrawWavePanel(font, bottom, wave);
        if (end < to)
        {
            font.Fill(new(cursor, field.Top, font.Scale, field.Height), Dim);
            if (wave > 0) font.Fill(new(cursor, bottom - wave, font.Scale, wave), White);
        }
        string state = end == to ? "RECOVER" : $"{end / (double)Rate:0.0} / {to / (double)Rate:0.0} s";
        string info = $" ROOM  {sweepLabel}    {state}";
        if (info.Length > area.Width / cell) info = $" {sweepLabel}  {state}";
        if (info.Length > area.Width / cell) info = $" {sweepLabel![..3]}  {state}";
        if (peakDb > -100 && end < to && info.Length + 24 < area.Width / cell)
            info += $"    {peakHz:0} Hz   {peakDb:0.0} dBFS";
        font.Fill(new(area.Left, bottom, area.Width, row), White);
        font.Print(info, area.Left, bottom, area.Width, Black, White);
    }

    private void DrawWavePanel(VgaSurface font, int bottom, int wave)
    {
        int row = font.CellHeight;
        if (wave > 0)
        {
            int middle = bottom - wave / 2;
            Waveform(font, new Rectangle(field.X, bottom - wave, field.Width, wave), from, Span);
            if (!Sweeping) DrawReadings(font, bottom-wave, wave);
            else if (spectrum.Width > 0)
            {
                int y = middle - row;
                font.Print("PEAK", spectrum.Left, y, spectrum.Width);
                string db = sweepPeak > 0 ? $"{20 * Math.Log10(sweepPeak):0.0} dBFS" : "-- dBFS";
                font.Print(db, spectrum.Left, y + row, spectrum.Width, White);
            }
        }
    }

    private void Waveform(VgaSurface font, Rectangle rect, long start, long length)
    {
        // Eight subcolumns retain very short transients without turning the
        // upper end of a fast sweep into a solid block. Integrate the spans
        // with a difference array, then map their coverage to intensity.
        const int slices = 8;
        ReadOnlySpan<byte> ink = [0, 71, 100, 122, 141, 158, 173, 187, 200];
        int w = rect.Width, h = rect.Height, mid = h / 2;
        // A frozen minute of audio need only be reduced once per time range.
        var cache = (start, length, tape.End, w, h, font.Scale);
        if (!Sweeping && cache == waveCache) { font.Blit(rect, wavePixels); return; }
        waveCache = cache;
        if (wavePixels.Length != w * h) wavePixels = new byte[w * h];
        else Array.Clear(wavePixels);
        // Leave the quiet lead-in quiet. A very low noise floor should
        // never fill the strip before the first reference arrives.
        const float minimumPeak = .003981072f; // -48 dBFS
        float peak = Sweeping || TestHeld ? sweepPeak : waveformPeak;
        float scale = (mid - 4 * font.Scale) / Math.Max(Sweeping ? minimumPeak : 1e-8f, peak);
        int n = (int)((length + w - 1) / w);
        Span<float> window = signal.Length >= n ? signal : new float[n];
        Span<int> edges = h <= 1024 ? stackalloc int[h + 1] : new int[h + 1];
        long end = tape.End;
        float last = 0;
        for (int x = 0; x < w; x++)
        {
            long first = start + x * length / w;
            if (first >= end) break;
            int count = Math.Max(1, (int)(start + (x + 1) * length / w - first));
            int size = (int)Math.Min(end - first, count);
            tape.Read(first, window[..size]);
            edges.Clear();
            for (int k = 0; k < slices; k++)
            {
                int begin = k * count / slices;
                if (begin >= size) break;
                int stop = Math.Min(size, (k + 1) * count / slices);
                float low = last, high = last;
                for (int i = begin; i < stop; i++)
                {
                    last = window[i];
                    low = Math.Min(low, last);
                    high = Math.Max(high, last);
                }
                edges[mid - (int)Math.Round(high * scale)]++;
                edges[mid - (int)Math.Round(low * scale) + 1]--;
            }
            int cover = 0;
            for (int y = 0; y < h; y++)
            {
                cover += edges[y];
                wavePixels[y * w + x] = ink[cover];
            }
        }
        font.Blit(rect, wavePixels);
    }
}
