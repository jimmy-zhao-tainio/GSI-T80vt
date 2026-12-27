using System.Diagnostics;
using System.Drawing.Drawing2D;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // One column per time step. A cached column holds half-dB readings,
    // independent of display gain. The slot stamp is an absolute time index.
    private (int Width, int Height, long Span, double Low, double High, int N) geometry;
    private long[] stamps = [];
    // The frequency axis can move independently of the sample clock.
    // Keep the unprojected columns only for the active transcript block.
    private float[] history = [];
    private long[] historyFrames = [];
    private bool focused = true;
    private byte[] levels = [], pixels = [];
    private readonly byte[] palette = new byte[256];
    private float[] signal = [], bins = [], curve = [], peaks = [];
    private double[] rows = [];
    private bool rebuilding;
    private long peakTime;
    private double fundamental, peakHz;
    private float peakDb;

    private void ResetPlot()
    {
        seen = default;
        waveformEnd = 0;
        waveCache = default;
        waveformPeak = heldPeak = 0;
        heldRms = 0;
        geometry = default;
        history = [];
        historyFrames = [];
        stamps = [];
        levels = pixels = [];
        signal = bins = curve = peaks = [];
        rows = [];
        peakTime = 0;
        rebuilding = false;
    }

    private void PreparePlot()
    {
        var next = (field.Width, field.Height, Span, lower, upper, Plan.Size);
        if (geometry == next) return;
        if (geometry.Width != field.Width || geometry.N != Plan.Size)
        {
            stamps = new long[field.Width];
            signal = new float[Plan.Size];
            bins = new float[Plan.Size / 2 + 1];
            history = [];
            historyFrames = [];
        }
        if (geometry.Height != field.Height || geometry.Width != field.Width)
        {
            pixels = new byte[field.Width * field.Height];
            levels = new byte[pixels.Length];
            curve = new float[field.Height];
            peaks = new float[field.Height];
            rows = new double[field.Height + 1];
        }
        geometry = next;
        Array.Fill(stamps, long.MinValue);
        Array.Fill(peaks, -144f);
        for (int y = 0; y <= field.Height; y++)
            rows[y] = HzAt(field.Top + y) * Plan.Size / Rate;
    }

    // Sample a narrow row by interpolation. At high frequencies a row covers
    // many bins, so retain the strongest one instead of skipping thin lines.
    private float Level(int y)
    {
        double f = rows[y];
        int i = Math.Min((int)f, bins.Length - 2);
        double value = bins[i] + (bins[i + 1] - bins[i]) * (f - i);
        double start = (rows[y + 1] + f) * .5;
        int last = (int)((rows[Math.Max(0, y - 1)] + f) * .5);
        for (int j = (int)Math.Ceiling(start); j <= last; j++) value = Math.Max(value, bins[j]);
        return (float)value;
    }

    private void Analyze(long center)
    {
        tape.Read(center - signal.Length / 2, signal);
        Spectral.Analyze(signal, bins);
    }

    private double Brightness(double db) => Math.Clamp(1 + (db + Plan.Gain) / Plan.Range, 0, 1);

    private void Waterfall(VgaSurface font)
    {
        int w = field.Width, h = field.Height;
        double hop = Span / (w - 1d);
        if (focused && !Sweeping && history.Length == 0 && (long)w * bins.Length <= 16 * 1024 * 1024)
        {
            history = new float[w * bins.Length];
            historyFrames = new long[w];
            Array.Fill(historyFrames, long.MinValue);
        }
        long origin = (long)(listening ? Math.Floor(from / hop) : Math.Round(from / hop));
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 100;
        long first = tape.First, end = tape.End;
        rebuilding = false;
        for (int x = w - 1; x >= 0; x--)
        {
            long stamp = origin + x;
            int slot = (int)((stamp % w + w) % w);
            if (stamps[slot] == stamp) continue;
            long center = (long)Math.Round(stamp * hop);
            // A sweep fills a fixed time axis from left to right. Never
            // cache an incomplete FFT window as silence ahead of the mic.
            if (Sweeping && end < to && center + Plan.Size / 2 > end) continue;
            if (center < first || center > end)
            {
                levels.AsSpan(slot * h, h).Clear();
                stamps[slot] = stamp;
                continue;
            }
            if (history.Length == 0) Analyze(center);
            else
            {
                var column = history.AsSpan(slot * bins.Length, bins.Length);
                if (historyFrames[slot] == center) column.CopyTo(bins);
                else
                {
                    Analyze(center);
                    bins.CopyTo(column);
                    historyFrames[slot] = center;
                }
            }
            for (int y = 0; y < h; y++)
                levels[slot * h + y] = (byte)Math.Clamp((int)(255 + 2 * Level(y)), 0, 255);
            stamps[slot] = stamp;
            // Keep the window responsive when refitting a minute at 16K.
            if (Stopwatch.GetTimestamp() >= deadline && x > 0) { rebuilding = true; break; }
        }

        // A brief impulse occupies a fraction of the window. Keep its weaker
        // bins visible while retaining the same absolute floor and ceiling.
        double gamma = TestHeld && Signal == Stimulus.Pulse ? .82 : 1.65;
        for (int i = 1; i < palette.Length; i++)
            palette[i] = (byte)(255 * Math.Pow(Brightness((i - 255) * .5), gamma));
        for (int x = 0; x < w; x++)
        {
            long stamp = origin + x;
            int slot = (int)((stamp % w + w) % w);
            bool valid = stamps[slot] == stamp;
            for (int y = 0; y < h; y++) pixels[y * w + x] = valid ? palette[levels[slot * h + y]] : (byte)0;
        }
        font.Blit(field, pixels);
    }

    private void Trace(VgaSurface font, long sample)
    {
        if (Reading?.MeanSpectrum is { } mean && mean.Length == bins.Length &&
            probe == null && Selection == null && !playing) mean.CopyTo(bins, 0);
        else Analyze(sample);
        fundamental = pinnedHz > 0 ? pinnedHz : Spectral.Fundamental(bins, Rate);
        peakDb = -144;
        peakHz = 0;
        int first = Math.Max(1, (int)Math.Ceiling(rows[^1]));
        int last = Math.Min(bins.Length - 1, (int)rows[0]);
        for (int i = first; i <= last; i++)
            if (bins[i] > peakDb) { peakDb = bins[i]; peakHz = (double)i * Rate / Plan.Size; }
        var now = Stopwatch.GetTimestamp();
        float fall = (float)Stopwatch.GetElapsedTime(peakTime, now).TotalSeconds * 14;
        peakTime = now;
        for (int i = 0; i < curve.Length; i++)
        {
            curve[i] = Level(i);
            peaks[i] = listening || Sweeping ? Math.Max(curve[i], peaks[i] - fall) : curve[i];
        }
        if (spectrum.Width == 0) return;
        using var g = font.DrawingContext();
        g.SetClip(spectrum);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = spectrum.Width - 1, scale = font.Scale;
        var line = new PointF[curve.Length + 2];
        var hold = new PointF[curve.Length];
        for (int i = 0; i < curve.Length; i++)
        {
            line[i] = new(spectrum.Left + (float)(Brightness(curve[i]) * w), spectrum.Top + i);
            hold[i] = new(spectrum.Left + (float)(Brightness(peaks[i]) * w), spectrum.Top + i);
        }
        line[^2] = new(spectrum.Left, spectrum.Bottom - 1);
        line[^1] = new(spectrum.Left, spectrum.Top);
        using var shade = new LinearGradientBrush(spectrum, Color.FromArgb(8,8,8), Color.FromArgb(72,72,72), 0f);
        g.FillPolygon(shade, line);
        if (listening || Sweeping)
        {
            using var memory = new Pen(Color.FromArgb(100,100,100), scale);
            g.DrawLines(memory, hold);
        }
        using var ink = new Pen(Color.White, scale);
        g.DrawLines(ink, line[..^2]);
    }

    internal override void Draw(VgaSurface font, Rectangle area)
    {
        font.Fill(area, Black);
        int row = font.CellHeight, cell = font.CellWidth;
        if (area.Width < 14 * cell || area.Height < 5 * row || disposed) return;
        setupBounds=Rectangle.Empty;
        if (ShowingInference) { DrawInference(font,area); return; }
        if (ShowResponse) { DrawResponse(font,area); return; }
        if (ShowingTone) { DrawTone(font,area); return; }
        if (sweepFile!=null && Report==null)
        {
            int y=area.Bottom-row;
            font.Fill(new(area.Left,y,area.Width,row),White);
            string state=error??(readingFile!=null?"ANALYZE":"No sweep response");
            font.Print($" SIM CH1  {state}  {sweepFile}",area.Left,y,area.Width,Black,White);
            return;
        }
        if (SettingUp && area.Height>=10*row)
        {
            DrawSetup(font,area);
            area=Rectangle.FromLTRB(area.Left,setupBounds.Bottom+row/2,area.Right,area.Bottom);
        }
        if (Span == 0) Fit(12);
        int gutter = 6 * cell;
        int side = area.Width >= 36 * cell ? area.Width * 23 / 100 : 0;
        bool held = TestHeld || (!measuring && !Sweeping && sweepFile == null && input != ListenSource.Demo &&
            !listening && tape.End > tape.First && anchor == null);
        int wave = Sweeping && area.Height >= 10 * row ? area.Height / 5 :
            held && area.Height >= 12 * row ? Math.Min(area.Height / 3, (TestHeld ? 6 : 4) * row) : 0;
        if (held && side > 0 && area.Width >= 44 * cell)
            side = Math.Max((area.Width >= 54 * cell ? 18 : 15) * cell, side);
        field = new(area.Left, area.Top, area.Width - side - gutter, area.Height - row * 2 - wave);
        spectrum = new(area.Right - side, field.Top, side, field.Height);
        if (listening)
        {
            long length = Math.Max(Rate / 4, Span);
            to = Math.Max(0, tape.End - Plan.Size / 2);
            from = to - length;
        }
        PreparePlot();
        Waterfall(font);
        if (Sweeping)
        {
            Trace(font, Math.Max(0, tape.End - Plan.Size / 2));
            Scales(font);
            SweepReadout(font, area, wave);
            return;
        }
        long playhead = Math.Min(sounding.End, sounding.Start + (long)(playClock.Elapsed.TotalSeconds * Rate * Plan.Speed));
        // A stationary pointer can sit over seconds of empty history at
        // startup. Only scrub the spectrum once the capture is on hold.
        long point = playing ? playhead : listening ? to :
            probe is { } p && field.Contains(p) ? FrameAt(p.X) :
            Selection is { } s ? (s.Start + s.End) / 2 :
            TestHeld && capturePeak >= from && capturePeak < to ? capturePeak :
            (Math.Max(tape.First,from) + to) / 2;
        Trace(font, point);
        Markers(font, playhead);
        Scales(font);
        if (held && wave > 0)
        {
            if (!TestHeld) HeldLevels();
            int bottom = area.Bottom - row;
            DrawWavePanel(font, bottom, wave);
            if ((playing || probe is { } pos && field.Contains(pos)) && point >= from && point <= to)
                font.Fill(new((int)Math.Round(X(point)),bottom-wave,font.Scale,wave),Dim);
            if (Selection is { } selected)
                foreach (long at in new[] { selected.Start, selected.End })
                    if (at >= from && at <= to)
                        font.Fill(new((int)Math.Round(X(at)),bottom-wave,font.Scale,wave),White);
        }
        Status(font, area, point);
    }
}
