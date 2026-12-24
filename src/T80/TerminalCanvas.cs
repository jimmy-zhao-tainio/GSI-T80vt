using System.Text;
using T80.Layout;
using T80.Screen;

namespace T80;

// This is the entire painting path for both the window and offscreen checks.
internal sealed class TerminalCanvas : IDisposable
{
    internal TerminalScreen Screen { get; }
    internal Transcript Transcript { get; }
    internal Rectangle Area { get; private set; }
    internal VgaSurface Font { get; private set; }
    internal Lisp.LispPrompt? Prompt { get; set; }
    private int inputRows = 1;
    internal Rectangle CaretBounds { get; private set; }
    internal Position? SelectionStart, SelectionEnd;
    internal bool Selected => SelectionStart.HasValue && SelectionEnd.HasValue && SelectionStart != SelectionEnd;

    public TerminalCanvas(Size size, int scale)
    {
        Font = new VgaSurface(size, scale);
        Area = Measure(size, scale);
        Screen = new TerminalScreen(Area.Width / Font.CellWidth, Area.Height / Font.CellHeight, vgaCells: true);
        Transcript = new Transcript(Screen);
        Screen.CursorShown += Transcript.FinishResize;
        Screen.EraseDisplay += mode =>
        {
            if (mode == 2) Transcript.ClearDisplay();
            else if (mode == 3) Transcript.Clear();
            else return;
            Deselect();
        };
        Reflow();
    }

    private static Rectangle Measure(Size size, int scale)
    {
        int w = 8 * scale, h = 16 * scale;
        int cols = Math.Max(1, (size.Width - 2 * w) / w);
        int rows = Math.Max(1, (size.Height - h) / h);
        return new Rectangle(w, h / 2, cols * w, rows * h);
    }

    internal void Resize(Size size, int scale)
    {
        if (size == Font.Size && Font.Scale == scale) return;
        Font.Dispose();
        Font = new VgaSurface(size, scale);
        Area = Measure(size, scale);
        // ConPTY repaints from its previous top row when the grid grows.
        // Restoring history here would overwrite it and move gallery anchors.
        if (Area.Width / Font.CellWidth != Screen.Columns) Transcript.StartResize();
        Screen.Resize(Area.Width / Font.CellWidth, Area.Height / Font.CellHeight, restoreHistory: false);
        Deselect();
        Reflow();
    }

    internal void Reflow()
    {
        inputRows = Prompt?.Measure(Screen.Columns, Screen.Rows) ?? 1;
        Transcript.Arrange(Area, Font.Scale, inputRows);
    }
    internal void Deselect() => SelectionStart = SelectionEnd = null;

    private (Position, Position) Range()
    {
        Position a = SelectionStart.GetValueOrDefault(), b = SelectionEnd.GetValueOrDefault();
        return a.CompareTo(b) < 0 ? (a, b) : (b, a);
    }

    internal string SelectedText()
    {
        if (!Selected) return "";
        var (a, b) = Range();
        var result = new StringBuilder();
        for (long i = Math.Max(a.Line, Screen.FirstLine); i <= b.Line && i < Screen.TopLine + Screen.Rows; i++)
        {
            if (i > Math.Max(a.Line, Screen.FirstLine)) result.AppendLine();
            var cells = Screen.GetLine(i);
            int x = a.Line == i ? a.Column : 0;
            int last = b.Line == i ? b.Column : Screen.Columns - 1;
            if (x > 0 && cells[x].Continuation) x--;
            while (last >= x && cells[last].Text is " " or "" && !cells[last].Continuation) last--;
            for (; x <= last; x++)
                if (!cells[x].Continuation) result.Append(cells[x].Text is "" ? " " : cells[x].Text);
        }
        return result.ToString();
    }

    internal void DrawEditor(bool cursor, Lisp.EditorView? editor, Vi.ViDesk? vi)
    {
        Font.Clear();
        if (editor != null) editor.Draw(Font, Area, cursor);
        else vi!.Draw(Font, Area, cursor);
    }

    internal void Paint(Graphics g, bool cursor, Lisp.EditorView? editor = null, Vi.ViDesk? vi = null)
    {
        var before = g.Save();
        if (editor != null || vi != null)
        {
            DrawEditor(cursor, editor, vi);
            Font.Present(g);
            g.Restore(before);
            return;
        }
        Font.Clear();
        var (a, b) = Range();
        bool selected = Selected;
        CaretBounds = Rectangle.Empty;
        foreach (var line in Transcript.Lines)
        {
            var cells = Screen.GetLine(line.Index);
            for (int c = 0; c < cells.Length; c++)
            {
                bool marked = selected && (line.Index > a.Line || line.Index == a.Line && c >= a.Column)
                    && (line.Index < b.Line || line.Index == b.Line && c <= b.Column);
                Font.Write(cells[c], Area.X + c * Font.CellWidth, line.Y, marked);
            }
            if (line.Index == Screen.TopLine + Screen.CursorY)
                CaretBounds = new(Area.X + Screen.CursorX * Font.CellWidth,
                    line.Y + Font.CellHeight - 2 * Font.Scale, Font.CellWidth, 2 * Font.Scale);
        }

        if (Prompt is { Active: true } prompt && !Transcript.Suspended && !CaretBounds.IsEmpty)
        {
            var bounds = new Rectangle(Area.X, CaretBounds.Bottom - Font.CellHeight,
                Area.Width, inputRows * Font.CellHeight);
            prompt.Draw(Font, bounds, cursor && Transcript.Focus == null);
            CaretBounds = Rectangle.Empty;
        }
        foreach (var item in Transcript.Placements)
            item.Tile.DrawText(Font, item.Body);

        g.Clear(Color.Black);
        g.SetClip(Area, System.Drawing.Drawing2D.CombineMode.Intersect);
        Font.Present(g);
        foreach (var p in Transcript.Placements)
            if (g.IsVisible(p.Body)) p.Tile.Draw(g, p.Body);
        if (Transcript.Focus != null && !Transcript.Inspecting)
        {
            foreach (var item in Transcript.Placements)
                if (item.Tile == Transcript.Focus)
                    g.ExcludeClip(item.Body);
            using var shade = new SolidBrush(Color.FromArgb(174, Color.Black));
            g.FillRectangle(shade, Area);
        }
        if (cursor && Screen.CursorVisible && Transcript.Focus == null && !CaretBounds.IsEmpty)
            g.FillRectangle(Brushes.White, CaretBounds);
        g.Restore(before);
        if (!Transcript.ScrollThumb.IsEmpty) g.FillRectangle(Brushes.Gray, Transcript.ScrollThumb);
    }

    // When just one visible instrument or zoomed image changes, keep the
    // surrounding VGA cells, other galleries and selection intact.
    internal bool RepaintAnimation(Graphics g, Rectangle damage)
    {
        foreach (var p in Transcript.Placements)
        {
            if (damage != Rectangle.Intersect(Area, p.Body)) continue;
            if (Transcript.Focus != null && p.Tile != Transcript.Focus) return false;
            bool scope = p.Tile.Result?.Animating == true || p.Tile.Weather?.Animating == true || p.Tile.Live is Acoustics.MistDisplay { Animating: true };
            if (!scope && !(p.Tile.IsImage && p.Tile == Transcript.Focus)) return false;
            var before = g.Save();
            g.SetClip(damage, System.Drawing.Drawing2D.CombineMode.Intersect);
            if (scope)
            {
                p.Tile.DrawText(Font, p.Body);
                Font.Present(g);
            }
            else p.Tile.Draw(g, p.Body);
            g.Restore(before);
            return true;
        }
        return false;
    }

    // The timer invalidates only the underline. Leave the transcript and any
    // expensive 3D surfaces alone until the document or input actually changes.
    internal void RepaintCaret(Graphics g, bool visible)
    {
        var old = g.Save();
        g.SetClip(Area, System.Drawing.Drawing2D.CombineMode.Intersect);
        if (visible && Screen.CursorVisible) g.FillRectangle(Brushes.White, CaretBounds);
        else Font.Present(g);
        g.Restore(old);
    }

    public void Dispose()
    {
        Prompt?.Dispose();
        Transcript.Dispose();
        Font.Dispose();
    }
}
