using System.Text;
using UI.Controls;
using UI.Structures;

namespace T80.Vi;

// A leaf in the layout tree. Both the caret and the first visible line
// track edits in document coordinates, including edits from another pane.
internal sealed partial class ViPane : BoxHorizontal, IDisposable
{
    internal Document Document { get; private set; }
    internal Rectangle Bounds { get; private set; }
    internal int Rows { get; private set; } = 24;
    internal int WholeColumns => columns;
    internal int Top => Document.Text.LineAt(top);
    private ViSyntax syntax;
    private int caret, top, left, columns = 80;
    // Keep the requested anchor separate from the first row actually
    // visible. Rounding it on each resize would slowly drift up the file.
    private int? manualTop;

    internal int Caret
    {
        get => caret;
        set
        {
            caret = Math.Clamp(value, 0, Document.Text.Length);
            Reveal();
        }
    }

    internal ViPane(Document document)
    {
        ExpandBoth = true;
        HorizontalScrollbar.Mode = VerticalScrollbar.Mode = ScrollbarMode.Hidden;
        Document = document;
        syntax = ViSyntax.For(document);
        document.Changed += Changed;
    }

    internal ViPane Copy() => new(Document)
    {
        caret = caret, top = top, left = left, wrap = wrap, manualTop = manualTop,
        columns = columns, Rows = Rows, inserting = inserting, widest = widest
    };

    internal void SetDocument(Document document)
    {
        if (document == Document) return;
        page = null;
        ReleaseSurface();
        Document.Changed -= Changed;
        Document = document;
        syntax = ViSyntax.For(document);
        document.Changed += Changed;
        layout.Clear();
        displayedExtra = -1;
        Caret = top = left = widest = 0;
    }

    private void Changed(int start, int removed, int inserted)
    {
        aligned = false;
        scrolledPage = default;
        displayedExtra = -1;
        widest = 0;
        caret = Document.Track(caret, start, removed, inserted);
        top = Document.Track(top, start, removed, inserted);
        if (manualTop is int anchor) manualTop = Document.Track(anchor, start, removed, inserted);
    }

    internal int Match(int at) => syntax.Match(at);
    internal int Mate(int at) => syntax.Match(at, false);

    internal static void DrawInsertCaret(VgaSurface font, int x, int y, int ink = VgaSurface.White) =>
        font.Fill(new Rectangle(x, y, 2 * font.Scale, font.CellHeight), ink);

    internal void Draw(VgaSurface font, bool active, bool cursor, bool insert,
        int selectionStart, int selectionEnd, MdVisual? reading = null)
    {
        int w = font.CellWidth, h = font.CellHeight;
        if (Bounds.Width < w || Bounds.Height < h) return;
        if (Markdown && DrawPage(font, active && cursor, active ? selectionStart : -1, active ? selectionEnd : -1,
            active ? reading : null)) return;
        inserting = active && insert;
        int extra = displayedExtra = ExtraLine(inserting);
        Row first = At(manualTop ?? top, extra);
        if (manualTop == null)
        {
            Row target = At(caret, extra);
            if (target.Before(first)) first = target;
            else if (first.Before(target))
            {
                var earliest = Shift(target, 1 - Rows, extra);
                if (first.Before(earliest)) first = earliest;
            }
            if (!wrap)
            {
                int x = Column;
                left = Math.Clamp(left, x - columns + 1, x);
            }
        }
        SetTop(first, extra);
        if (left > 0 && (manualTop == null || Document.Text.Lines <= Rows)) left = Math.Min(left, MaxLeft());
        first = At(top, extra);
        Row last = Shift(first, Rows - 1, extra);
        var text = Document.Text;
        int line = text.LineAt(caret);
        // Highlight visible delimiters only. Explicit % can travel farther.
        int markAt = caret, mate = -1;
        if (active && line >= first.Line && line <= last.Line)
        {
            mate = syntax.Match(caret, false, first.Line, last.Line + 1);
            if (mate < 0 && insert && caret > text.Start(line))
                mate = syntax.Match(--markAt, false, first.Line, last.Line + 1);
        }

        int y = Bounds.Y;
        for (int row = first.Line; row <= last.Line; row++)
        {
            var info = syntax.Get(row);
            var map = Map(row);
            string s = info.Text;
            int start = text.Start(row), comment = 0;
            int end = row == last.Line ? last.Part + 1 : map.Count + (row == extra ? 1 : 0);
            for (int part = row == first.Line ? first.Part : 0; part < end; part++, y += h)
            {
                if (part == map.Count)
                {
                    if (cursor) DrawInsertCaret(font, Bounds.X, y);
                    continue;
                }

                var segment = map[part];
                int origin = segment.Column + left;
                int i = left == 0 ? segment.Start : map.IndexAt(origin);
                int col = map.ColumnAt(i);
                // Only the final segment can display the end-of-line cell.
                int stop = segment.End + (part + 1 == map.Count ? 1 : 0);
                while (i < stop && col < origin + columns)
                {
                    int at = start + i;
                    int length = i < s.Length && char.IsSurrogatePair(s, i) ? 2 : 1;
                    char c = i == s.Length ? ' ' : s[i];
                    int next = c == '\t' ? (col | 7) + 1 : col + 1;
                    bool selected = active && at < selectionEnd && at + length > selectionStart;
                    bool here = active && cursor && at <= caret && caret < at + length;
                    bool paired = mate >= 0 && (at == mate || at == markAt);
                    while (comment < info.Comments.Length && info.Comments[comment].End <= i) comment++;
                    bool dim = comment < info.Comments.Length && i >= info.Comments[comment].Start;
                    var glyph = !char.IsControl(c) && i < s.Length && Rune.TryGetRuneAt(s, i, out var rune)
                        ? rune : new Rune(' ');
                    for (int k = Math.Max(origin, col); k < Math.Min(next, origin + columns); k++)
                    {
                        int x = Bounds.X + (k - origin) * w;
                        bool mark = here && k == col;
                        font.Write(glyph, x, y, selected || (mark && !insert), dim ? VgaSurface.Dim : VgaSurface.White, paired);
                        if (mark && insert)
                            DrawInsertCaret(font, x, y, selected ? VgaSurface.Black : VgaSurface.White);
                    }
                    col = next;
                    i += length;
                }
            }
        }
    }

    public void Dispose()
    {
        ReleaseSurface();
        Document.Changed -= Changed;
    }
}
