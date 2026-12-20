using System.Text;

namespace T80;

[Flags]
internal enum MdStyle : ushort
{
    None = 0, Dim = 1, Strong = 2, Emphasis = 4, Code = 8, Link = 16, Strike = 32, Inverse = 64, Task = 128,
    Decoration = 256, Literal = 512
}

// Every displayed glyph points back to its source. Synthetic rules and
// margins belong to the block they introduce. No markup touches the rope.
internal readonly record struct MdCell(Rune Glyph, int Source, MdStyle Style = MdStyle.None, string? Link = null)
{
    internal MdCell(char glyph, int source, MdStyle style = MdStyle.None, string? link = null)
        : this(new Rune(glyph), source, style, link) { }
}

// The separator belongs to the rendered text. A wrapped word has none,
// whereas a line broken at a space still needs that space when copied.
internal sealed record MdRow(int Source, MdCell[] Cells, string Before = "\n");

internal static class MdFlow
{
    // Prose and table cells break at spaces. A very long word always
    // makes progress, including when a split is one cell wide.
    internal static IEnumerable<MdCell[]> Wrap(IReadOnlyList<MdCell> cells, int width) =>
        Lines(cells, width).Select(line => line.Cells);

    internal static IEnumerable<(MdCell[] Cells, string Before)> Lines(IReadOnlyList<MdCell> cells, int width)
    {
        string before = "\n";
        width = Math.Max(1, width);
        int start = 0;
        do
        {
            int stop = start, gap = -1;
            while (stop < cells.Count && stop - start < width && cells[stop].Glyph.Value != '\n')
            {
                if (cells[stop].Glyph.Value == ' ' && (cells[stop].Style & MdStyle.Task) == 0) gap = stop;
                stop++;
            }
            if (stop < cells.Count && cells[stop].Glyph.Value is not (' ' or '\n') && gap > start)
                stop = gap;
            int end = stop;
            while (end > start && cells[end - 1].Glyph.Value == ' ') end--;
            var row = new MdCell[end - start];
            for (int i = 0; i < row.Length; i++) row[i] = cells[start + i];
            yield return (row, before);
            start = stop;
            while (start < cells.Count && cells[start].Glyph.Value == ' ') start++;
            before = start > end ? " " : "";
            if (start < cells.Count && cells[start].Glyph.Value == '\n') { start++; before = "\n"; }
        } while (start < cells.Count);
    }
}
