namespace T80.Lisp;

// Source offsets stay in the document. Only this view translates offsets to
// VGA positions, so movement, selection and hit testing share one mapping.
internal sealed class EditorView
{
    private readonly TextViewport view = new([""], 8);
    private int desired = -1;
    private int cw = 8, ch = 16;
    private Rectangle area;
    private bool follow = true;
    private string? measured;
    private int[] starts = [0];
    internal EditBuffer Buffer { get; private set; } = new();
    public string Message { get; set; } = "";
    internal string? Prompt { get; set; }
    internal int ErrorAt { get; private set; } = -1;
    internal bool Wrap
    {
        get => view.Wrap;
        set { view.Wrap = value; desired = -1; }
    }

    internal void Open(string source)
    {
        Buffer = new EditBuffer(source);
        Buffer.Select(0, 0);
        view.Reset();
        Clear();
    }

    private void SyncSource()
    {
        if (ReferenceEquals(measured, Buffer.Text)) return;
        measured = Buffer.Text;
        var lines = measured.Split('\n');
        starts = new int[lines.Length];
        for (int i = 1; i < starts.Length; i++)
            starts[i] = starts[i - 1] + lines[i - 1].Length + 1;
        view.SetLines(lines);
    }

    private int Line(int offset)
    {
        int found = Array.BinarySearch(starts, offset);
        return found >= 0 ? found : ~found - 1;
    }

    private (int Row, int Column) Locate(int offset)
    {
        int line = Line(offset);
        return view.Locate(line, offset - starts[line]);
    }

    private int Position(int row, int column)
    {
        var (line, index) = view.Position(row, column);
        return starts[line] + index;
    }

    internal void Clear()
    {
        ErrorAt = desired = -1;
        Message = "";
        follow = true;
    }

    internal void Error(int offset, string reason)
    {
        SyncSource();
        int at = ErrorAt = Math.Clamp(offset, 0, Buffer.Text.Length);
        desired = -1;
        int row = Line(at);
        Message = $"{row + 1},{at - starts[row] + 1}   {reason}";
        Buffer.Select(at, at);
        follow = true;
    }

    internal void Move(Keys key, bool extend, bool document)
    {
        SyncSource();
        view.Measure(view.Columns, view.Rows);
        int at = Buffer.Caret;
        var (row, column) = Locate(at);
        if (desired >= 0) column = desired;
        Clear();
        switch (key)
        {
            case Keys.Home: at = document ? 0 : Position(row, 0); break;
            case Keys.End: at = document ? Buffer.Text.Length : Position(row, int.MaxValue); break;
            case Keys.Right:
                at += at < Buffer.Text.Length && char.IsSurrogatePair(Buffer.Text, at) ? 2 : 1;
                break;
            case Keys.Left:
                at -= at >= 2 && char.IsSurrogatePair(Buffer.Text, at - 2) ? 2 : 1;
                break;
            default:
                int count = key is Keys.PageUp or Keys.PageDown ? Math.Max(1, view.Rows - 2) : 1;
                int dir = key is Keys.Up or Keys.PageUp ? -1 : 1;
                desired = column;
                at = Position(Math.Clamp(row + count * dir, 0, view.Count - 1), column);
                break;
        }
        Buffer.Select(extend ? Buffer.Anchor : at, at);
    }

    internal void Pick(Point p, bool extend, bool expand = false)
    {
        SyncSource();
        view.Measure(view.Columns, view.Rows);
        Clear();
        int row = (int)Math.Clamp(((long)p.Y - area.Y) / ch + view.Top, 0, view.Count - 1);
        int col = (int)Math.Clamp(((long)p.X - area.X + cw / 2) / cw + view.Left, 0, int.MaxValue);
        int at = Position(row, col);
        Buffer.Select(extend ? Buffer.Anchor : at, at);
        if (expand) Buffer.Expand();
    }

    internal void Scroll(int amount)
    {
        SyncSource();
        view.Scroll(0, amount);
        follow = false;
    }

    internal void ScrollHorizontal(int columns)
    {
        if (Wrap || columns == 0) return;
        SyncSource();
        view.Scroll(columns, 0);
        follow = false;
    }

    internal int MeasureRows(int columns, int rows)
    {
        SyncSource();
        view.Measure(columns, rows);
        return view.Count;
    }

    internal bool FirstRow => Locate(Buffer.Caret).Row == 0;
    internal bool LastRow => Locate(Buffer.Caret).Row == view.Count - 1;

    internal void Draw(VgaSurface font, Rectangle bounds, bool cursor)
    {
        area = bounds;
        cw = font.CellWidth;
        ch = font.CellHeight;
        if (bounds.Width < cw || bounds.Height < ch) return;
        int columns = bounds.Width / cw;
        int available = bounds.Height / ch;
        var b = Buffer;
        string status = Prompt ?? b.Error ?? Message;
        string[] info = status.Length == 0 ? [] : status.ReplaceLineEndings("\n").Split('\n');
        int extra = Math.Min(info.Length, Math.Min(6, available / 3));
        int rows = Math.Max(1, available - extra - (extra > 0 ? 1 : 0));
        SyncSource();
        view.Measure(columns, rows);
        var (row, column) = Locate(b.Caret);
        if (follow) view.Reveal(row, column);
        int open = b.Mate(b.Caret) >= 0 ? b.Caret : b.Caret - 1;
        int mate = b.Mate(open);
        int lo = Math.Min(b.Anchor, b.Caret), hi = Math.Max(b.Anchor, b.Caret);
        foreach (var cell in view.Visible())
        {
            int at = starts[cell.Line] + cell.Index;
            bool selected = at >= lo && at < hi;
            bool mark = mate >= 0 && (at == mate || at == open) || at == ErrorAt;
            int ink = !selected && !mark && b.Muted(at) ? VgaSurface.Dim : VgaSurface.White;
            font.Write(cell.Glyph, bounds.X + cell.X * cw, bounds.Y + cell.Y * ch, selected, ink, mark);
        }
        if (cursor && Prompt == null && row >= view.Top && row - view.Top < rows)
        {
            // At the end of a full row draw the insertion bar just inside
            // the right edge, without introducing an extra row or column.
            int col = Wrap ? Math.Min(column, columns) : column - view.Left;
            bool end = b.Caret == b.Text.Length || b.Text[b.Caret] == '\n';
            if (col >= 0 && (col < columns || col == columns && end))
            {
                int x = bounds.X + Math.Min(col * cw, columns * cw - 2 * font.Scale);
                int y = bounds.Y + (row - view.Top) * ch;
                font.Fill(new Rectangle(x, y, 2 * font.Scale, ch), b.Caret < hi ? VgaSurface.Black : VgaSurface.White);
            }
        }
        for (int i = 0; i < extra; i++)
        {
            int y = area.Bottom - (extra - i) * ch;
            string s = info[i];
            if (Prompt != null && s.Length >= columns) s = s[^(columns - 1)..];
            else if (s.Length > columns) s = s[..(columns - 1)] + "~";
            font.Print(s, area.X, y, area.Width, ErrorAt < 0 && Prompt == null ? VgaSurface.Dim : VgaSurface.White);
            if (Prompt != null) font.Fill(new Rectangle(area.X + s.Length * cw, y, font.Scale, ch), VgaSurface.White);
        }
    }
}
