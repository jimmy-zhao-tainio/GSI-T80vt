using System.Globalization;
using System.Text;

namespace T80.Screen;

public sealed partial class TerminalScreen
{
    private static readonly string[] Ascii = Enumerable.Range(0, 128).Select(c => ((char)c).ToString()).ToArray();
    private const string LineDrawing = "◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";
    private bool graphics0, graphics1, shiftOut;
    private Rune lastRune;
    private Cell EraseCell => new("", page.Pen.Foreground, page.Pen.Background);

    private void Print(Rune rune)
    {
        if (rune.IsAscii && rune.Value >= 96 && (shiftOut ? graphics1 : graphics0))
            rune = new Rune(LineDrawing[rune.Value - 96]);
        // VGA assigns one column to each printable scalar. Keep the original text
        // for selection and let the display map it to an eight-bit glyph.
        if (!vgaCells && !rune.IsAscii && AppendToPrevious(rune)) return;
        lastRune = rune;

        int width = !vgaCells && Columns > 1 && IsWide(rune.Value) ? 2 : 1;
        if (page.PendingWrap || page.X + width > Columns)
        {
            if (!page.Wrap) return;
            page.X = 0;
            Index();
        }

        if (page.Insert) EditCells(width, insert: true);
        var cells = page.Lines[page.Y];
        int x = page.X;
        SplitWideGlyph(cells, x);
        SplitWideGlyph(cells, x + width);
        cells[x] = page.Pen with { Text = rune.IsAscii ? Ascii[rune.Value] : rune.ToString() };
        if (width == 2)
            cells[x + 1] = page.Pen with { Continuation = true };

        page.PendingWrap = page.Wrap && x + width == Columns;
        page.X = Math.Min(x + width, Columns - 1);
    }

    private bool AppendToPrevious(Rune rune)
    {
        int x = page.X - (page.PendingWrap ? 0 : 1);
        var cells = page.Lines[page.Y];
        if (x >= 0 && cells[x].Continuation) x--;
        string previous = x < 0 ? "" : cells[x].Text;
        bool combining = Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format
            || rune.Value is >= 0x1F3FB and <= 0x1F3FF;
        bool flag = rune.Value is >= 0x1F1E6 and <= 0x1F1FF && previous.Length == 2
            && Rune.TryGetRuneAt(previous, 0, out var initial) && initial.Value is >= 0x1F1E6 and <= 0x1F1FF;
        if (!combining && !flag && !previous.EndsWith('\u200D')) return false;
        if (previous.Length is > 0 and < 128)
            cells[x] = cells[x] with { Text = previous + rune.ToString() };
        return true;
    }

    // Treat ambiguous-width characters as narrow. East Asian full-width characters
    // and common emoji occupy a leading cell and a continuation column.
    private static bool IsWide(int c) => c is
        >= 0x1100 and <= 0x115F or 0x2329 or 0x232A or
        >= 0x2E80 and <= 0xA4CF and not 0x303F or >= 0xAC00 and <= 0xD7A3 or
        >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE19 or >= 0xFE30 and <= 0xFE6F or
        >= 0xFF01 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or
        >= 0x1F1E6 and <= 0x1F1FF or >= 0x1F300 and <= 0x1FAFF or
        >= 0x20000 and <= 0x3FFFD;

    // Any edit crossing a two-column glyph must clear both halves first.
    private void SplitWideGlyph(Cell[] cells, int boundary)
    {
        if (boundary > 0 && boundary < Columns && cells[boundary].Continuation)
            cells[boundary - 1] = cells[boundary] = EraseCell;
    }

    private void EditCells(int count, bool insert)
    {
        page.PendingWrap = false;
        var cells = page.Lines[page.Y];
        int start = page.X;
        count = Math.Min(count, Columns - start);
        int kept = Columns - start - count;
        SplitWideGlyph(cells, start);
        SplitWideGlyph(cells, insert ? Columns - count : start + count);
        Array.Copy(cells, insert ? start : start + count, cells, insert ? start + count : start, kept);
        Array.Fill(cells, EraseCell, insert ? start : Columns - count, count);
    }

    private void Erase(int y, int start, int end)
    {
        var cells = page.Lines[y];
        SplitWideGlyph(cells, start);
        SplitWideGlyph(cells, end);
        Array.Fill(cells, EraseCell, start, end - start);
        page.PendingWrap = false;
    }

    private void EraseLine(int mode)
    {
        switch (mode)
        {
            case 0: Erase(page.Y, page.X, Columns); break;
            case 1: Erase(page.Y, 0, page.X + 1); break;
            case 2: Erase(page.Y, 0, Columns); break;
        }
    }

    private void ClearDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int i = page.Y + 1; i < Rows; i++) Erase(i, 0, Columns);
                break;
            case 1:
                EraseLine(1);
                for (int i = 0; i < page.Y; i++) Erase(i, 0, Columns);
                break;
            case 2:
                for (int i = 0; i < Rows; i++) Erase(i, 0, Columns);
                if (!AlternateScreen) EraseDisplay?.Invoke(2);
                break;
            case 3 when !AlternateScreen:
                history.Clear();
                EraseDisplay?.Invoke(3);
                break;
        }
    }
}
