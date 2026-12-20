using System.Text;

namespace T80;

// The editor keeps its two endpoints in source coordinates. Resolve them
// against the current layout so a selection survives a change of width.
internal readonly record struct MdVisual(int Anchor, int Caret, bool Lines);
internal readonly record struct MdPoint(int Row, int X);

internal sealed partial class MarkdownPage
{
    private static bool Content(MdCell cell) => (cell.Style & MdStyle.Decoration) == 0;
    internal int Source(MdPoint p) => p.Row < 0 ? 0 :
        p.X < 0 ? rows[p.Row].Source : rows[p.Row].Cells[p.X].Source;

    // A live block has one navigable position, on its first row. X = -1
    // distinguishes it from a selectable glyph. All its rows share a record.
    private bool SlotStart(int row) => rows[row] is MdInsert &&
        (row == 0 || !ReferenceEquals(rows[row - 1], rows[row]));

    // Borders, heading rules and code gutters have source anchors for
    // scrolling, but never take the cursor. Prefer the approached row.
    internal MdPoint Nearest(int row, int x, int direction = 1)
    {
        if (runs.Count == 0) return new(-1, -1);
        row = Math.Clamp(row, 0, Count - 1);
        for (int pass = 0; pass < 2; pass++, direction = -direction)
        {
            for (int r = pass == 0 ? row : row + direction; (uint)r < Count; r += direction)
            {
                if (SlotStart(r)) return new(r, -1);
                var cells = rows[r].Cells;
                int at = Math.Clamp(x, 0, Math.Max(0, cells.Length - 1));
                for (int i = 0; i < cells.Length; i++)
                {
                    if (at + i < cells.Length && Content(cells[at + i])) return new(r, at + i);
                    if (at >= i && Content(cells[at - i])) return new(r, at - i);
                }
            }
        }
        return new(-1, -1);
    }

    internal MdPoint Locate(int source)
    {
        int row = RowAt(source);
        var cells = rows[row].Cells;
        int closest = -1, distance = int.MaxValue;
        for (int i = 0; i < cells.Length; i++)
        {
            if (!Content(cells[i])) continue;
            int d = Math.Abs(cells[i].Source - source);
            if (d >= distance) continue;
            closest = i;
            distance = d;
            if (d == 0) break;
        }
        return closest < 0 ? Nearest(row, 0) : new(row, closest);
    }

    private (MdPoint From, MdPoint To) Range(MdVisual selection)
    {
        var a = Locate(selection.Anchor);
        var b = Locate(selection.Caret);
        if (a.Row > b.Row || a.Row == b.Row && a.X > b.X) (a, b) = (b, a);
        if (selection.Lines && a.Row >= 0)
            return (Nearest(a.Row, 0), Nearest(b.Row, int.MaxValue));
        return (a, b);
    }

    internal (int Start, string Text) Copy(MdVisual selection)
    {
        var (a, b) = Range(selection);
        if (a.Row < 0) return (0, "");
        while (a.X < 0 && a.Row < b.Row) a = Adjacent(a, 1);
        while (b.X < 0 && b.Row > a.Row) b = Adjacent(b, -1);
        if (a.X < 0) return (Source(a), "");
        var text = new StringBuilder();
        for (int r = a.Row; r <= b.Row; r++)
        {
            var row = rows[r];
            if (row is MdInsert) continue;
            if (r > a.Row && row.Cells.Length == 0 && rows[r - 1] is not MdInsert) text.Append('\n');
            bool wrote = false, gap = false;
            int end = r == b.Row ? b.X : row.Cells.Length - 1;
            for (int i = r == a.Row ? a.X : 0; i <= end; i++)
            {
                var cell = row.Cells[i];
                if (!Content(cell)) { gap = wrote; continue; }
                if (!wrote && r > a.Row) text.Append(row.Before);
                if (gap) text.Append('\t');
                if (cell.Glyph.IsBmp) text.Append((char)cell.Glyph.Value);
                else text.Append(cell.Glyph.ToString());
                wrote = true;
                gap = false;
            }
        }
        if (selection.Lines) text.Append('\n');
        return (Source(a), text.ToString());
    }

    // Motions traverse glyphs in reading order, even where markup spans
    // many source characters or a table wraps two columns independently.
    private MdPoint Adjacent(MdPoint p, int direction)
    {
        for (int r = p.Row; (uint)r < Count; r += direction)
        {
            if (r != p.Row && SlotStart(r)) return new(r, -1);
            var cells = rows[r].Cells;
            int first = r == p.Row ? p.X + direction : direction > 0 ? 0 : cells.Length - 1;
            for (int i = first; (uint)i < cells.Length; i += direction)
                if (Content(cells[i]) && cells[i].Source != Source(p)) return new(r, i);
        }
        return p;
    }

    private int Kind(MdPoint at, bool large)
    {
        if (at.X < 0) return -1;
        var glyph = rows[at.Row].Cells[at.X].Glyph;
        return Rune.IsWhiteSpace(glyph) ? 0 : large || Rune.IsLetterOrDigit(glyph) || glyph.Value == '_' ? 1 : 2;
    }

    private bool Together(MdPoint a, MdPoint b) => a.X >= 0 && b.X >= 0 && (a.Row == b.Row
        ? Math.Abs(a.X - b.X) == 1
        : rows[Math.Max(a.Row, b.Row)].Before.Length == 0);

    private MdPoint Edge(MdPoint p, int direction, bool large, int kind)
    {
        while (true)
        {
            var next = Adjacent(p, direction);
            if (p == next || !Together(p, next) || Kind(next, large) != kind) return p;
            p = next;
        }
    }

    internal (int Start, int End)? Word(int source, bool large, bool around, int count)
    {
        var p = Locate(source);
        if (p.X < 0) return null;
        int kind = Kind(p, large);
        var a = Edge(p, -1, large, kind);
        var b = Edge(p, 1, large, kind);
        if (count > 1) b = Move(b, large ? "end-WORD" : "end-word", count - 1);
        if (around)
        {
            var end = Edge(b, 1, large, 0);
            if (end == b) a = Edge(a, -1, large, 0);
            b = end;
        }
        return (Source(a), Source(b));
    }

    internal MdPoint Move(MdPoint p, string action, int count)
    {
        bool large = action.EndsWith("WORD", StringComparison.Ordinal);

        int direction = action is "left" or "back-word" or "back-WORD" ? -1 : 1;
        bool end = action is "end-word" or "end-WORD";
        for (int i = 0; i < count; i++)
        {
            var next = Adjacent(p, direction);
            if (next == p) break;
            if (action is "left" or "right") { p = next; continue; }
            if (direction > 0 && !end)
            {
                p = Edge(p, direction, large, Kind(p, large));
                next = Adjacent(p, direction);
            }
            do { p = next; next = Adjacent(p, direction); } while (p != next && Kind(p, large) == 0);
            if (direction < 0 || end) p = Edge(p, direction, large, Kind(p, large));
        }
        return p;
    }
}
