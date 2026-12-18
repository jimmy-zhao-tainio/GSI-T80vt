using System.Text;

namespace T80;

// Scroll positions use VGA cells. Offsets into the original strings stay
// in UTF-16 so a selection or diagnostic can survive any reflow.
internal sealed class TextViewport
{
    private readonly int tabSize;
    private string[] lines = [];
    private CellLine?[] maps = [];
    private int[]? starts;
    private int measuredWidth = -1, widest;
    private (int Line, int Index)? resizeAnchor;
    internal bool Wrap { get; set; }
    internal int Top { get; private set; }
    internal int Left { get; private set; }
    internal int Columns { get; private set; } = 80;
    internal int Rows { get; private set; } = 24;
    internal int Count => starts?[^1] ?? lines.Length;
    internal int LineCount => lines.Length;

    internal TextViewport(string[] lines, int tabSize = 4)
    {
        this.tabSize = tabSize;
        SetLines(lines);
    }

    internal void SetLines(string[] value)
    {
        lines = value.Length == 0 ? [""] : value;
        maps = new CellLine?[lines.Length];
        starts = null;
        resizeAnchor = null;
        measuredWidth = -1;
    }

    internal void Reset()
    {
        resizeAnchor = null;
        Top = Left = 0;
    }

    private CellLine Line(int line) => maps[line] ??= new CellLine(lines[line], measuredWidth, tabSize);

    internal (int Row, int Column) Locate(int line, int index)
    {
        var map = Line(line);
        int part = map.RowAt(index);
        return ((starts?[line] ?? line) + part, map.ColumnAt(index) - map[part].Column);
    }

    internal (int Line, int Index) Position(int row, int column)
    {
        var (line, part) = FindLine(row);
        return (line, Line(line).Position(part, column));
    }

    private (int Line, int Part) FindLine(int row)
    {
        if (starts == null) return (row, 0);
        int i = Array.BinarySearch(starts, row);
        int line = i >= 0 ? i : ~i - 1;
        return (line, row - starts[line]);
    }

    private void Reflow(int width)
    {
        // Keep the first visible character in view across wrap and width
        // changes, including when a long paragraph occupies many rows.
        int line = -1, index = 0;
        if (measuredWidth >= 0)
        {
            // A rounded row boundary is not a new scroll request. Reuse
            // the same source position throughout a sequence of resizes.
            if (width > 0 && resizeAnchor is { } position) (line, index) = position;
            else
            {
                var anchor = FindLine(Top);
                line = anchor.Line;
                var map = Line(line);
                index = Left > 0 ? map.IndexAt(Left) : map[anchor.Part].Start;
                resizeAnchor = width > 0 ? (line, index) : null;
            }
            Array.Clear(maps);
        }
        measuredWidth = width;
        starts = width == 0 ? null : new int[lines.Length + 1];
        widest = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            // Short ordinary lines need no map until they become visible.
            string s = lines[i];
            bool tabs = s.Contains('\t');
            if (starts != null)
                starts[i + 1] = starts[i] + (tabs || s.Length > width ? Line(i).Count : 1);
            else if (tabs || s.Length > widest)
            {
                int cells = tabs || s.AsSpan().ContainsAnyInRange('\ud800', '\udbff') ? Line(i).Columns : s.Length;
                widest = Math.Max(widest, cells);
            }
        }
        if (line >= 0)
        {
            var anchor = Locate(line, index);
            Top = anchor.Row;
            if (width == 0) Left = anchor.Column;
        }
    }

    internal void Measure(int columns, int rows)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        int width = Wrap ? Columns : 0;
        if (measuredWidth != width) Reflow(width);
        Clamp(0, 0);
    }

    private void Clamp(int dx, int dy)
    {
        if (dy != 0 || !Wrap && dx != 0) resizeAnchor = null;
        Top = (int)Math.Clamp((long)Top + dy, 0, Math.Max(0, Count - Rows));
        Left = Wrap ? 0 : (int)Math.Clamp((long)Left + dx, 0, Math.Max(0, widest - Columns));
    }

    internal void Reveal(int row, int column)
    {
        resizeAnchor = null;
        Top = Math.Clamp(Top, Math.Max(0, row - Rows + 1), row);
        if (!Wrap) Left = Math.Clamp(Left, Math.Max(0, column - Columns + 1), column);
        Clamp(0, 0);
    }

    internal void Scroll(int dx, int dy)
    {
        Measure(Columns, Rows);
        Clamp(dx, dy);
    }

    internal void Scroll(Rectangle bounds, int dx, int dy, int cellHeight)
    {
        Measure(bounds.Width / Math.Max(1, cellHeight / 2), bounds.Height / Math.Max(1, cellHeight));
        Clamp(dx, dy);
    }

    internal IEnumerable<(int Line, int Index, int X, int Y, Rune Glyph)> Visible()
    {
        for (int y = 0; y < Rows && Top + y < Count; y++)
        {
            var (line, part) = FindLine(Top + y);
            var map = Line(line);
            var row = map[part];
            string s = lines[line];
            int origin = row.Column + Left;
            int at = Left == 0 ? row.Start : map.IndexAt(origin);
            int x = map.ColumnAt(at) - origin;
            while (at < row.End && x < Columns)
            {
                if (!Rune.TryGetRuneAt(s, at, out var glyph)) glyph = Rune.ReplacementChar;
                int next = s[at] == '\t' ? map.ColumnAt(at + 1) - origin : x + 1;
                if (Rune.IsControl(glyph)) glyph = new Rune(' ');
                for (int col = Math.Max(0, x); col < Math.Min(next, Columns); col++)
                    yield return (line, at, col, y, glyph);
                x = next;
                at += glyph.Utf16SequenceLength;
            }

            // The final cell can represent a selected physical newline.
            if (part == map.Count - 1 && x >= 0 && x < Columns)
                yield return (line, row.End, x, y, new Rune(' '));
        }
    }

    internal void Draw(VgaSurface surface, Rectangle area)
    {
        int cw = surface.CellWidth, ch = surface.CellHeight;
        if (area.Width < cw || area.Height < ch) return;
        Measure(area.Width / cw, area.Height / ch);
        foreach (var cell in Visible())
            surface.Write(cell.Glyph, area.X + cell.X * cw, area.Y + cell.Y * ch, false, VgaSurface.White, false);
    }
}
