using System.Text;
using T80.Screen;

namespace T80.Layout;

internal sealed partial class Transcript
{
    // ConPTY rewraps the command text itself when the width changes. An
    // attachment lies at a boundary in that text, not at a fixed screen Y.
    private sealed record Grid(long Top, string Text, int[] Boundaries)
    {
        internal static Grid Read(TerminalScreen screen)
        {
            var cells = new StringBuilder();
            int[] offsets = new int[screen.Rows + 1];
            for (int i = 0; i < screen.Rows; i++)
            {
                // A wrap can turn padding into explicit spaces or vice versa.
                foreach (var cell in screen.GetLine(screen.TopLine + i))
                    if (cell.Text is not ("" or " ")) cells.Append(cell.Text);
                offsets[i + 1] = cells.Length;
            }
            return new Grid(screen.TopLine, cells.ToString(), offsets);
        }

        internal int RowAt(int offset)
        {
            int row = Array.BinarySearch(Boundaries, offset);
            if (row < 0) return -1;
            while (row > 0 && Boundaries[row - 1] == offset) row--;
            return row;
        }
    }

    private Grid? beforeResize;

    internal void StartResize()
    {
        // Several WM_SIZE messages can precede one redraw. Keep the intact
        // text from before the first local clipping of the grid.
        if (!Suspended && galleries.Count != 0 && galleries[^1].BeforeLine > screen.TopLine)
            beforeResize ??= Grid.Read(screen);
    }

    // ConPTY hides the cursor, redraws the page (possibly across several
    // reads) and restores the cursor. Ordinary cursor motion is irrelevant.
    internal void FinishResize()
    {
        if (beforeResize is not { } old) return;
        beforeResize = null;
        var current = Grid.Read(screen);
        if (current.Text.Length == 0 || !old.Text.EndsWith(current.Text, StringComparison.Ordinal)) return;
        int skipped = old.Text.Length - current.Text.Length;
        var moves = new List<(Gallery Gallery, long Line)>();
        foreach (var gallery in galleries)
        {
            if (gallery.BeforeLine <= current.Top) continue;
            int row = (int)(gallery.BeforeLine - old.Top);
            if (row < 0 || row >= old.Boundaries.Length) return;
            int offset = old.Boundaries[row];
            int target = current.RowAt(Math.Max(0, offset - skipped));
            // Never guess a boundary inside a different command. Repeated
            // identical commands retain distinct offsets, and successive
            // results at one boundary retain insertion order.
            if (target < 0) return;
            if (offset >= skipped) target += row - old.RowAt(offset);
            if (target >= screen.Rows || current.Boundaries[target] != Math.Max(0, offset - skipped)) return;
            moves.Add((gallery, current.Top + target));
        }
        foreach (var (gallery, line) in moves) gallery.BeforeLine = line;
    }
}
