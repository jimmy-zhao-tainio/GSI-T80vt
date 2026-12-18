namespace T80;

// A visual row is a slice of a single source line. Column is measured from
// the logical line's left edge so tab stops never change when a pane resizes.
internal readonly record struct CellRow(int Start, int End, int Column, int Width);

internal sealed class CellLine
{
    private readonly string text;
    private readonly List<CellRow>? rows;
    // Most lines have a 1:1 mapping. Record only the ends of exceptions.
    private readonly List<(int Index, int Column)>? stops;

    internal int Count => rows?.Count ?? 1;
    internal int Columns { get; }

    internal CellLine(string text, int width, int tabSize = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tabSize);
        this.text = text;
        int start = 0, origin = 0, column = 0, split = 0, splitColumn = 0;
        bool word = false;
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            int length = char.IsSurrogatePair(text, i) ? 2 : 1;
            int cells = c == '\t' ? tabSize - column % tabSize : 1;
            if (width > 0 && i > start && column - origin + cells > width)
            {
                rows ??= [];
                // Prefer a complete word. If none fits, take as many glyphs
                // as fit. A tab wider than a pane still occupies just one row.
                if (split > start && !char.IsWhiteSpace(c) && column - splitColumn + cells <= width)
                {
                    rows.Add(new(start, split, origin, splitColumn - origin));
                    start = split;
                    origin = splitColumn;
                    word = i > start;
                }
                else
                {
                    rows.Add(new(start, i, origin, Math.Min(width, column - origin)));
                    start = i;
                    origin = column;
                    word = false;
                }
            }

            i += length;
            column += cells;
            if (cells != length) (stops ??= []).Add((i, column));
            if (!char.IsWhiteSpace(c)) word = true;
            else if (word) { split = i; splitColumn = column; }
        }
        Columns = column;
        if (width > 0 && column - origin > width) rows ??= [];
        rows?.Add(new(start, text.Length, origin, Math.Min(width, column - origin)));
    }

    internal CellRow this[int row] => rows != null ? rows[row] :
        row == 0 ? new(0, text.Length, 0, Columns) : throw new ArgumentOutOfRangeException(nameof(row));

    internal int RowAt(int index)
    {
        int lo = 0, hi = Count;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (this[mid].Start <= index) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    internal int ColumnAt(int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        if (stops == null) return index;
        if (index > 0 && char.IsSurrogatePair(text, index - 1)) index--;
        int lo = 0, hi = stops.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (stops[mid].Index <= index) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return index;
        var last = stops[lo - 1];
        return last.Column + (index - last.Index);
    }

    internal int IndexAt(int column)
    {
        column = Math.Clamp(column, 0, Columns);
        if (stops == null) return column;
        int lo = 0, hi = stops.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (stops[mid].Column <= column) lo = mid + 1;
            else hi = mid;
        }
        var last = lo == 0 ? default : stops[lo - 1];
        int index = last.Index + (column - last.Column);
        // All cells occupied by a tab hit the same source character.
        return lo == stops.Count ? index : Math.Min(index, stops[lo].Index - 1);
    }

    internal int Position(int row, int column)
    {
        var span = this[row];
        if (row + 1 == Count && column >= span.Width) return text.Length;
        return IndexAt(span.Column + Math.Clamp(column, 0, Math.Max(0, span.Width - 1)));
    }
}
