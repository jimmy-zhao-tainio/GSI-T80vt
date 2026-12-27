using System.Globalization;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private Rectangle field, spectrum;
    private Point? anchor, probe;
    private int? bandStart, bandEnd;
    private string? bandText;
    private bool invalidBand;
    internal bool EnteringBand => bandText != null;
    internal Rectangle Spectrum => spectrum;
    private long from, to;
    private double lower, upper, pinnedHz;
    internal Rectangle Field => field;
    internal long Span => to - from;

    // The bend keeps bass frequencies resolvable without stretching DC.
    private double Bend => Sweeping || measuring ? 45 : 200;
    private double Scale(double hz) => Math.Log(1 + hz / Bend);
    private double Hertz(double scaled) => Bend * (Math.Exp(scaled) - 1);
    private double XFraction(int x) => Math.Clamp((x - field.Left) / (double)Math.Max(1, field.Width - 1), 0, 1);
    private double YFraction(int y) => Math.Clamp((field.Bottom - 1 - y) / (double)Math.Max(1, field.Height - 1), 0, 1);
    internal long FrameAt(int x) => from + (long)Math.Round(XFraction(x) * Span);
    internal double HzAt(int y) => Math.Clamp(Hertz(lower + YFraction(y) * (upper - lower)), 0, Nyquist);
    private float X(long frame) => (float)(field.Left + (frame - from) * (field.Width - 1d) / Math.Max(1, Span));
    private float Y(double hz) => (float)(field.Bottom - 1 - (Scale(hz) - lower) / (upper - lower) * (field.Height - 1));

    private void Fit(double? seconds = null)
    {
        lower = 0;
        upper = Scale(Nyquist);
        to = tape.End;
        from = to - (seconds != null ? (long)(seconds * Rate) : Math.Max(Rate / 4, to - tape.First));
    }

    private void SetFrequency(double bottom, double height)
    {
        double max = Scale(Nyquist);
        height = Math.Clamp(height, max - Scale(Nyquist - 1), max);
        lower = Math.Clamp(bottom, 0, max - height);
        upper = Math.Min(max, Math.Max(lower + height, Scale(Hertz(lower) + 1)));
    }

    private void SetTime(double start, double length)
    {
        long end = tape.End;
        long len = Math.Clamp((long)Math.Round(length), Rate / 16, Math.Max(Rate / 16, end - tape.First));
        from = Math.Clamp((long)Math.Round(start), Math.Min(tape.First, end - len), end - len);
        to = from + len;
    }

    private void Pan(double x, double y)
    {
        if (x != 0) SetTime(from + Span * x, Span);
        if (y != 0) SetFrequency(lower + (upper - lower) * y, upper - lower);
    }

    internal void Wheel(Point point, double steps, bool horizontal, Keys modifiers)
    {
        if (ShowingTone || ShowResponse || SettingUp || measurement != null || field.Width < 2) return;
        // A webview may already have converted Shift+wheel to deltaX.
        if (horizontal && (modifiers & Keys.Shift) == 0) { Freeze(); Pan(-.06 * steps, 0); return; }
        double factor = Math.Pow(2, -Math.Clamp(steps, -15, 15) / 3);
        bool frequencyOnly = (modifiers & Keys.Shift) != 0 || spectrum.Contains(point);
        if (!frequencyOnly)
        {
            Freeze();
            double width = Span * factor;
            SetTime(from + XFraction(point.X) * (Span - width), width);
        }
        if (frequencyOnly || (modifiers & Keys.Control) == 0)
        {
            double height = (upper - lower) * factor;
            // Keep DC in view when approaching the bass end. An explicit
            // band with a nonzero floor still zooms about the pointer.
            double anchor = lower == 0 && HzAt(point.Y) <= 100 ? 0 : YFraction(point.Y);
            SetFrequency(lower + anchor * (upper - lower - height), height);
        }
    }

    private void ZoomSelection()
    {
        if (Selection is not { } s) return;
        double a = Scale(s.Low), b = Scale(s.High);
        double w = s.End - s.Start;
        SetTime(s.Start - w * .05, w * 1.1);
        SetFrequency(a - (b - a) * .05, (b - a) * 1.1);
    }

    internal bool Probe(Point point)
    {
        var before = probe;
        probe = field.Contains(point) || spectrum.Contains(point) ? point : null;
        return probe != before;
    }

    internal void Press(Point point, bool right, bool twice)
    {
        if (SettingUp)
        {
            if (setupBounds.Contains(point) && !twice)
            {
                int line=(point.Y-setupBounds.Top)*5/setupBounds.Height;
                if (line==4)
                {
                    if (signalChoices.Count==0) CycleTest(right?-1:1);
                    else foreach (var choice in signalChoices)
                        if (choice.Bounds.Contains(point)) { SelectTest(choice.Signal); break; }
                    return;
                }
                var key=line switch
                {
                    0=>Keys.O, 1=>Keys.M, 2=>Keys.C, _=>Keys.B
                };
                if (RawTest && key == Keys.C)
                {
                    if (Signal is Stimulus.Tone or Stimulus.Burst) CycleFrequency(right ? -1 : 1);
                    return;
                }
                if (RawTest && key == Keys.B && right) { driveChannel=(driveChannel+2)%3; return; }
                if (key==Keys.B) MeasurementKey(key);
                else if (!right || key!=Keys.C) ConfigureSweep(key,right?-1:1);
            }
            return;
        }
        if (ShowingTone || ShowResponse || measurement != null) return;
        CancelGesture();
        if (spectrum.Contains(point))
        {
            if (right) { pinnedHz = 0; Plan = Plan with { Harmonics = false }; }
            else bandStart = bandEnd = point.Y;
            return;
        }
        if (!field.Contains(point)) return;
        Freeze();
        StopSound();
        if (twice) { if (Selection != null) ZoomSelection(); else Fit(); return; }
        if (!right) anchor = point;
    }

    internal void Drag(Point point, Point last, bool right)
    {
        if (ShowingTone || ShowResponse || SettingUp || measurement != null) return;
        if (bandStart != null) bandEnd = Math.Clamp(point.Y, field.Top, field.Bottom - 1);
        else if (right && field.Width > 0 && !listening)
            Pan((last.X - point.X) / (double)field.Width, (point.Y - last.Y) / (double)field.Height);
        else if (anchor is { } origin) Select(origin, point);
    }

    private void Select(Point a, Point b)
    {
        long start = Math.Max(tape.First, FrameAt(Math.Min(a.X, b.X)));
        long end = Math.Min(tape.End, FrameAt(Math.Max(a.X, b.X)));
        double low = HzAt(Math.Max(a.Y, b.Y)), high = HzAt(Math.Min(a.Y, b.Y));
        // A horizontal stroke selects time alone. A vertical stroke isolates
        // a band over the whole visible interval.
        if (Math.Abs(a.Y - b.Y) < 3) { low = 0; high = Nyquist; }
        if (Math.Abs(a.X - b.X) < 3)
        {
            if (Math.Abs(a.Y - b.Y) < 3) { Selection = null; return; }
            start = Math.Max(from, tape.First);
            end = Math.Min(to, tape.End);
        }
        Selection = start < end && low < high ? new Passage(start, end, low, high) : null;
    }

    internal void Release(Point point, bool right)
    {
        if (!right && bandStart is int y)
        {
            if (Math.Abs(y - point.Y) < 3)
            {
                pinnedHz = HzAt(y);
                Plan = Plan with { Harmonics = pinnedHz > 0 };
            }
            else
            {
                double start = Scale(HzAt(Math.Max(y, point.Y)));
                SetFrequency(start, Scale(HzAt(Math.Min(y, point.Y))) - start);
            }
        }
        else if (!right && anchor is { } origin) Select(origin, point);
        CancelGesture();
    }

    internal void CancelGesture()
    {
        anchor = null;
        bandStart = bandEnd = null;
    }

    internal void TypeBand(char c)
    {
        if (bandText is not { Length: < 30 } || c is < ' ' or > '~') return;
        bandText += c;
        invalidBand = false;
    }

    private static bool Frequency(string token, out double hz)
    {
        bool kilo = token.EndsWith('k') || token.EndsWith('K');
        if (kilo) token = token[..^1];
        if (!double.TryParse(token.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out hz)) return false;
        if (kilo) hz *= 1000;
        return double.IsFinite(hz);
    }

    private void BandKey(Keys key)
    {
        invalidBand = false;
        switch (key)
        {
            case Keys.Back:
                if (bandText!.Length > 0) bandText = bandText[..^1];
                break;
            case Keys.Delete: bandText = ""; break;
            case Keys.Escape: bandText = null; break;
            case Keys.Enter:
                string text = bandText!.Trim();
                double lo = 0, hi = Nyquist;
                if (text.Length != 0)
                {
                    var pair = text.Contains('-') ? text.Split('-', StringSplitOptions.TrimEntries)
                        : text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (pair.Length != 2 || !Frequency(pair[0], out lo) || !Frequency(pair[1], out hi) ||
                        lo < 0 || hi > Nyquist || hi - lo < 1)
                    {
                        invalidBand = true;
                        return;
                    }
                }
                lower = Scale(lo);
                upper = Scale(hi);
                bandText = null;
                break;
        }
    }
}
