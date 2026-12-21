using T80.Analysis;
using static T80.VgaSurface;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    private Rectangle list;
    private int listFirst, listRows, cellHeight;
    private (SourcePoint[] Lines, int At) upper, lower;
    private readonly Dictionary<string, string[]> cache = new(StringComparer.OrdinalIgnoreCase);
    private (int Size, double X, double Y, double Zoom, double Gain) frame;
    private int[] pixels = [], selectedPixels = [];
    private float[] light = [];
    private int selection = -1, secondSelection = -1;
    private readonly PlotFade fade = new();
    internal bool Animating => fade.Animating;

    private (SourcePoint[], int) Preview(int id)
    {
        if (id < 0 || sites[id].Source is not { } s) return ([], 0);
        // Keep only small local excerpts in the window. An unmapped or
        // edited file still has its original line in the frozen report.
        try
        {
            if (!cache.TryGetValue(s.Path, out var file) && new FileInfo(s.Path).Length <= 1024 * 1024)
            {
                if (cache.Count == 8) cache.Remove(cache.Keys.First());
                cache[s.Path] = file = File.ReadAllLines(s.Path);
            }
            int center = s.Line - 1;
            if (file != null && center < file.Length && file[center] == s.Text)
            {
                int lo = Math.Max(0, center - 48), hi = Math.Min(file.Length, center + 49);
                return (Enumerable.Range(lo, hi - lo).Select(i => new SourcePoint(s.Path, i + 1, file[i], default))
                    .ToArray(), center - lo);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return ([new(s.Path, s.Line, s.Text, default)], 0);
    }

    private string Kind => Instrument switch
    {
        "procedures" => "STEPS", "duplicates" => "DECISIONS", "contracts" => "MENTIONS",
        "change-propagation" => "COMPANIONS", _ => Instrument.ToUpperInvariant()
    };

    internal string Describe()
    {
        if (expectGrid != null) return ExpectStatus();
        if (Instrument == "pair") return TrialStatus();
        var row = report.Rows[Index];
        string partial = uncaptured[Index] != 0 || row.Cells.Any(c => c.Partial) ? "   PARTIAL" : "";
        string total = Count == report.Total ? $"{Count}" : $"{Count} OF {report.Total}";
        int n = rows[Index].Length;
        string spot = n == 0 ? "NO SITE" : n == 1 ? "1 SITE" : $"SITE {member + 1}/{n}";
        string reading = $"{Style}   {Index + 1}/{total}   {spot}";
        if (!HasPlot) return reading + partial;
        string value = Chart ? $"{(Instrument == "fork" ? "GUARD" : "FOREACH")} {Gate}" : $"{sites.Length} POINTS";
        return $"{reading}   {value}   {GainDb:+0.#;-0.#;0} dB   {Camera.Zoom:F2}x{partial}";
    }

    internal void Draw(VgaSurface font, Rectangle area, string? error, long? ticks = null)
    {
        if (Instrument == "pair") { DrawTrials(font, area, error, ticks); return; }
        int w = font.CellWidth, h = cellHeight = font.CellHeight;
        if (area.Height < 3 * h || area.Width < 8 * w) { fade.Reset(); return; }
        var strip = new Rectangle(area.X, area.Bottom - h, area.Width, h);
        area.Height -= h;
        int x = area.X;
        if (HasPlot)
        {
            int span = Math.Min(4096, Math.Min(area.Height, Math.Max(area.Width / 2, area.Width - w * 33)));
            var plot = new Rectangle(area.X, area.Y + (area.Height - span) / 2, span, span);
            Camera.Place(plot);
            fade.Begin(Camera, Chart ? 1 : 0, GainDb, selectedPixels, (Index, Chart ? HashCode.Combine(member, partner, focus) : member), ticks);
            if (expectGrid != null) PaintExpectations(span);
            else if (Chart) PaintFlow(plot);
            else PaintTraces(plot);
            fade.Blit(font, plot, selectedPixels);
            if (Chart) FlowLabels(font, plot);
            if (expectGrid != null) ExpectLabels(font, plot);
            x = plot.Right + w;
        }
        else fade.Begin(Camera, -1, 0, [], null, ticks);

        int y = area.Y, width = area.Right - x;
        int lineCount = area.Height / h;
        listRows = Math.Min(Count, Math.Max(1, lineCount / 3));
        listFirst = Math.Clamp(Index - listRows / 2, 0, Count - listRows);
        list = new Rectangle(x, y, width, listRows * h);
        int digits = Count.ToString().Length;
        bool methods = Instrument is "procedures" or "failures" or "contracts" or "boundaries"
            && width / w >= Math.Max(30, 16 + report.Columns.Length * 6);
        int columnWidth = methods ? Math.Min(18, (width / w - 15) / report.Columns.Length) : 0;
        if (methods)
        {
            for (int k = 0; k < report.Columns.Length; k++)
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(report.Columns[k]));
                if (name.Length > columnWidth - 1) name = "~" + name[^(columnWidth - 2)..];
                int x0 = area.Right - (report.Columns.Length - k) * columnWidth * w;
                font.Print(name, x0, y, (columnWidth - 1) * w, Dim);
            }
            y += h;
            lineCount--;
            list.Y += h;
        }
        fade.Highlight('L', y + (Index - listFirst) * h);
        for (int i = listFirst; i < listFirst + listRows; i++, y += h)
        {
            var item = report.Rows[i];
            bool current = i == Index;
            int paper = fade.Paper('L', y), ink = current ? Black : White;
            if (paper != Black) font.Fill(new Rectangle(x, y, width, h), paper);
            string measure = methods ? string.Concat(item.Cells.Select(c =>
                Mark(c).Length >= columnWidth ? ">".PadRight(columnWidth) : Mark(c).PadRight(columnWidth))) : Measure(item);
            int prefix = (digits + 1) * w, tail = (measure.Length + 1) * w;
            if (width - prefix - tail < w * 5) tail = 0;
            font.Print((i + 1).ToString().PadLeft(digits), x, y, width, current ? Black : Dim, paper);
            int space = Math.Max(0, width - prefix - tail);
            if (Instrument == "duplicates" && item.Cells[0].Sites is [var first, var other, ..] &&
                (item.Label.StartsWith("predicate ", StringComparison.Ordinal) || item.Label.StartsWith("decision ", StringComparison.Ordinal)))
            {
                int half = space / (2 * w) * w;
                font.Print(Location(first), x + prefix, y, Math.Max(0, half - w), ink, paper);
                font.Print(Location(other), x + prefix + half, y, space - half, ink, paper);
            }
            else font.Print(item.Label, x + prefix, y, space, ink, paper);
            if (tail > 0) font.Print(measure, area.Right - tail + w, y, tail - w, current ? Black : Dim, paper);
        }

        int lines = lineCount - listRows;
        var currentRow = report.Rows[Index];
        if (lines > 1 && !methods && Instrument is not ("duplicates" or "expect"))
        {
            font.Print(Detail(currentRow), x, y, width, Dim);
            y += h;
            lines--;
        }
        if (expectGrid != null) DrawExpectation(font, new(x, y, width, lines * h));
        else if (Instrument == "change-propagation")
        {
            foreach (var e in currentRow.Cells[2].Sites)
            {
                if (lines-- <= 0) break;
                string id = e.Context ?? "";
                font.Print(id[..Math.Min(id.Length, 8)], x, y, width, Dim);
                font.Print(e.Text, x + 10 * w, y, Math.Max(0, width - 10 * w));
                y += h;
            }
        }
        else if (upper.Lines.Length > 0)
        {
            var first = upper.Lines[upper.At];
            // Nearby sites can be read in sequence, without repeating the surrounding code.
            int companion = -1;
            if (traces.Length == 0 && lower.Lines.Length != 0)
            {
                var other = lower.Lines[lower.At];
                int delta = other.Line - first.Line;
                int at = upper.At + delta;
                if (other.Path == first.Path && Math.Abs(delta) <= (lines - 1) / 2 &&
                    (uint)at < upper.Lines.Length && upper.Lines[at].Text == other.Text)
                    companion = at;
            }
            int top = companion >= 0 || lower.Lines.Length == 0 || lines < 4 ? lines : lines / 2;
            CorrelationView.Excerpt(font, new(x, y, width, top * h), 'X', first.Path, upper.Lines, upper.At, fade, companion: companion);
            if (lines > top)
                CorrelationView.Excerpt(font, new(x, y + top * h, width, (lines - top) * h),
                    'Y', lower.Lines[lower.At].Path, lower.Lines, lower.At, fade);
        }
        else
        {
            foreach (var e in currentRow.Cells.SelectMany(c => c.Sites))
            {
                if (e.Context != null && lines-- > 0) { font.Print(e.Context, x, y, width, Dim); y += h; }
                if (lines-- <= 0) break;
                font.Print(e.Text, x, y, width);
                y += h;
            }
        }
        font.Fill(strip, White);
        font.Print(" " + (error ?? Describe()), strip.X, strip.Y, strip.Width, Black, White);
    }

    private static string Location(Evidence site)
    {
        string? name = site.Context?.Split(" / ")[0];
        string file = Path.GetFileNameWithoutExtension(site.Path);
        return name is null or "decision" or "predicate" ? $"{file}:{site.Line}" : $"{file}.{name}";
    }

    private string Measure(Observation item)
    {
        var cells = item.Cells;
        if (expectGrid != null) return ExpectMeasure(item);
        if (Instrument == "duplicates") return "x" + cells[0].Count;
        if (item.Inputs != null) return $"IN {cells[0].Count}   DEPTH {cells[1].Count}";
        if (Instrument == "change-propagation") return $"{cells[2].Count}/{cells[2].Denominator}";
        return string.Join(" ", cells.Select(Mark));
    }

    private static string Mark(Cell c) => c.State switch
    {
        "absent" => ".", "unknown" => "?", "conditional" => "~",
        _ => c.Count is int count ? count.ToString() + (c.Partial ? "?" : "") : "+"
    };

    private string Detail(Observation item)
    {
        if (Instrument is "procedures" or "failures" or "contracts" or "boundaries")
            return string.Join("   ", report.Columns.Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p))));
        if (item.Inputs is { Length: > 0 } inputs)
        {
            if (focus < 0 && inputs.Length > 1) return string.Join(", ", inputs.Select(v => v.Name));
            var v = inputs[Math.Max(0, focus)];
            return Instrument == "fork" ? $"{v.Name}   GUARD {string.Join(" ", v.Guard)}   CONTINUATION {string.Join(" ", v.Uses)}" :
                $"{v.Name}   DECL {v.Origin}   REFS {string.Join(" ", v.Uses)}";
        }
        return item.Detail ?? "";
    }
}
