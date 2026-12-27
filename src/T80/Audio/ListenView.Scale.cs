using System.Drawing.Drawing2D;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private void Markers(VgaSurface font, long playhead)
    {
        if (!playing && Selection == null && probe == null && !Plan.Harmonics && bandStart == null) return;
        using var g = font.DrawingContext();
        g.SetClip(field);
        int scale = font.Scale;
        using var ink = new Pen(Color.White, scale);
        using var fine = new Pen(Color.FromArgb(140, 255, 255, 255), scale);
        if (Plan.Harmonics && fundamental > 0)
        {
            using var dotted = new Pen(Color.FromArgb(104, 255, 255, 255), scale) { DashPattern = [2, 5] };
            for (int n = 1; n <= 24 && n * fundamental <= Nyquist; n++)
            {
                float y = Y(n * fundamental);
                if (y < field.Top || y >= field.Bottom) continue;
                g.DrawLine(n == 1 ? fine : dotted, field.Left, y, field.Right - 1, y);
                g.DrawLine(ink, field.Right - 6 * scale, y, field.Right, y);
            }
        }
        if (Selection is { } s)
        {
            float x = X(s.Start), y = Y(s.High), w = X(s.End) - x, h = Y(s.Low) - y;
            using var wash = new SolidBrush(Color.FromArgb(28, Color.White));
            g.FillRectangle(wash, x, y, w, h);
            g.DrawRectangle(ink, x, y, w, h);
        }
        if (bandStart is int a && bandEnd is int b && Math.Abs(b - a) >= 3)
        {
            using var shade = new SolidBrush(Color.FromArgb(32, Color.White));
            foreach (var panel in new[] { field, spectrum })
            {
                g.SetClip(panel);
                g.FillRectangle(shade, panel.Left, Math.Min(a, b), panel.Width, Math.Abs(a - b));
                g.DrawLine(fine, panel.Left, a, panel.Right, a);
                g.DrawLine(fine, panel.Left, b, panel.Right, b);
            }
            return;
        }
        if (playing) g.DrawLine(ink, X(playhead), field.Top, X(playhead), field.Bottom);
        else if (probe is { } mouse)
        {
            if (!listening && field.Contains(mouse)) g.DrawLine(fine, mouse.X, field.Top, mouse.X, field.Bottom);
            g.DrawLine(fine, field.Left, mouse.Y, field.Right, mouse.Y);
            if (spectrum.Width > 0)
            {
                g.SetClip(spectrum);
                g.DrawLine(fine, spectrum.Left, mouse.Y, spectrum.Right, mouse.Y);
            }
        }
    }

    private static double Step(double minimum)
    {
        double unit = Math.Pow(10, Math.Floor(Math.Log10(minimum)));
        return minimum <= unit ? unit : minimum <= unit * 2 ? unit * 2 : minimum <= unit * 5 ? unit * 5 : unit * 10;
    }

    private IEnumerable<double> Ticks(double bottom, double top, double step)
    {
        if (upper - lower < 2.2)
        {
            for (double hz = Math.Ceiling(bottom / step) * step; hz <= top; hz += step)
                yield return hz;
        }
        else
        {
            yield return 0;
            if (Sweeping || measuring) { yield return 10; yield return 20; yield return 30; }
            yield return 50;
            for (int decade = 100; decade <= top; decade *= 10)
                foreach (int factor in new[] { 1, 2, 3, 5, 7 })
                    if (factor * decade <= top) yield return factor * decade;
        }
    }

    private long Reference => Reading?.TailDb != null ? capturePeak : tape.End;

    private void Scales(VgaSurface font)
    {
        int row = font.CellHeight, cell = font.CellWidth;
        int previous = field.Bottom + row;
        double bottom = Hertz(lower), top = Hertz(upper);
        double step = Math.Max(top >= 1000 ? 1 : .1, Step((top - bottom) * (2 * row) / field.Height));
        foreach (double hz in Ticks(bottom, top, step))
        {
            if (hz >= bottom)
            {
                int y = (int)Math.Round(Y(hz));
                int pos = Math.Clamp(y - row / 2, field.Top, field.Bottom - row);
                if (previous - pos >= row + 3 * font.Scale)
                {
                    string label = hz < 1000 ? $"{hz:0.#}" :
                        step < 100 && hz % 10 != 0 ? $"{hz:0}" : $"{hz / 1000:0.##}k";
                    if (label.Length > 5) label = $"{hz:0}";
                    int x = field.Right + (6 - label.Length) * cell / 2;
                    font.Print(label, x, pos, 5 * cell);
                    previous = pos;
                }
            }
        }

        // LISTEN shows age. A sweep has a fixed origin and counts forward.
        double interval = Step(Span / (double)Rate * (10 * cell) / field.Width);
        double offset = listening || Sweeping ? 0 : (Reference - to) / (double)Rate;
        for (double age = Math.Ceiling(offset / interval) * interval; age <= offset + Span / (double)Rate + 1e-8; age += interval)
        {
            string label = Reading?.TailDb != null ? Math.Abs(age) < .00005 ? "0 ms" : $"{-age * 1000:0.#} ms" :
                age == 0 ? "0s" : Sweeping ? $"{age:0.###}" : $"-{age:0.###}";
            long frames = (long)Math.Round((age - offset) * Rate);
            int x = (int)Math.Round(X(Sweeping ? frames : to - frames));
            font.Print(label, Math.Clamp(x - cell * label.Length / 2, field.Left, field.Right - label.Length * cell),
                field.Bottom, field.Width);
        }
        if (spectrum.Width > 0)
        {
            string left = $"{-Plan.Range - Plan.Gain:0.#}";
            string right = $"{0 - Plan.Gain:0.#} dB";
            font.Print(left, spectrum.Left, spectrum.Bottom, spectrum.Width);
            font.Print(right, spectrum.Right - right.Length * cell, spectrum.Bottom, right.Length * cell);
        }
    }

    private void Status(VgaSurface font, Rectangle area, long point)
    {
        string mode = rendering != null ? "SYNTH" : playing ? (fullBand ? "A/B" : "PLAY") :
            TestHeld ? TestLabel + " " + Channels[driveChannel] + (sweepPeak >= .999f ? " CLIPPED" : " HOLD") : sweepFile!=null ? "SIM CH1" :
            listening ? (input == ListenSource.Mic ? "MIC LIVE" : "PLAYBACK LIVE") :
            input switch { ListenSource.Mic => "MIC HOLD", ListenSource.Demo => "DEMO", _ => "PLAYBACK HOLD" };
        string text = $"{mode}  {Rate / 1000d:0.##} kHz  FFT {Plan.Size}  {Plan.Gain:+0.#;-0.#;0} dB  {Plan.Speed:0.#}x";
        if (bandText != null)
            text = (input == ListenSource.Mic || sweepFile!=null ? mode + "  " : "") + $"BAND Hz  {bandText}" + (invalidBand ? $"   ?  0-{Nyquist:0} Hz" : "");
        else if (bandStart is int a && bandEnd is int b)
            text = $"{mode}  BAND  {HzAt(Math.Max(a,b)):0.#}-{HzAt(Math.Min(a,b)):0.#} Hz";
        else if (error != null) text = error;
        else if (measuring && !TestHeld && !playing && rendering==null) text = SweepStatus();
        else
        {
            var reading = Selection is { } s
                ? $"{(s.End - s.Start) / (double)Rate:0.000}s  {s.Low:0}-{s.High:0} Hz"
                : probe is { } p ? (listening ? "" : $"{(point - Reference) / (double)Rate:0.000}s  ") + $"{HzAt(p.Y):0.0} Hz"
                : $"{(to - from) / (double)Rate:0.00}s";
            if (Plan.Harmonics) reading += fundamental > 0 ? $"  F0 {fundamental:0.0} Hz" : "  F0 --";
            else if (peakDb > -110) reading += $"  PEAK {peakHz:0} Hz {peakDb:0.0} dBFS";
            if ((text.Length + reading.Length + 4) * font.CellWidth > area.Width)
                text = $"{mode}  {Plan.Gain:+0.#;-0.#;0} dB  {Plan.Speed:0.#}x";
            if (lower > 0 || upper < Scale(Nyquist))
            {
                string band = $"{Hertz(lower):0.#}-{Hertz(upper):0.#} Hz";
                if (Hertz(upper) - Hertz(lower) <= 32 * Rate / (double)Plan.Size)
                    band += $"  {Rate / (double)Plan.Size:0.##} Hz/bin";
                if ((text.Length + reading.Length + band.Length + 7) * font.CellWidth > area.Width)
                    text = $"{mode}  {Plan.Gain:+0.#;-0.#;0} dB";
                text += "  " + band;
            }
            if ((text.Length + reading.Length + 4) * font.CellWidth > area.Width && lower == 0 && upper == Scale(Nyquist))
                text = mode;
            text += "   " + reading;
        }
        // Retain the operating keys before spending cells on FFT metadata.
        if (error == null && bandText == null && bandStart == null &&
            (TestHeld || (!measuring && input != ListenSource.Demo)))
        {
            int room = area.Width / font.CellWidth;
            string gain = $"{Plan.Gain:+0.#;-0.#;0} dB";
            if (text.Length + 5 + StatusKeys(80).Length > room && Selection == null &&
                !Plan.Harmonics && (TestHeld || lower == 0 && upper == Scale(Nyquist)))
            {
                string detail = probe is { } cursor ? (TestHeld ? $"{(point - Reference) * 1000d/Rate:0.#} ms  " : "") + $"{HzAt(cursor.Y):0.#} Hz" :
                    TestHeld && Reading?.TailDb != null ? $"PEAK {20 * Math.Log10(sweepPeak):0.0} dBFS" :
                    peakDb > -110 ? $"{peakHz:0} Hz {peakDb:0.0} dBFS" : $"{Rate/1000d:0.#} kHz";
                text = $"{mode}  {gain}  {detail}";
                if (probe == null && text.Length + 5 + StatusKeys(80).Length > room) text = $"{mode}  {gain}";
            }
        }
        int y = area.Bottom - font.CellHeight;
        font.Fill(new(area.Left, y, area.Width, font.CellHeight), White);
        font.Print(" " + text, area.Left, y, area.Width, Black, White);
        DrawStatusKeys(font, area, text.Length + 1);
        if (bandText != null)
        {
            int x = Math.Min(area.Right - 2 * font.Scale, area.Left + (10 + bandText.Length + (input == ListenSource.Mic || sweepFile!=null ? mode.Length + 2 : 0)) * font.CellWidth);
            font.Fill(new(x, y, 2 * font.Scale, font.CellHeight), Black);
        }
    }
}
