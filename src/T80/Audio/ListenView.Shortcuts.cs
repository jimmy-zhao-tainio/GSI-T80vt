using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // The VS Code tab reserves F1 for the command palette.
    internal Keys HelpKey { get; init; } = Keys.F1;
    private bool showKeyHelp;

    private readonly record struct KeyGuide(string Keys, string Short, string Help);

    private KeyGuide CurrentKeys()
    {
        if (EnteringBand)
            return new("Enter Apply  Esc Cancel  Del Clear", "Enter Apply", "");
        if (sweepFile != null && Report == null)
            return new("Q Back", "Q Back", "");
        if (measurement != null)
            return new("Esc Stop sweep and exit", "Esc Stop", "");
        if (SettingUp)
        {
            string start = phase == "OFFLINE" || error != null ? "R Refresh" : "Space Start sweep";
            return new(start + "  O Output  M Mic  C Calibration  Del Clear  B Passes  L Start Hz",
                start + "  B Passes  L Start Hz  O Output  M Mic  C Cal",
                "O and M cycle devices. C picks a mic file. Del clears it. B switches between one and three passes. L selects 10 or 20 Hz. R refreshes devices.");
        }
        if (Report != null)
        {
            bool file = sweepFile != null;
            string select = CombinedOnly ? "" : "1/2/3 Channels  ";
            string channels = CombinedOnly ? "" : "1 left, 2 right, 3 both. ";
            if (ShowingInference)
                return new("I Report  " + select + "S Spectrogram  Enter Full screen" + (file ? "" : "  R Setup  Space Remeasure"),
                    "I Report  " + select + "S Spectrogram",
                    channels + "White is the fit. Grey is the recording. The fill shows the error. Point at either plot for magnitude and phase.");
            if (!showTrace)
            {
                string decay = relativeDecay ? "W Waterfall" : "W Decay";
                string warning = !showNoise && Report.Measurement?.LimitedDecay == true
                    ? $"Noise limits decay readings below {ListenSweep.LimitedLow} Hz. "
                    : "The waterfall can include filter ringing. ";
                string noise = file ? "" : showNoise ? "  N Return" : "  N Noise";
                return new("I Inference  " + select + decay + "  F Smoothing  S Spectrogram" + noise + "  T Target" +
                        (file ? "  Enter Full screen" : "  R Setup  Space Remeasure"),
                    "I Inference  " + (CombinedOnly ? "" : "1/2/3 Ch  ") + decay + "  F Smooth  S Signal" + noise + "  T Target" + (file ? "" : "  R Setup"),
                    channels + warning + "I estimates resonances from the recording. F smooths the response. T changes the target." +
                        (file ? "" : " N checks background noise. Space plays a new sweep."));
            }
            if (file)
                return new("S Report  I Inference  B Band  Z Zoom  0 Fit  Del Clear  H Harmonics  +/- Gain  G Reset gain",
                    "S Report  I Inference  B Band  Z Zoom  0 Fit",
                    "Drag to select. Wheel zooms. Arrows pan. S returns to the report. File inspection never plays audio.");
            bool busy = playing || rendering != null;
            return new("S Report  " + select + (busy ? "Space Stop" : "I Inference  P Play  A Full band") +
                    "  B Band  Z Zoom  0 Fit  R Setup" + (busy ? "" : "  Space Remeasure"),
                "S Report  " + (busy ? "Space Stop" : "P Play  A Full band") + "  Z Zoom  0 Fit",
                channels + "Drag to select. P plays the selection. A plays all frequencies. Space starts a new sweep when playback is stopped.");
        }
        string action = input == ListenSource.Demo ? "Play/stop" : listening ? "Hold" : "Resume";
        return new($"Space {action}  B Band  P Play  A Full band  Z Zoom  0 Fit  H Harmonics  +/- Gain  G Reset gain",
            $"Space {action}  B Band  P Play  A Full  Z Zoom  0 Fit  H Harmonics  +/- Gain",
            "Drag to select. Del clears. Wheel zooms. Arrows pan. P plays the band, A the full range. Comma and period change speed. F6 opens Lisp.");
    }

    // Keep complete key-label pairs. Reserve the exit and help keys first.
    internal static string FitListenKeys(string full, string compact, int columns, bool help, bool open, Keys helpKey = Keys.F1)
    {
        string suffix = help ? $"{helpKey} {(open ? "Hide" : "Help")}  Q Back" : "Q Back";
        if (columns < 6) return "";
        if (full == suffix || columns < suffix.Length) return "Q Back";
        int room = columns - suffix.Length - 2;
        if (full.Length <= room) return full + "  " + suffix;
        int n = compact.Length;
        while (n > room && n > 0)
        {
            n = compact.LastIndexOf("  ", n - 1, n, StringComparison.Ordinal);
            if (n < 0) return suffix;
        }
        return n > 0 ? compact[..n] + "  " + suffix : suffix;
    }

    private Rectangle DrawListenKeys(VgaSurface font, Rectangle area)
    {
        int row = font.CellHeight, cell = font.CellWidth;
        int rows = area.Height / row, columns = area.Width / cell - 2;
        if (rows < 7) return area;
        var guide = CurrentKeys();
        int bottom = area.Bottom - row;
        int x = area.Left + cell;
        // Never let an expanded guide displace the waterfall or setup controls.
        int keep = ShowResponse ? 13 : SettingUp ? 9 : 5;
        int available = rows - keep - 1;
        bool canExpand = guide.Help.Length > 0 && columns >= 24 && available > 0;
        string keys = EnteringBand
            ? (columns >= guide.Keys.Length ? guide.Keys : "Esc Cancel")
            : FitListenKeys(guide.Keys, guide.Short, columns, canExpand, showKeyHelp, HelpKey);
        font.Print(keys, x, bottom, columns * cell, Dim);
        for (int i = 0; i < keys.Length;)
        {
            int end = keys.IndexOf(' ', i);
            if (end < 0) break;
            font.Print(keys[i..end], x + cell * i, bottom, (end - i) * cell, White);
            int next = keys.IndexOf("  ", end, StringComparison.Ordinal);
            if (next < 0) break;
            i = next + 2;
        }
        if (canExpand && showKeyHelp)
        {
            string rest = guide.Help;
            var lines = new List<string>();
            while (rest.Length > 0 && lines.Count < available)
            {
                int end = rest.Length <= columns ? rest.Length : rest.LastIndexOf(' ', columns);
                if (end <= 0) end = columns;
                if (lines.Count + 1 == available && rest.Length > columns)
                {
                    lines.Add(rest[..(columns - 3)].TrimEnd() + "...");
                    break;
                }
                lines.Add(rest[..end]);
                rest = rest[end..].TrimStart();
            }
            bottom -= lines.Count * row;
            for (int i = 0; i < lines.Count; i++)
                font.Print(lines[i], x, bottom + i * row, columns * cell, White);
        }
        return Rectangle.FromLTRB(area.Left, area.Top, area.Right, bottom);
    }
}
