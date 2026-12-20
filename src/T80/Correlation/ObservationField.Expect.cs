using T80.Analysis;
using static T80.VgaSurface;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    private readonly ObservationField? requirements;
    private bool showRequirements;
    internal ObservationField ActiveView => showRequirements ? requirements! : this;

    internal bool ToggleRequirements()
    {
        if (requirements == null) return false;
        ActiveView.Release();
        showRequirements = !showRequirements;
        return true;
    }

    private ExpectGrid? expectGrid, coordinates, properties;
    private readonly MatrixCamera propertyCamera = new(ExpectGrid.Scale, ExpectGrid.Scale);
    private bool emptyChange;
    private int unexpected, permitted, propertyErrors, propertyPermits;
    private bool PropertyView => properties != null && expectGrid == properties;
    internal Observation? Expectation => expectGrid == null ? null : report.Rows[Index];
    internal ExpectProperty? SelectedProperty => Expectation?.Projection?.Properties is { Length: > 0 } values
        ? values[member] : null;

    private void LoadExpectations()
    {
        if (report.Rows[0].Projection?.X != null) coordinates = ExpectGrid.ByRecord(report.Rows);
        if (report.Rows.Any(row => row.Projection?.Properties is { Length: > 0 }))
            properties = ExpectGrid.ByProperty(report.Rows);
        expectGrid = coordinates ?? properties ?? ExpectGrid.ByRecord(report.Rows);
        int first = -1, changed = -1;
        for (int i = 0; i < Count; i++)
        {
            foreach (var value in report.Rows[i].Projection?.Properties ?? [])
            {
                if (value.Status == "unexpected") propertyErrors++;
                if (value.Status == "permitted") propertyPermits++;
            }
            if (report.Rows[i].Detail == "same") continue;
            if (report.Rows[i].Projection?.Properties is { Length: 0 }) emptyChange = true;
            if (changed < 0) changed = i;
            if (report.Rows[i].Detail == "permitted") { permitted++; continue; }
            if (first < 0) first = i;
            unexpected++;
        }
        Select(first >= 0 ? first : Math.Max(0, changed));
    }

    private string ExpectStatus()
    {
        if (report.Rows[Index].Cells[0].State == "required")
            return $"EXPECT   REQUIRED   {Index + 1}/{Count}   {unexpected} FAILED   {Count - unexpected} PASSED   " +
                $"{GainDb:+0.#;-0.#;0} dB   {Camera.Zoom:F2}x";
        var row = report.Rows[Index].Projection;
        string location = PropertyView ? $"   {SelectedProperty?.Name.Label ?? "RECORD"}" :
            row?.X != null ? $"   X {row.X.Label}   Y {row.Y!.Label}" : "";
        if (!PropertyView && expectGrid!.Group(Index) is { } group)
            location += $"   GROUP {group.IndexOf(Index) + 1}/{group.Count}";
        string counts = properties == null || emptyChange
            ? $"{(emptyChange ? "RECORDS   " : "")}{unexpected} UNEXPECTED   {permitted} PERMITTED   {Count - unexpected - permitted} SAME"
            : $"PROPERTIES   {propertyErrors} UNEXPECTED   {propertyPermits} PERMITTED";
        string checks = requirements == null ? "" : $"   {requirements.unexpected}/{requirements.Count} FAILED";
        return $"EXPECT{location}   {Index + 1}/{Count}   {counts}{checks}   {GainDb:+0.#;-0.#;0} dB   {Camera.Zoom:F2}x";
    }

    private void LocateExpectation(int? at = null)
    {
        var fields = report.Rows[Index].Projection?.Properties;
        member = at ?? 0;
        if (at == null && fields is { Length: > 0 })
            member = Math.Max(0, Array.FindIndex(fields, p => p.Status == report.Rows[Index].Detail));
        var spot = expectGrid!.Position(Index, member);
        Camera.Locate(spot.X, spot.Y);
    }

    private bool ExpectKey(string key)
    {
        if (key == "v" && coordinates != null && properties != null)
        {
            var bounds = Camera.Bounds;
            expectGrid = PropertyView ? coordinates : properties;
            Camera.Place(bounds);
            LocateExpectation(member);
            frame = default;
            fade.Reset();
            return true;
        }
        if (key is "<Tab>" or "<S-Tab>" && !PropertyView && expectGrid!.Group(Index) is { } group)
        {
            Select(group[(group.IndexOf(Index) + (key == "<Tab>" ? 1 : -1) + group.Count) % group.Count]);
            return true;
        }
        if (key is "," or "." && Expectation?.Projection?.Properties is { Length: > 0 } fields)
        {
            LocateExpectation((member + (key == "." ? 1 : -1) + fields.Length) % fields.Length);
            return true;
        }
        bool all = key is "h" or "l" or "<Left>" or "<Right>";
        if (!all && key is not ("n" or "N" or " ")) return false;
        int direction = key is "N" or "h" or "<Left>" ? -1 : 1;
        for (int i = 1; i <= Count; i++)
        {
            int k = (Index + direction * i + Count) % Count;
            string? state = report.Rows[k].Detail;
            if (state == "unexpected" || all && state == "permitted") { Select(k); break; }
        }
        return true;
    }

    private void PickExpectation(Point pt)
    {
        if (expectGrid!.Pick(Camera, pt, Index) is not { } target) return;
        Index = target.Row;
        LocateExpectation(target.Property);
    }

    private static string ExpectMeasure(Observation row)
    {
        if (row.Cells[0].State == "required") return row.Detail == "same" ? "PASS" : "! FAIL";
        if (row.Detail == "same") return "=";
        if (row.Cells[0].Ordinal == null || row.Cells[1].Ordinal == null)
            return (row.Detail == "permitted" ? "+ " : "! ") + (row.Cells[0].Ordinal == null ? "ADDED" : "REMOVED");
        if (row.Projection?.Properties is { Length: > 0 } fields)
            return string.Join("  ", fields.Where(p => p.Status != "same")
                .Select(p => (p.Status == "permitted" ? "+" : "!") + p.Name.Label.TrimStart(':')));
        return row.Detail == "permitted" ? "+ CHANGED" : "! CHANGED";
    }

    private void PaintExpectations(int side)
    {
        var grid = expectGrid!;
        var state = (side, Camera.Left, Camera.Top, Camera.Zoom, GainDb);
        double dx = grid.PitchX(Camera), dy = grid.PitchY(Camera);
        float pitch = (float)Math.Min(dx, dy);
        if (frame != state)
        {
            if (pixels.Length != side * side)
            {
                pixels = new int[side * side];
                selectedPixels = new int[pixels.Length];
            }
            Array.Fill(pixels, Black);
            double gain = Math.Pow(10, GainDb / 20);
            int faint = (int)Math.Min(98, gain * (grid.Matrix ? 30 : 56)), grey = (int)Math.Min(196, gain * 144);
            // Peak intensity wins when several identities land on a pixel.
            // A single discrepancy survives at the lowest magnification.
            foreach (var row in grid.Marks)
            foreach (var mark in row)
            {
                float x = grid.X(Camera, mark.X), y = grid.Y(Camera, mark.Y);
                int ink = mark.Level == 1 ? faint : mark.Level == 2 ? grey : 255;
                if (grid.Matrix)
                {
                    float half = (float)Math.Max(dx * .425, .85);
                    float height = (float)Math.Clamp(dy * .34, mark.Level == 3 ? 1.5 : .6, 5);
                    Bar(pixels, x, y, half, height, ink);
                }
                else if (mark.Level == 2)
                    Bar(pixels, x, y, Math.Clamp(pitch * .12f, .8f, 2.5f),
                        (float)Math.Clamp(dy * .39, 1, 10), ink);
                else
                    Dot(pixels, x, y, mark.Level == 3 ? Math.Clamp(pitch * .33f, 2, 5)
                        : Math.Clamp(pitch * .115f, .68f, 2), ink);
            }
            frame = state;
            selection = -1;
        }
        if (selection == Index && secondSelection == member) return;
        selection = Index;
        secondSelection = member;
        pixels.CopyTo(selectedPixels, 0);
        var selected = grid.Marks[Index][grid.Matrix ? member : 0];
        float cx = grid.X(Camera, selected.X), cy = grid.Y(Camera, selected.Y);
        Dot(selectedPixels, cx, cy, Math.Clamp(pitch * .72f, 6, 11), 255, true);

        void Bar(int[] dst, float x, float y, float rx, float ry, int ink)
        {
            if (x + rx < -1 || x - rx > side || y + ry < -1 || y - ry > side) return;
            int first = Math.Max(0, (int)Math.Floor(x - rx));
            int last = Math.Min(side - 1, (int)Math.Ceiling(x + rx));
            for (int j = Math.Max(0, (int)Math.Floor(y - ry)); j <= Math.Min(side - 1, y + ry + .5); j++)
            {
                float v = ink * Math.Clamp(ry + .5f - Math.Abs(j - y), 0, 1);
                for (int i = first; i <= last; i++)
                {
                    float intensity = v * Math.Clamp(rx + .5f - Math.Abs(i - x), 0, 1);
                    int at = j * side + i;
                    dst[at] = Math.Max(dst[at], Black | (int)intensity * 0x10101);
                }
            }
        }

        void Dot(int[] dst, float x, float y, float radius, int ink, bool ring = false)
        {
            int border = (int)Math.Ceiling(radius + 1);
            int left = (int)Math.Round(x), top = (int)Math.Round(y);
            if (left < -border || top < -border || left >= side + border || top >= side + border) return;
            for (int j = Math.Max(0, top - border); j <= Math.Min(side - 1, top + border); j++)
            for (int i = Math.Max(0, left - border); i <= Math.Min(side - 1, left + border); i++)
            {
                float u = i - x, v = j - y;
                float d = MathF.Sqrt(u * u + v * v) - radius;
                float cover = ring ? 1.1f - Math.Abs(d) : .5f - d;
                if (cover <= 0) continue;
                int at = j * side + i;
                dst[at] = Math.Max(dst[at], Black | (int)(ink * Math.Min(1, cover)) * 0x10101);
            }
        }
    }

    private void ExpectLabels(VgaSurface font, Rectangle plot)
    {
        var grid = expectGrid!;
        if (Camera.Zoom != 1 || plot.Width < 20 * font.CellHeight || grid != coordinates && !grid.Matrix) return;
        int w = font.CellWidth, h = font.CellHeight;
        var active = grid.Marks[Index][grid.Matrix ? member : 0];
        static int Step(int count, double pitch, int separation)
        {
            int k = 1;
            while (k < count && k * pitch < separation) k *= 2;
            return k;
        }
        int sx = Step(grid.Width, grid.PitchX(Camera), w * 6);
        int sy = Step(grid.Height, grid.PitchY(Camera), h * 3);
        int columnChars = Math.Clamp((int)((grid.PitchX(Camera) * sx - 3) / w), 1, plot.Width / w);
        int rowChars = Math.Max(1, (int)(plot.Width * .05 / w));
        string Label(string? raw, int cells)
        {
            string label = raw?.TrimStart(':') ?? "";
            return label.Length <= cells ? label : label[..cells];
        }
        // Keep the selected coordinates legible even between major ticks.
        int cx = plot.X + (int)grid.X(Camera, active.X), cy = plot.Y + (int)grid.Y(Camera, active.Y);
        string current = Label(grid.Columns[active.X], columnChars);
        void Column(int i, string label, int x)
        {
            int left = Math.Clamp(x - label.Length * w / 2, plot.X, plot.Right - label.Length * w);
            font.Print(label, left, plot.Bottom - h, label.Length * w, active.X == i ? White : Dim);
        }
        void Row(int i, int y)
        {
            string label = Label(grid.Lines[i], rowChars);
            font.Print(label.PadLeft(rowChars), plot.X, y - h / 2, rowChars * w, active.Y == i ? White : Dim);
        }
        Column(active.X, current, cx);
        Row(active.Y, cy);
        for (int i = sx - 1; i < grid.Width; i += sx)
        {
            string label = Label(grid.Columns[i], columnChars);
            int x = plot.X + (int)grid.X(Camera, i);
            if (Math.Abs(x - cx) >= (label.Length + current.Length) * w / 2 + 3) Column(i, label, x);
        }
        for (int i = sy - 1; i < grid.Height; i += sy)
        {
            int y = plot.Y + (int)grid.Y(Camera, i);
            if (Math.Abs(y - cy) >= h + 2) Row(i, y);
        }
    }

    private void DrawExpectProperties(VgaSurface font, Rectangle area, ExpectProperty[] values)
    {
        int w = font.CellWidth, h = font.CellHeight, available = area.Height / h;
        int labelWidth = Math.Min(area.Width / (2 * w), 3 + values.Max(p => p.Name.Label.Length));
        int count = Math.Max(1, available / 2 - 1);
        int first = Math.Clamp(member - count / 2, 0, Math.Max(0, values.Length - count));
        for (int side = 0; side < 2; side++)
        {
            int y = area.Y + side * (available / 2) * h;
            int end = side == 0 ? area.Y + (available / 2) * h : area.Bottom;
            if (y + h > end) continue;
            font.Fill(new(area.X, y, area.Width, h), Dim);
            font.Print(" " + ExpectTitle(side, Expectation!.Cells[side]), area.X, y, area.Width, Black, Dim);
            y += h;
            for (int k = first; k < values.Length && y + h <= end; k++, y += h)
            {
                var value = values[k];
                bool alert = value.Status == "unexpected", chosen = k == member;
                int paper = alert ? White : chosen ? Dim : Black;
                int ink = paper == Black ? value.Status == "permitted" ? Dim : White : Black;
                if (paper != Black) font.Fill(new(area.X, y, area.Width, h), paper);
                string mark = alert ? "!" : value.Status == "permitted" ? "+" : " ";
                string label = value.Name.Label.TrimStart(':');
                font.Print(mark + " " + label, area.X, y, labelWidth * w, ink, paper);
                string text = (side == 0 ? value.Before : value.After) ?? "[absent]";
                font.Print(text, area.X + labelWidth * w, y, area.Width - labelWidth * w, ink, paper);
            }
        }
    }

    internal static string ExpectValue(Cell cell) => cell.Detail ?? "[absent]";
    internal static string ExpectTitle(int side, Cell cell) =>
        (cell.State == "required" ? "REQUIRED" : side == 0 ? "BEFORE" : "AFTER") + (cell.Ordinal is int n ? "  " + n : "  -");

    private void DrawExpectation(VgaSurface font, Rectangle area)
    {
        var reading = Expectation!;
        if (reading.Projection?.Properties is { Length: > 0 } values)
        {
            DrawExpectProperties(font, area, values);
            return;
        }
        var cells = reading.Cells;
        int w = font.CellWidth, h = font.CellHeight, available = area.Height / h;
        int columns = Math.Max(1, area.Width / w);
        var a = ExpectValue(cells[0]).ReplaceLineEndings("\n").Split('\n');
        var b = ExpectValue(cells[1]).ReplaceLineEndings("\n").Split('\n');
        int first = 0;
        while (first < a.Length && first < b.Length && a[first] == b[first]) first++;
        int top = first == a.Length && first == b.Length ? 0 : Math.Max(0, first - Math.Max(0, available / 4 - 1));
        // Long, single-line records can share a prefix wider than both panes.
        // Centre their first differing field instead of hiding it below the fold.
        int offset = 0;
        if (first < a.Length && first < b.Length && Math.Max(a[first].Length, b[first].Length) > columns)
        {
            int prefix = a[first].AsSpan().CommonPrefixLength(b[first].AsSpan());
            offset = Math.Max(0, prefix - columns / 2);
            if (offset > 0) top = first;
        }
        int y = area.Y;
        for (int side = 0; side < 2; side++)
        {
            var lines = side == 0 ? a : b;
            int end = side == 0 ? area.Y + available / 2 * h : area.Bottom;
            if (y + h > end) continue;
            font.Fill(new(area.X, y, area.Width, h), Dim);
            font.Print(" " + ExpectTitle(side, cells[side]), area.X, y, area.Width, Black, Dim);
            y += h;
            for (int k = Math.Min(top, lines.Length - 1); k < lines.Length && y + h <= end; k++)
            {
                bool changed = reading.Detail != "same" &&
                    (k >= a.Length || k >= b.Length || a[k] != b[k] || cells[0].State != cells[1].State);
                string text = lines[k];
                int start = k == first ? offset : 0;
                for (int col = start; col == start || col < text.Length; col += columns)
                {
                    if (y + h > end) break;
                    var piece = text.Substring(col, Math.Min(columns, text.Length - col));
                    if (changed) font.Fill(new(area.X, y, area.Width, h), White);
                    font.Print(piece, area.X, y, area.Width, changed ? Black : White, changed ? White : Black);
                    y += h;
                }
            }
            y = end;
        }
    }
}
