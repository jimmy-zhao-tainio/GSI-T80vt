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
        string partial = clipped || uncaptured[Index] != 0 || row.Cells.Any(c => c.Partial) ? "   PARTIAL" : "";
        string total = Count == report.Total ? $"{Count}" : $"{Count} OF {report.Total}";
        int n = rows[Index].Length;
        string spot = n == 0 ? "NO SITE" : n == 1 ? "1 SITE" : $"SITE {member + 1}/{n}";
        return $"{Style}   {Index + 1}/{total}   {spot}   {sites.Length} POINTS   " +
            $"{GainDb:+0.#;-0.#;0} dB   {Camera.Zoom:F2}x{partial}";
    }

    internal void Draw(VgaSurface font, Rectangle area, string? error, long? ticks = null)
    {
        int w = font.CellWidth, h = cellHeight = font.CellHeight;
        if (area.Height < 3 * h || area.Width < 8 * w) { fade.Reset(); return; }
        var strip = new Rectangle(area.X, area.Bottom - h, area.Width, h);
        area.Height -= h;
        int span = Math.Min(4096, Math.Min(area.Height, Math.Max(area.Width / 2, area.Width - w * 33)));
        var plot = new Rectangle(area.X, area.Y + (area.Height - span) / 2, span, span);
        Camera.Place(plot);
        fade.Begin(Camera, Chart ? 1 : 0, GainDb, selectedPixels, (Index, Chart ? HashCode.Combine(member, partner, focus) : member), ticks);
        Render(plot);
        fade.Blit(font, plot, selectedPixels);
        if (Chart) FlowLabels(font, plot);
        if (expectGrid != null) ExpectLabels(font, plot);

        int x = plot.Right + w, y = area.Y, width = area.Right - x;
        int lineCount = area.Height / h;
        listRows = Math.Min(VisibleRows, Math.Max(1, lineCount / 3));
        listFirst = Math.Clamp(Index - listRows / 2, firstRow, firstRow + VisibleRows - listRows);
        list = new Rectangle(x, y, width, listRows * h);
        int Number(int i) => Instrument == "pair" ? sites[rows[i][0]].Evidence.Line : i + 1;
        int digits = Number(firstRow + VisibleRows - 1).ToString().Length;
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
            font.Print(Number(i).ToString().PadLeft(digits), x, y, width, current ? Black : Dim, paper);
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
        if (lines > 1 && !methods && Instrument is not ("duplicates" or "pair" or "expect"))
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
            int top = lower.Lines.Length == 0 || lines < 4 ? lines : lines / 2;
            CorrelationView.Excerpt(font, new(x, y, width, top * h), Instrument == "pair" ? 'A' : 'X', upper.Lines[upper.At].Path, upper.Lines, upper.At, fade);
            if (lines > top)
                CorrelationView.Excerpt(font, new(x, y + top * h, width, (lines - top) * h),
                    Instrument == "pair" ? 'B' : 'Y', lower.Lines[lower.At].Path, lower.Lines, lower.At, fade);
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
        if (Instrument == "pair") return Different(item) ? "DIFF" : "=";
        if (Instrument == "duplicates") return "x" + cells[0].Count;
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
        if (Chart && focus >= 0 && item.Inputs is { } inputs)
        {
            var v = inputs[focus];
            return Instrument == "fork" ? $"{v.Name}   GUARD {v.Guard.Length}   CONTINUATION {v.Uses.Length}" :
                $"{v.Name}   DECL {v.Origin}   REFS {string.Join(" ", v.Uses)}";
        }
        return item.Detail ?? "";
    }

    // Add coverage before applying gain. Intersections become bright only
    // because several pieces of evidence pass through the same pixel.
    private void Render(Rectangle plot)
    {
        if (expectGrid != null) { PaintExpectations(plot.Width); return; }
        if (Chart) { PaintFlow(plot); return; }
        if (traces.Length != 0) { PaintTraces(plot); return; }
        int side = plot.Width;
        var state = (side, Camera.Left, Camera.Top, Camera.Zoom, GainDb);
        if (frame != state)
        {
            if (pixels.Length != side * side || selectedPixels.Length != side * side)
            {
                light = new float[side * side];
                pixels = new int[light.Length];
                selectedPixels = new int[light.Length];
            }
            else Array.Clear(light);
            float gain = (float)Math.Pow(10, GainDb / 20);
            float scale = Math.Min(1f, side / 650f);
            float strength = Math.Clamp(275f / Math.Max(1, links.Length), .012f, .18f);
            foreach (var edge in links)
                Stroke(edge.A, edge.B, gain * scale * (edge.Direct ? .46f : strength), side, false);
            for (int i = 0; i < pixels.Length; i++)
            {
                float value = light[i];
                pixels[i] = Black | (int)(255 * value / (1 + value) + .5f) * 0x10101;
            }
            for (int i = 0; i < sites.Length; i++)
                Spot(pixels, i, 1, 235, side);
            frame = state;
            selection = -2;
        }
        if (selection != Primary || secondSelection != Secondary)
        {
            selection = Primary;
            secondSelection = Secondary;
            pixels.CopyTo(selectedPixels, 0);
            if (Primary >= 0)
            {
                if (Secondary >= 0)
                {
                    Stroke(Primary, Secondary, 1.35f, side, true);
                    Spot(selectedPixels, Secondary, 2, 255, side);
                }
                Spot(selectedPixels, Primary, 3, 255, side);
            }
        }
    }

    private void Spot(int[] dst, int id, int radius, int intensity, int size)
    {
        Point p = Screen(id);
        int x = p.X - Camera.Bounds.X, y = p.Y - Camera.Bounds.Y;
        for (int j = -radius; j <= radius; j++)
        for (int i = -radius; i <= radius; i++)
        {
            if ((uint)(x + i) >= size || (uint)(y + j) >= size) continue;
            float amount = Math.Clamp(radius + .35f - MathF.Sqrt(i * i + j * j), 0, 1);
            int index = (j + y) * size + x + i;
            dst[index] = Math.Max(dst[index], Black | (int)(intensity * amount) * 0x10101);
        }
    }

    private void Stroke(int a, int b, float ink, int side, bool hot)
    {
        var p = Screen(a);
        var q = Screen(b);
        int x0 = p.X - Camera.Bounds.X, x1 = q.X - Camera.Bounds.X;
        int y0 = p.Y - Camera.Bounds.Y, y1 = q.Y - Camera.Bounds.Y;
        bool steep = Math.Abs(y1 - y0) > Math.Abs(x1 - x0);
        if (steep) (x0, x1, y0, y1) = (y0, y1, x0, x1);
        if (x1 < x0) (x0, y0, x1, y1) = (x1, y1, x0, y0);
        if (x0 == x1 || x1 < 0 || x0 >= side || Math.Max(y0,y1) < 0 || Math.Min(y0,y1) >= side) return;
        double slope = (y1 - y0) / (double)(x1 - x0);
        int first = Math.Max(0, x0), last = Math.Min(side - 1, x1);
        double y = y0 + (first - x0) * slope;
        float value = ink * MathF.Sqrt(1 + (float)(slope * slope));
        for (int x = first; x <= last; x++, y += slope)
        {
            int row = (int)Math.Floor(y);
            float f = (float)(y - row);
            Deposit(x, row, (1 - f) * value);
            Deposit(x, row + 1, f * value);
        }
        void Deposit(int col, int row, float weight)
        {
            if ((uint)row >= side) return;
            int i = steep ? col * side + row : row * side + col;
            if (!hot) light[i] += weight;
            else selectedPixels[i] = Math.Max(selectedPixels[i], Black | (int)(255 * Math.Min(1, weight)) * 0x10101);
        }
    }
}
