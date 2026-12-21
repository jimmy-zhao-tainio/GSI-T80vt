using System.Globalization;
using T80.Analysis;
using static T80.VgaSurface;

namespace T80.Correlation;

// A commit column always refers to the same parent comparison across files.
// Long histories scroll instead of merging unrelated commits into one mark.
internal sealed class CouplingView
{
    private readonly CouplingFrame data;
    private readonly string[] with, without, differences;
    private Rectangle list, plot;
    private int first, firstColumn, visibleColumns, pitch, visible = 1, noteTop;
    private bool commits, notes;

    internal int Index { get; private set; }
    internal int Column { get; private set; }
    internal int Count => data.Rows.Length;
    internal int Columns => data.Timeline.Length;
    internal string Selected => Row.Path;
    internal Rectangle Plot => plot;
    internal CouplingRow Row => data.Rows[Index];
    internal CouplingColumn Commit => data.Timeline[Column];

    internal CouplingView(CouplingFrame data)
    {
        this.data = data;
        if (Count == 0 || Columns == 0 || data.Rows.Any(r => r.Touched.Length != Columns || r.Eligible.Length != Columns))
            throw new IOException("Incomplete coupling history");
        with = data.Rows.Select(r => Fraction(r.Joint, r.WithAnchor)).ToArray();
        without = data.Rows.Select(r => Fraction(r.Other, r.WithoutAnchor)).ToArray();
        differences = data.Rows.Select(r => r.DifferencePp?.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) ?? "?").ToArray();
        Column = Enumerable.Range(0, Columns).FirstOrDefault(c =>
            Row.Eligible[c] == '1' && Row.Touched[c] == '1' && (Row.Joint == 0 || data.Timeline[c].Anchor));
    }

    private static string Fraction(int count, int total) => total == 0 ? "?/0" : $"{count}/{total}";

    internal string State(int column) => Row.Eligible[column] switch
    {
        '0' => "absent",
        '?' => "unknown",
        _ when data.Timeline[column].Anchor => Row.Touched[column] == '1' ? "A + B" : "A only",
        _ => Row.Touched[column] == '1' ? "B only" : "neither"
    };

    internal string Describe() =>
        $"COUPLING  {data.Revision[..8]}  {data.Offset + Index + 1}/{data.Total}  COMMIT {Column + 1}/{Columns}" +
        $"  {Row.WithAnchor + Row.WithoutAnchor} ELIGIBLE  {Row.Eligible.Count(c => c == '0')} ABSENT" +
        $"  {Row.Eligible.Count(c => c == '?')} UNKNOWN";

    private void Navigate(int delta)
    {
        if (notes) noteTop = (int)Math.Clamp((long)noteTop + delta, 0, int.MaxValue);
        else if (commits) Column = Math.Clamp(Column + delta, 0, Columns - 1);
        else Index = Math.Clamp(Index + delta, 0, Count - 1);
    }

    internal void Key(string key)
    {
        switch (key)
        {
            case "n" or "N": notes = !notes; noteTop = 0; break;
            case "<BS>" when notes: notes = false; break;
            case "<BS>": commits = false; list = plot = Rectangle.Empty; break;
            case " " when notes: Navigate(visible); break;
            case " " or "<CR>" when !notes: commits = !commits; list = plot = Rectangle.Empty; break;
            case "k" or "<Up>": Navigate(-1); break;
            case "j" or "<Down>": Navigate(1); break;
            case "<PageUp>": Navigate(-visible); break;
            case "<PageDown>": Navigate(visible); break;
            case "<Home>": Navigate(notes ? -noteTop : -Math.Max(Columns, Count)); break;
            case "<End>": Navigate(notes ? int.MaxValue : Math.Max(Columns, Count)); break;
            case "h" or "<Left>" when !notes: Column = Math.Max(0, Column - 1); break;
            case "l" or "<Right>" when !notes: Column = Math.Min(Columns - 1, Column + 1); break;
        }
    }

    private void Pick(Point pt)
    {
        int row = first + (pt.Y - list.Top) / pitch;
        if (commits) Column = row;
        else
        {
            Index = row;
            if (plot.Contains(pt)) Column = firstColumn + (pt.X - plot.X) * visibleColumns / plot.Width;
        }
    }

    internal bool Press(Point pt)
    {
        if (notes || !list.Contains(pt)) return false;
        Pick(pt);
        return true;
    }

    internal bool Move(Point pt)
    {
        if (notes || commits || !plot.Contains(pt)) return false;
        var before = (Index, Column);
        Pick(pt);
        return before != (Index, Column);
    }

    internal void Scroll(Point pt, bool horizontal, int delta)
    {
        if (delta == 0) return;
        if (horizontal && !notes) Column = Math.Clamp(Column + Math.Sign(delta), 0, Columns - 1);
        else Navigate(Math.Sign(delta));
    }

    internal void Draw(VgaSurface font, Rectangle area, string? error, long? ticks = null)
    {
        list = plot = Rectangle.Empty;
        int w = font.CellWidth, h = font.CellHeight, cols = area.Width / w;
        if (cols < 8 || area.Height < h * 3) return;
        area.Height -= h;
        font.Fill(new(area.X, area.Bottom, area.Width, h), White);
        font.Print(" " + (error ?? Describe()), area.X, area.Bottom, area.Width, Black, White);
        if (notes)
        {
            var lines = data.Notes.SelectMany(s => s.Chunk(cols).Select(c => new string(c))).ToArray();
            visible = area.Height / h;
            noteTop = Math.Clamp(noteTop, 0, Math.Max(0, lines.Length - visible));
            for (int j = 0; j < Math.Min(visible, lines.Length - noteTop); j++)
                font.Print(lines[noteTop + j], area.X, area.Y + h * j, area.Width, White);
            return;
        }

        // At narrower sizes give priority to the exact fractions and the file.
        // Full paths and the inspected commit remain available below the list.
        string[] footer = [$"A  {data.Anchor}", $"B  {Selected}", commits
            ? $"{Commit.Id}  {Commit.Date}  {State(Column)}"
            : $"{Commit.Id[..8]}  {Commit.Date}  {State(Column)}   {Commit.Subject}"];
        int reserved = Math.Min(3, Math.Max(0, area.Height / h - 4));
        for (int i = 3 - reserved; i < 3; i++)
        {
            string value = footer[i];
            if (value.Length > cols) value = i == 2 ? value[..(cols - 1)] + "~" : value[..3] + "~" + value[^(cols - 4)..];
            font.Print(value, area.X, area.Bottom - (3 - i) * h, area.Width, i == 2 ? Dim : White);
        }
        area.Height -= reserved * h;
        if (commits) DrawCommits(font, area);
        else DrawHistory(font, area);
    }

    private void DrawCommits(VgaSurface font, Rectangle area)
    {
        int h = pitch = font.CellHeight;
        visible = Math.Min(Columns, area.Height / h - 1);
        first = Math.Clamp(Column - visible / 2, 0, Columns - visible);
        font.Print($"  {with[Index]} WITH A   {without[Index]} WITHOUT A   {differences[Index]} pp   {Path.GetFileName(Selected)}",
            area.X, area.Y, area.Width);
        list = new(area.X, area.Y + h, area.Width, visible * h);
        for (int i = first; i < first + visible; i++)
        {
            var c = data.Timeline[i];
            int y = list.Top + (i - first) * h;
            bool on = i == Column;
            if (on) font.Fill(new(list.X, y, list.Width, h), White);
            font.Print($" {i + 1,4}  {c.Date}  {State(i),-7}  {c.Id[..8]}  {c.Subject}",
                list.X, y, list.Width, on ? Black : White, on ? White : Black);
        }
    }

    private void DrawHistory(VgaSurface font, Rectangle area)
    {
        int w = font.CellWidth, h = font.CellHeight, s = font.Scale, cols = area.Width / w;
        int digits = data.Total.ToString().Length;
        int right = cols - 1;
        int a = Math.Max(6, with.Max(v => v.Length)), b = Math.Max(9, without.Max(v => v.Length));
        int delta = right - 8;
        int bars = cols >= 125 ? 7 : 0;
        int zero = cols >= 100 ? right - 5 : 0;
        if (zero != 0) delta -= 11;
        int withoutCol = delta - b - bars - 2, withCol = withoutCol - a - bars - 2;
        if (withCol < digits + 5) withCol = cols;
        int field = cols >= 64 ? cols / 3 + 1 : Math.Min(digits + 2, cols - 2);
        bool graph = cols >= 64;
        int body = area.Height - h - (graph && area.Height >= 5 * h ? h : 0);
        visible = Math.Min(Count, body / h);
        first = Math.Clamp(Index - visible / 2, 0, Count - visible);
        pitch = Math.Min(26 * s, body / visible);
        list = new(area.X, area.Y + h, area.Width, pitch * visible);
        int start = area.X + (digits + 2) * w;
        if (graph)
        {
            plot = new(start, list.Y, area.X + (field - 2) * w - start, list.Height);
            visibleColumns = Math.Min(Columns, Math.Max(1, plot.Width / (6 * s)));
            firstColumn = Math.Clamp(firstColumn, 0, Columns - visibleColumns);
            if (Column < firstColumn || Column >= firstColumn + visibleColumns)
                firstColumn = Math.Clamp(Column - visibleColumns / 2, 0, Columns - visibleColumns);
            DrawColumns(font, area);
        }

        void Label(int col, string text) => font.Print(text, area.X + col * w, area.Y, (cols - col) * w);
        Label(field, "B");
        if (withCol < cols)
        {
            Label(withCol, "WITH A");
            Label(withoutCol, "WITHOUT A");
            Label(delta, "DELTA pp");
        }
        for (int i = first; i < first + visible; i++)
        {
            var row = data.Rows[i];
            int y = list.Top + (i - first) * pitch + (pitch - h) / 2;
            bool on = i == Index;
            int ink = on ? Black : White, paper = on ? White : Black;
            int Tone(int intensity) => Grey(on ? 255 - intensity : intensity);
            if (on) font.Fill(new(area.X + (field - 1) * w, y, area.Width - (field - 1) * w, h), paper);
            font.Print((data.Offset + i + 1).ToString().PadLeft(digits), area.X, y, digits * w, on ? White : Dim);
            string file = Path.GetFileName(row.Path);
            int room = withCol - field - 1;
            if (file.Length > room && file.IndexOf('.') < file.LastIndexOf('.')) file = file[(file.IndexOf('.') + 1)..];
            if (file.Length > room) file = Path.GetFileNameWithoutExtension(file);
            if (file.Length > room && room > 1) file = "~" + file[^(room - 1)..];
            font.Print(file, area.X + field * w, y, room * w, ink, paper);
            if (withCol >= cols) continue;

            void Rate(int col, string text, int length, int value, int total)
            {
                int px = area.X + col * w;
                font.Print(text.PadLeft(length), px, y, length * w, ink, paper);
                if (total == 0 || bars == 0) return;
                int left = px + (length + 1) * w, size = bars * w;
                font.Fill(new(left, y + 6 * s, size, 4 * s), Tone(40));
                font.Fill(new(left, y + 6 * s, (int)Math.Round((double)value / total * size), 4 * s), Tone(222));
            }
            Rate(withCol, with[i], a, row.Joint, row.WithAnchor);
            Rate(withoutCol, without[i], b, row.Other, row.WithoutAnchor);
            font.Print(differences[i].PadLeft(6), area.X + delta * w, y, 6 * w, ink, paper);
            if (zero == 0 || row.DifferencePp is not double pp) continue;
            int axis = area.X + zero * w, length = (int)Math.Round(pp / 100 * 5 * w);
            font.Fill(new(axis, y - (pitch - h) / 2, s, pitch), Tone(64));
            font.Fill(new(axis + Math.Min(length, 0), y + 6 * s, Math.Abs(length), 4 * s), Tone(190));
            font.Fill(new(axis + length - s, y + 4 * s, 2 * s, 8 * s), ink);
        }
    }

    private static int Grey(int intensity) => Black | intensity * 0x10101;

    private void DrawColumns(VgaSurface font, Rectangle area)
    {
        int s = font.Scale, w = font.CellWidth, h = font.CellHeight;
        int step = plot.Width / visibleColumns;
        int dot = Math.Min(4 * s, (step - 1) / 2);
        font.Print("A", plot.X - 3 * w, area.Y, w);
        for (int j = 0; j < visibleColumns; j++)
        {
            int c = firstColumn + j;
            var commit = data.Timeline[c];
            int x = plot.X + (int)((j + .5) * plot.Width / visibleColumns);
            if (commit.Anchor)
            {
                font.Fill(new(x - dot, area.Y + h / 4, dot * 2, h / 2), White);
                font.Fill(new(x - dot, plot.Y, dot * 2, plot.Height), Grey(22));
            }
            else font.Fill(new(x - s, area.Y + h / 2, s * 2, s * 2), Dim);
            if (c == Column) font.Fill(new(x, plot.Y, s, plot.Height), Grey(75));
            for (int i = first; i < first + visible; i++)
            {
                int y = plot.Y + (i - first) * pitch + pitch / 2;
                var row = data.Rows[i];
                char eligible = row.Eligible[c];
                bool selected = c == Column && i == Index;
                if (eligible == '?')
                {
                    for (int k = -dot; k <= dot; k++)
                    {
                        font.Fill(new(x + k, y + k, s, s), Dim);
                        font.Fill(new(x + k, y - k, s, s), Dim);
                    }
                }
                else if (eligible == '1')
                {
                    if (row.Touched[c] == '1')
                        Spot(x, y, selected ? Math.Max(1, dot - s) : dot, commit.Anchor ? 255 : 168, false);
                    else font.Fill(new(x - s, y - s, 2 * s, 2 * s), Grey(i == Index ? 148 : 68));
                }
                if (selected) Spot(x, y, Math.Min(step / 2, 6 * s), 255, true);
            }
        }
        if (plot.Bottom + h <= area.Bottom && plot.Width >= 21 * w)
        {
            font.Print(data.Timeline[firstColumn].Date, plot.Left, plot.Bottom, 10 * w);
            font.Print(data.Timeline[firstColumn + visibleColumns - 1].Date, plot.Right - 10 * w, plot.Bottom, 10 * w);
        }

        void Spot(int x, int y, int radius, int intensity, bool ring)
        {
            for (int v = -radius; v <= radius; v++)
            for (int u = -radius; u <= radius; u++)
            {
                double d = Math.Sqrt(v * v + u * u);
                double fraction = ring ? s - Math.Abs(d - radius + .5) : radius - d;
                if (fraction > 0) font.Fill(new(x + u, y + v, 1, 1), Grey((int)(intensity * Math.Min(1, fraction))));
            }
        }
    }
}
