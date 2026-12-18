namespace T80.Screen;

/// <summary>
/// A single writer owns this grid. Feed, resize and read it on the same thread.
/// The visible rows are [TopLine, TopLine + Rows). Only full-page scrolling
/// in the primary buffer moves rows into history.
/// </summary>
public sealed partial class TerminalScreen
{
    private static readonly Cell Blank = new("");
    private readonly int historyLimit;
    private readonly bool vgaCells;
    private readonly Dictionary<long, (Cell[] Original, Cell[] Visible)> history = new();
    private readonly HashSet<int> tabStops = new();
    private Page primary;
    private Page page;
    private long primaryTop;

    private readonly record struct SavedCursor(int X, int Y, Cell Pen, bool Origin, bool Wrap);

    private sealed class Page(int columns, int rows)
    {
        public Cell[][] Lines = Enumerable.Range(0, rows).Select(_ => NewLine(columns)).ToArray();
        public int X, Y, Top;
        public int Bottom = rows - 1;
        public bool Origin, Insert, PendingWrap;
        public bool Wrap = true;
        public Cell Pen = Blank;
        public SavedCursor Saved = new(0, 0, Blank, false, true);
    }

    public TerminalScreen(int columns, int rows, int historyLimit = 10000, bool vgaCells = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(historyLimit);
        Columns = columns;
        Rows = rows;
        this.historyLimit = historyLimit;
        this.vgaCells = vgaCells;
        page = primary = new Page(columns, rows);
        AddDefaultTabs(0, columns);
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public int CursorX => page.X;
    public int CursorY => page.Y;
    public bool CursorVisible { get; private set; } = true;
    public bool AlternateScreen => page != primary;
    public bool ApplicationCursorKeys { get; private set; }
    public bool BracketedPaste { get; private set; }
    public long FirstLine => AlternateScreen ? 0 : primaryTop - history.Count;
    public long TopLine => AlternateScreen ? 0 : primaryTop;

    public event Action<string>? Reply;
    public event Action<string>? Osc;
    public event Action<int>? EraseDisplay;
    public event Action? CursorShown;

    /// <summary>A borrowed row for immediate reading. Do not mutate it or retain it across updates.</summary>
    public Cell[] GetLine(long absoluteLine)
    {
        if (absoluteLine < FirstLine || absoluteLine >= TopLine + Rows)
            throw new ArgumentOutOfRangeException(nameof(absoluteLine));
        if (absoluteLine >= TopLine)
            return page.Lines[absoluteLine - TopLine];

        // Fit only the history rows being viewed. Retain the originals so a narrower
        // viewport can never destroy text by reading it.
        var line = history[absoluteLine];
        if (line.Visible.Length != Columns)
        {
            line.Visible = FitLine(line.Original, Columns);
            history[absoluteLine] = line;
        }
        return line.Visible;
    }

    private static Cell[] NewLine(int columns)
    {
        var line = new Cell[columns];
        Array.Fill(line, Blank);
        return line;
    }

    private static Cell[] FitLine(Cell[] line, int columns)
    {
        if (line.Length == columns) return line;
        var result = NewLine(columns);
        Array.Copy(line, result, Math.Min(columns, line.Length));
        if (columns < line.Length && line[columns].Continuation)
            result[^1] = Blank;
        return result;
    }

    /// <summary>Resize without rewrapping existing lines. This preserves absolute line anchors.</summary>
    public void Resize(int columns, int rows) => Resize(columns, rows, restoreHistory: true);

    /// <summary>Set restoreHistory to false when the host keeps its first live row on growth.</summary>
    public void Resize(int columns, int rows, bool restoreHistory)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        if (columns == Columns && rows == Rows) return;

        ResizePage(primary, columns, rows, restoreHistory);
        if (AlternateScreen) ResizePage(page, columns, rows, restoreHistory: false);
        tabStops.RemoveWhere(stop => stop >= columns);
        AddDefaultTabs(Columns, columns);
        Columns = columns;
        Rows = rows;
    }

    private void ResizePage(Page buffer, int width, int height, bool restoreHistory)
    {
        // Prefer removing empty space below the cursor. Scroll only enough to keep it visible.
        int removed = Math.Max(0, buffer.Y + 1 - height);
        int restored = restoreHistory ? Math.Clamp(height - Rows, 0, history.Count) : 0;
        if (buffer == primary)
            for (int i = 0; i < removed; i++)
                Archive(buffer.Lines[i]);

        var lines = new Cell[height][];
        primaryTop -= restored;
        for (int i = 0; i < restored; i++)
        {
            history.Remove(primaryTop + i, out var old);
            lines[i] = FitLine(old.Original, width);
        }
        int shift = restored - removed;
        for (int i = restored; i < height; i++)
        {
            int oldRow = i - shift;
            lines[i] = oldRow < Rows ? FitLine(buffer.Lines[oldRow], width) : NewLine(width);
        }
        buffer.Lines = lines;
        buffer.Y += shift;
        buffer.Top = 0;
        buffer.Bottom = height - 1;
        if (width != Columns)
        {
            buffer.X = Math.Min(width - 1, buffer.X + (buffer.PendingWrap ? 1 : 0));
            buffer.PendingWrap = false;
        }
        buffer.Saved = buffer.Saved with
        {
            X = Math.Min(width - 1, buffer.Saved.X),
            Y = Math.Clamp(buffer.Saved.Y + shift, 0, height - 1)
        };
    }

    private void Archive(Cell[] line)
    {
        if (historyLimit > 0)
        {
            if (history.Count == historyLimit)
                history.Remove(primaryTop - historyLimit);
            history.Add(primaryTop, (line, line));
        }
        primaryTop++;
    }

    private void Scroll(int top, int bottom, int count, bool up, bool allowHistory)
    {
        count = Math.Min(count, bottom - top + 1);
        int kept = bottom - top + 1 - count;
        bool archive = up && allowHistory && !AlternateScreen && top == 0 && bottom == Rows - 1;
        if (archive)
            for (int i = 0; i < count; i++)
                Archive(page.Lines[i]);

        var lines = page.Lines;
        Array.Copy(lines, up ? top + count : top, lines, up ? top : top + count, kept);
        int firstBlank = up ? bottom - count + 1 : top;
        for (int i = firstBlank; i < firstBlank + count; i++)
        {
            lines[i] = new Cell[Columns];
            Array.Fill(lines[i], EraseCell);
        }
    }

    private void Index(bool reverse = false)
    {
        page.PendingWrap = false;
        if (page.Y == (reverse ? page.Top : page.Bottom))
            Scroll(page.Top, page.Bottom, 1, !reverse, allowHistory: true);
        else
            page.Y = Math.Clamp(page.Y + (reverse ? -1 : 1), 0, Rows - 1);
    }

    private void MoveTo(int x, int y)
    {
        page.X = Math.Clamp(x, 0, Columns - 1);
        page.Y = page.Origin ? Math.Clamp(y, page.Top, page.Bottom) : Math.Clamp(y, 0, Rows - 1);
        page.PendingWrap = false;
    }

    private int OriginRow => page.Origin ? page.Top : 0;

    private void MoveRows(int delta, bool carriageReturn = false)
    {
        int y = page.Y + delta;
        if (page.Y >= page.Top && page.Y <= page.Bottom)
            y = Math.Clamp(y, page.Top, page.Bottom);
        MoveTo(carriageReturn ? 0 : page.X, y);
    }

    private void SaveCursor() =>
        page.Saved = new(page.X, page.Y, page.Pen, page.Origin, page.Wrap);

    private void RestoreCursor()
    {
        var saved = page.Saved;
        page.Pen = saved.Pen;
        page.Origin = saved.Origin;
        page.Wrap = saved.Wrap;
        MoveTo(saved.X, saved.Y);
    }

    private void AddDefaultTabs(int from, int to)
    {
        for (int x = Math.Max(8, (from + 7) / 8 * 8); x < to; x += 8)
            tabStops.Add(x);
    }

    private void Tab(int count, int direction = 1)
    {
        page.PendingWrap = false;
        int end = direction == 1 ? Columns - 1 : 0;
        while (count > 0 && page.X != end)
        {
            page.X += direction;
            if (tabStops.Contains(page.X)) count--;
        }
    }

    private void Reset()
    {
        page = primary = new Page(Columns, Rows);
        history.Clear();
        primaryTop = 0;
        tabStops.Clear();
        AddDefaultTabs(0, Columns);
        ApplicationCursorKeys = BracketedPaste = false;
        CursorVisible = true;
        graphics0 = graphics1 = shiftOut = false;
        EraseDisplay?.Invoke(3);
    }
}
