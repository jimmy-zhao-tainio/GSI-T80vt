using T80.Screen;
using T80.Terminal;
using T80.Views;

namespace T80.Layout;

internal readonly record struct VisibleLine(long Index, int Y);
internal readonly record struct Position(long Line, int Column) : IComparable<Position>
{
    public int CompareTo(Position other) => Line != other.Line
        ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
}

internal sealed partial class Transcript(TerminalScreen screen) : IDisposable
{
    private readonly List<Gallery> galleries = [];
    private readonly List<VisibleLine> lines = [];
    private readonly List<Placement> placements = [];
    private readonly SortedDictionary<long, ListingEntry> links = [];
    private long? pinned;
    private bool followCaret;
    private long start, end, minimum;
    private int row;
    private Rectangle viewport;

    internal IReadOnlyList<VisibleLine> Lines => lines;
    internal IReadOnlyList<Placement> Placements => placements;
    internal bool Following => pinned == null;
    internal bool Suspended => screen.AlternateScreen;
    internal bool Contains(Tile tile) => galleries.Any(g => g.Tiles.Contains(tile));
    internal Tile? Focus { get; private set; }
    internal bool Inspecting { get; private set; }
    internal Rectangle ScrollThumb { get; private set; }
    internal long ScrollRange => end - minimum;

    // The shell sent typed entries for these exact rows. Never turn arbitrary
    // output into a path, even if it looks exactly like a file listing.
    internal void AttachLinks(ListingEntry[] entries)
    {
        if (screen.AlternateScreen) return;
        while (links.Count > 0 && links.First().Key < screen.FirstLine)
            links.Remove(links.First().Key);
        long startLine = screen.TopLine + screen.CursorY - entries.Length;
        for (int i = 0; i < entries.Length; i++)
        {
            long line = startLine + i;
            if (line >= screen.FirstLine && LabelWidth(line, entries[i]) > 0)
                links[line] = entries[i];
        }
    }

    private int LabelWidth(long line, ListingEntry entry)
    {
        var cells = screen.GetLine(line);
        int column = 0;
        ReadOnlySpan<char> remaining = entry.Label;
        while (!remaining.IsEmpty && column < cells.Length)
        {
            string value = cells[column++].Text;
            if (value.Length == 0) value = " ";
            if (!remaining.StartsWith(value, StringComparison.Ordinal)) return 0;
            remaining = remaining[value.Length..];
        }
        return remaining.IsEmpty ? column : 0;
    }

    internal ListingEntry? LinkAt(Point point)
    {
        if (screen.AlternateScreen || !viewport.Contains(point) || CellAt(point) is not { } target ||
            !links.TryGetValue(target.Line, out var entry)) return null;
        return target.Column < LabelWidth(target.Line, entry) ? entry : null;
    }

    internal Gallery Insert(ViewRequest request)
    {
        long before = screen.TopLine + screen.CursorY;
        return Insert(new Gallery(before, request.Paths), request.Inspect);
    }

    internal void InsertWeather(Weather.WeatherView weather)
    {
        var gallery = Insert(new Gallery(screen.TopLine + screen.CursorY, weather), false);
        Select(gallery.Tiles[0]);
    }

    internal bool FocusWeather(Weather.WeatherView view)
    {
        if (Focus?.Weather == view) return true;
        var tile = galleries.SelectMany(g => g.Tiles).FirstOrDefault(t => t.Weather == view);
        if (tile == null) return false;
        Select(tile, inspect: true);
        return true;
    }

    internal Tile InsertResult(Lisp.Result result)
    {
        long before = screen.TopLine + screen.CursorY;
        if (result.RunKey is { } key)
        {
            // F6 keeps the original instrument selected behind the editor.
            // Replace it at its existing text boundary, even after a resize.
            int index = galleries.FindLastIndex(g => g.Tiles.Length == 1 && g.Tiles[0].Result?.RunKey == key &&
                (g.Tiles[0] == Focus || g.BeforeLine == before));
            if (index >= 0)
            {
                var previous = galleries[index];
                var replacement = new Gallery(previous.BeforeLine, result);
                galleries[index] = replacement;
                previous.Dispose();
                Select(replacement.Tiles[0], inspect: true);
                return replacement.Tiles[0];
            }
        }
        return Insert(new Gallery(before, result), result.Active).Tiles[0];
    }

    private Gallery Insert(Gallery gallery, bool inspect)
    {
        beforeResize = null;
        int index = galleries.FindLastIndex(item => item.BeforeLine <= gallery.BeforeLine);
        galleries.Insert(index + 1, gallery);
        while (galleries.Sum(item => item.Tiles.Length) > 32)
            Remove(galleries[0] == gallery ? galleries[1] : galleries[0]);
        Select(inspect ? gallery.Tiles[0] : null, inspect);
        followCaret = false;
        Follow();
        return gallery;
    }

    private void Remove(Gallery gallery)
    {
        if (Focus != null && gallery.Tiles.Contains(Focus)) Escape();
        galleries.Remove(gallery);
        gallery.Dispose();
    }

    internal void Follow() => pinned = null;

    internal void Scroll(int pixels)
    {
        if (screen.AlternateScreen || Inspecting) return;
        followCaret = false;
        long pos = Math.Clamp(start + pixels, minimum, end);
        pinned = pos == end ? null : pos;
    }

    internal void Seek(double fraction)
    {
        followCaret = false;
        double f = Math.Clamp(fraction, 0, 1);
        pinned = f >= 1 ? null : minimum + (long)(f * ScrollRange);
    }

    internal void Select(Tile? tile, bool inspect = false)
    {
        if (Focus != tile)
        {
            Focus?.Weather?.SetFocus(false);
            Focus = tile;
            tile?.Weather?.SetFocus(true);
        }
        Inspecting = inspect && tile != null;
    }

    internal void Press(Tile tile, MouseButtons button, int clicks)
    {
        bool twice = button == MouseButtons.Left && clicks >= 2;
        Select(tile, Inspecting || (twice && !tile.IsImage));
        tile.BeginPress(twice);
    }

    internal void Escape() => Select(null);

    internal void ReturnToCaret()
    {
        Escape();
        Follow();
        followCaret = true;
    }

    internal bool TryLeaveViewer(Keys key)
    {
        if (Focus == null || key is not (Keys.Escape or Keys.Q)) return false;
        ReturnToCaret();
        return true;
    }

    internal void Cycle(int direction)
    {
        if (Focus == null) return;
        var tiles = galleries.First(g => g.Tiles.Contains(Focus)).Tiles;
        Focus = tiles[(Array.IndexOf(tiles, Focus) + direction + tiles.Length) % tiles.Length];
    }

    internal void Arrange(Rectangle area, int scale, int inputRows = 1)
    {
        viewport = area;
        row = scale * 16;
        lines.Clear();
        placements.Clear();
        ScrollThumb = Rectangle.Empty;
        if (screen.AlternateScreen)
        {
            Escape();
            for (int i = 0; i < screen.Rows; i++) lines.Add(new(i, area.Y + i * row));
            return;
        }
        while (galleries.Count > 0 && galleries[0].BeforeLine < screen.FirstLine)
            Remove(galleries[0]);
        while (galleries.Count > 0 && galleries[^1].BeforeLine >= screen.TopLine + screen.Rows)
            Remove(galleries[^1]);
        if (Inspecting && Focus != null)
        {
            placements.Add(new(Focus, area));
            return;
        }

        // Galleries occupy real pixels between lines without sending synthetic
        // newlines or changing the PTY's rectangular screen coordinates.
        long caret = screen.TopLine + screen.CursorY;
        long caretTop = caret * row;
        int extra = 0;
        foreach (var gallery in galleries)
        {
            gallery.Arrange(area.Width, area.Height, scale);
            extra += gallery.Height;
            if (gallery.BeforeLine <= caret) caretTop += gallery.Height;
        }
        minimum = screen.FirstLine * row;
        end = screen.TopLine * row;
        if (extra != 0)
        {
            long last = screen.TopLine + screen.Rows - 1;
            while (last > caret && IsBlank(screen.GetLine(last))) last--;
            end = Math.Max(end, (last + 1) * row + extra - area.Height);
        }
        // A multiline Lisp prompt borrows the shell's cursor row. Reserve
        // its extra height without resizing or feeding text into ConPTY.
        if (inputRows > 1) end = Math.Max(end, caretTop + inputRows * row - area.Height);
        start = Math.Clamp(pinned ?? end, minimum, end);
        // A shell may have moved back above a gallery and nonblank output.
        // Keep the entire input row visible without shortening the scroll range.
        if (followCaret) start = Math.Min(start, caretTop);
        long first = screen.FirstLine;
        long previous = 0;
        foreach (var gallery in galleries)
        {
            AddRange(first, gallery.BeforeLine, previous);
            long top = area.Y + gallery.BeforeLine * row + previous - start;
            if (top < area.Bottom && top + gallery.Height > area.Top)
            {
                foreach (var item in gallery.Children)
                {
                    var p = item.At(area.X, (int)top);
                    if (area.IntersectsWith(p.Body))
                        placements.Add(p);
                }
            }
            previous += gallery.Height;
            first = gallery.BeforeLine;
        }
        AddRange(first, screen.TopLine + screen.Rows, previous);
        if (Focus != null && !placements.Any(p => p.Tile == Focus)) Escape();
        if (ScrollRange > 0)
        {
            int thumb = Math.Max(row, (int)((long)area.Height * area.Height / (area.Height + ScrollRange)));
            int y = area.Y + (int)((area.Height - thumb) * (start - minimum) / ScrollRange);
            ScrollThumb = new Rectangle(area.Right + scale * 3, y, 3 * scale, thumb);
        }
    }

    private static bool IsBlank(Cell[] cells)
    {
        foreach (var c in cells)
            if (c.Text is not ("" or " ") || c.Background is > 0 and not 0x0C0C0C || c.Inverse) return false;
        return true;
    }

    private void AddRange(long first, long stop, long insertedHeight)
    {
        long line = Math.Max(first, (start - insertedHeight) / row);
        for (; line < stop; line++)
        {
            long y = viewport.Y + line * row + insertedHeight - start;
            if (y >= viewport.Bottom) break;
            if (y + row > viewport.Y) lines.Add(new(line, (int)y));
        }
    }

    internal Placement? Hit(Point point)
    {
        foreach (var item in placements)
            if (item.Body.Contains(point)) return item;
        return null;
    }

    internal Position? CellAt(Point point)
    {
        foreach (var line in lines)
            if (point.Y >= line.Y && point.Y < line.Y + row)
                return new Position(line.Index, Math.Clamp((point.X - viewport.X) / (row / 2), 0, screen.Columns - 1));
        return null;
    }

    // ED 2 erases only the primary display. Its absolute rows will be
    // reused immediately, so their attachments must go with the text.
    // Earlier galleries and listings still belong to scrollback.
    internal void ClearDisplay()
    {
        beforeResize = null;
        while (galleries.Count > 0 && galleries[^1].BeforeLine >= screen.TopLine)
            Remove(galleries[^1]);
        foreach (long line in links.Keys.Where(line => line >= screen.TopLine).ToArray())
            links.Remove(line);
    }

    internal void Clear()
    {
        beforeResize = null;
        links.Clear();
        foreach (var gallery in galleries) gallery.Dispose();
        galleries.Clear();
        Escape();
        followCaret = false;
        Follow();
    }
    public void Dispose() => Clear();
}
