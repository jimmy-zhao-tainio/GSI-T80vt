namespace T80;

// A page is an immutable rendering of one source revision at one width.
// Source runs are sorted separately: the cells of a wrapped table row are
// displayed in visual order, which can differ from their order in the file.
internal sealed partial class MarkdownPage
{
    internal const int MaxLength = 2 * 1024 * 1024;
    private readonly List<MdRow> rows = [];
    private readonly List<(int Source, int Row)> runs = [];
    private readonly int margin, length;
    internal int Count => rows.Count;
    internal MdRow this[int row] => rows[row];

    internal static MarkdownPage? TryCreate(string source, int width)
    {
        if (source.Length > MaxLength || width <= 0) return null;
        try { return new MarkdownPage(source, width); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException
            or OverflowException or IndexOutOfRangeException or FormatException)
        {
            // Damaged or pathologically dense markup can still open as text.
            return null;
        }
    }

    internal MarkdownPage(string source, int width)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        length = source.Length;
        margin = Math.Max((width - 100) / 2, width >= 64 ? 2 : width >= 32 ? 1 : 0);
        int budget = 4 * 1024 * 1024;
        foreach (var row in new MdBlocks(source).Layout(width - margin * 2))
        {
            budget -= row.Cells.Length;
            if (budget < 0 || rows.Count >= 256 * 1024) throw new InvalidDataException("Markdown page too large");
            int index = rows.Count;
            rows.Add(row);
            // Table rules borrow the adjacent record's offset. Indexing
            // them would send searches for its first word to the rule.
            if (!Array.Exists(row.Cells, c => (c.Style & MdStyle.Decoration) == 0)) continue;
            int last = row.Source;
            runs.Add((last, index));
            foreach (var cell in row.Cells)
            {
                if ((cell.Style & MdStyle.Decoration) != 0) continue;
                if (cell.Source < last || cell.Source > last + 1) runs.Add((cell.Source, index));
                last = cell.Source;
            }
        }
        if (rows.Count == 0) rows.Add(new(0, []));
        runs.Sort();
    }

    internal int RowAt(int offset)
    {
        int lo = 0, hi = runs.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (runs[mid].Source <= offset) lo = mid + 1;
            else hi = mid;
        }
        return lo == 0 ? 0 : runs[lo - 1].Row;
    }

    internal MdCell? CellAt(int row, int column)
    {
        if ((uint)row >= rows.Count) return null;
        var cells = rows[row].Cells;
        int x = column - margin;
        return (uint)x < cells.Length ? cells[x] : null;
    }

    internal int Position(int row, int column)
    {
        var p = Nearest(row, column - margin);
        return Math.Clamp(Source(p), 0, length);
    }

    internal void Draw(VgaSurface font, Rectangle bounds, int top, int highlight = -1, int highlightEnd = -1,
        int caret = -1, MdVisual? visual = null)
    {
        var cursor = caret < 0 ? new MdPoint(-1, -1) : Locate(caret);
        var (from, to) = visual is { } selection ? Range(selection) : default;
        const int paper = unchecked((int)0xff323232), body = unchecked((int)0xffcecece);
        int w = font.CellWidth, h = font.CellHeight;
        int height = Math.Min(Count - top, bounds.Height / h);
        for (int i = 0; i < height; i++)
        {
            var cells = rows[i + top].Cells;
            int y = bounds.Y + i * h;
            for (int j = 0; j < cells.Length && j + margin < bounds.Width / w; j++)
            {
                var cell = cells[j];
                var style = cell.Style;
                int r = i + top;
                bool selected = Content(cell) && (visual.HasValue
                    ? (r > from.Row || r == from.Row && j >= from.X) && (r < to.Row || r == to.Row && j <= to.X)
                    : cell.Source >= highlight && cell.Source < highlightEnd);
                selected |= cursor.Row == r && cursor.X == j;
                bool reverse = (style & MdStyle.Inverse) != 0;
                int fg = (style & MdStyle.Dim) != 0 ? VgaSurface.Dim :
                    (style & (MdStyle.Strong | MdStyle.Code | MdStyle.Literal | MdStyle.Link | MdStyle.Task | MdStyle.Emphasis)) != 0
                        ? VgaSurface.White : body;
                int bg = (style & MdStyle.Code) != 0 ? paper : VgaSurface.Black;
                if (reverse) (fg, bg) = (VgaSurface.Black, VgaSurface.White);
                if (selected) (fg, bg) = reverse ? (VgaSurface.White, VgaSurface.Black) : (VgaSurface.Black, VgaSurface.White);
                font.Write(cell.Glyph, bounds.X + (j + margin) * w, y, fg, bg,
                    (style & (MdStyle.Link | MdStyle.Emphasis)) != 0, (style & MdStyle.Strike) != 0);
            }
        }
    }
}
