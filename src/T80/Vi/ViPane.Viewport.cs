using System.Runtime.CompilerServices;

namespace T80.Vi;

internal sealed partial class ViPane
{
    // A row addresses a segment of a real document line. The viewport
    // stores only its source anchor, so edits and resizes can reflow it.
    private readonly record struct Row(int Line, int Part)
    {
        internal bool Before(Row other) => Line < other.Line || Line == other.Line && Part < other.Part;
    }

    private readonly ConditionalWeakTable<string, CellLine> layout = new();
    private bool wrap, inserting, aligned;
    private int widest, displayedExtra = -1;
    internal int Left => left;

    internal bool SoftWrap
    {
        get => wrap;
        set
        {
            if (value == wrap) return;
            // Convert the first visible character between a panned column
            // and a wrapped source offset, leaving the caret independent.
            if (manualTop != null)
            {
                int line = Top;
                if (value) manualTop = top = Position(line, left);
                else
                {
                    var map = Map(line);
                    int start = Document.Text.Start(line);
                    left = Math.Min(map.ColumnAt(top - start), Math.Max(0, map.Columns - columns));
                    manualTop = top = start;
                }
            }
            if (value) left = 0;
            wrap = value;
            displayedExtra = -1;
            layout.Clear();
        }
    }

    // Syntax retains unchanged line strings across edits. Width is local
    // to the pane, and replaced strings can drop out of this cache.
    private CellLine Map(int line)
    {
        string s = syntax.Get(line).Text;
        if (!layout.TryGetValue(s, out var map))
        {
            map = new CellLine(s, wrap ? columns : 0);
            layout.Add(s, map);
        }
        widest = Math.Max(widest, map.Columns);
        return map;
    }

    internal int Column
    {
        get
        {
            int line = Document.Text.LineAt(caret);
            return Map(line).ColumnAt(caret - Document.Text.Start(line));
        }
    }

    internal int Position(int line, int column) => Document.Text.Start(line) + Map(line).IndexAt(column);

    internal int VisualColumn
    {
        get
        {
            if (!wrap) return Column;
            var row = At(caret, ExtraLine(true));
            var map = Map(row.Line);
            return row.Part == map.Count ? 0 : Column - map[row.Part].Column;
        }
    }

    // A full final row has no cell for a trailing insert cursor. Only the
    // active insertion point needs a continuation, never every full row.
    private int ExtraLine(bool insert)
    {
        if (!wrap || !insert) return -1;
        var text = Document.Text;
        int line = text.LineAt(caret);
        if (caret != text.End(line)) return -1;
        var map = Map(line);
        return map[map.Count - 1].Width >= columns ? line : -1;
    }

    private Row At(int offset, int extra)
    {
        var text = Document.Text;
        int line = text.LineAt(offset);
        if (!wrap) return new(line, 0);
        var map = Map(line);
        int part = line == extra && offset == text.End(line) ? map.Count : map.RowAt(offset - text.Start(line));
        return new(line, part);
    }

    private int Parts(int line, int extra) => Map(line).Count + (line == extra ? 1 : 0);

    // Skip across a long wrapped line in one step. Ordinary vertical
    // scrolling needs no line maps at all when wrapping is disabled.
    private Row Shift(Row from, int delta, int extra, int last = int.MaxValue)
    {
        last = Math.Min(last, Document.Text.Lines - 1);
        if (!wrap) return new((int)Math.Clamp((long)from.Line + delta, 0, last), 0);
        if (delta > Document.Text.Length) return new(last, Parts(last, extra) - 1);
        if (delta < -Document.Text.Length) return new(0, 0);
        int line = from.Line;
        long part = (long)from.Part + delta;
        while (part < 0 && line > 0) part += Parts(--line, extra);
        while (line < last)
        {
            int count = Parts(line, extra);
            if (part < count) break;
            part -= count;
            line++;
        }
        line = Math.Min(line, last);
        return new(line, (int)Math.Clamp(part, 0, Parts(line, extra) - 1));
    }

    private void SetTop(Row row, int extra)
    {
        var text = Document.Text;
        // Only consult the end of the document when the viewport could
        // actually reach it. This keeps first paint local in large files.
        if (!aligned && text.Lines - row.Line < Rows)
        {
            int last = text.Lines - 1;
            var bottom = new Row(last, wrap ? Parts(last, extra) - 1 : 0);
            var limit = Shift(bottom, 1 - Rows, extra);
            if (limit.Before(row)) row = limit;
        }
        top = text.Start(row.Line);
        if (row.Part == 0) return;
        var map = Map(row.Line);
        top = row.Part == map.Count ? text.End(row.Line) : top + map[row.Part].Start;
    }

    internal void Scroll(int rows)
    {
        aligned = false;
        if (EnsurePage())
        {
            SetPageTop((long)pageTop + rows);
            AnchorPage();
            return;
        }
        int extra = ExtraLine(inserting);
        SetTop(Shift(At(top, extra), rows, extra), extra);
        manualTop = top;
    }

    private int MaxLeft()
    {
        // Remember wide lines across vertical scrolls. A document edit
        // invalidates this lower bound, then only visible rows need reading.
        int extra = 0;
        int first = Top, end = Math.Min(first + Rows, Document.Text.Lines);
        for (int line = first; line < end; line++)
        {
            int width = Map(line).Columns;
            if (inserting && caret == Document.Text.End(line)) extra = width + 1;
        }
        return Math.Max(0, Math.Max(widest, extra) - columns);
    }

    internal void ScrollHorizontal(int columns)
    {
        if (Markdown || wrap || columns == 0) return;
        left = (int)Math.Clamp((long)left + columns, 0, Math.Max(left, MaxLeft()));
        manualTop ??= top;
    }

    internal void Center(int? rowsAbove = null)
    {
        if (EnsurePage())
        {
            SetPageTop(page!.RowAt(caret) - Rows / 2);
            Reveal();
            return;
        }
        Reveal();
        // A paired jump may need blank space below a short file to keep
        // the compared positions level. Ordinary movement releases it.
        aligned = rowsAbove.HasValue;
        int extra = ExtraLine(inserting);
        SetTop(Shift(At(caret, extra), -(rowsAbove ?? Rows / 2), extra), extra);
    }

    internal void HoldViewport() => manualTop = top;

    internal void Reveal()
    {
        aligned = false;
        manualTop = null;
    }

    internal void Place(Rectangle bounds, int cw, int ch)
    {
        Bounds = bounds;
        pageCellWidth = cw;
        pageCellHeight = ch;
        int width = Math.Max(1, bounds.Width / cw);
        if (wrap && width != columns)
        {
            layout.Clear();
            displayedExtra = -1;
        }
        if (width > columns && left > 0) left = Math.Min(left, Math.Max(0, widest - width));
        columns = width;
        Rows = Math.Max(1, bounds.Height / ch);
    }

    private int Offset(Row row, int column)
    {
        var map = Map(row.Line);
        return row.Part == map.Count ? Document.Text.End(row.Line) :
            Document.Text.Start(row.Line) + map.Position(row.Part, column);
    }

    internal int MoveRows(int delta, int preferredColumn, bool insert, int lastLine)
    {
        int extra = ExtraLine(insert);
        var row = Shift(At(caret, extra), delta, extra, lastLine);
        int at = Offset(row, preferredColumn);
        var text = Document.Text;
        if (insert || at != text.End(row.Line) || at == text.Start(row.Line)) return at;
        return at >= 2 && char.IsSurrogatePair(text[at - 2], text[at - 1]) ? at - 2 : at - 1;
    }

    internal void Pick(int x, int y)
    {
        if (EnsurePage())
        {
            Caret = page!.Position(pageTop + y, x);
            AnchorPage();
            return;
        }
        // The command layer can leave insert mode before dispatching the
        // click. Hit-test the rows that were actually painted.
        Caret = Offset(Shift(At(top, displayedExtra), y, displayedExtra), left + x);
    }
}
