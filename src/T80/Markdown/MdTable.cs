using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace T80;

internal static class MdTable
{
    private const MdStyle Border = MdStyle.Dim | MdStyle.Decoration;
    private sealed record Row(int Source, bool Header, List<MdCell>[] Fields);

    internal static IEnumerable<MdRow> Layout(Table table, int width, string? source = null)
    {
        if (width <= 0 || table.Count == 0) yield break;
        // A pipe row can have more fields than alignment declarations.
        int count = table.Max(block => ((TableRow)block).Count);
        if (count == 0) yield break;
        if ((long)count * table.Count > 1_048_576)
            throw new InvalidDataException("Markdown table too large.");
        var natural = new int[count];
        var word = new int[count];
        var rows = new List<Row>(table.Count);
        int position = table.Span.Start;
        foreach (TableRow row in table)
        {
            var fields = new List<MdCell>[count];
            for (int i = 0; i < count; i++)
            {
                var cell = i < row.Count ? (TableCell)row[i] : null;
                var leaf = cell is { Count: > 0 } ? cell[0] as LeafBlock : null;
                fields[i] = MdInline.Read(leaf?.Inline, row.IsHeader ? MdStyle.Strong : MdStyle.None, source);
                int line = 0, run = 0;
                foreach (var cellGlyph in fields[i])
                {
                    int c = cellGlyph.Glyph.Value;
                    line = c == '\n' ? 0 : line + 1;
                    run = c is ' ' or '\n' ? 0 : run + 1;
                    natural[i] = Math.Max(natural[i], line);
                    word[i] = Math.Max(word[i], run);
                }
                natural[i] = Math.Max(natural[i], 1);
            }
            // Markdig uses an empty span at offset zero for missing fields.
            if (row.Span.End >= row.Span.Start) position = row.Span.Start;
            foreach (var field in fields)
                if (field.Count > 0) { position = field[0].Source; break; }
            rows.Add(new Row(position, row.IsHeader, fields));
        }

        // Take out the rules first. Drop padding before resorting to a
        // vertical layout, which groups the fields of each record together.
        int budget = width - count - 1;
        int minimum = natural.Sum(n => Math.Min(3, n));
        bool frame = width >= 5;
        bool stacked = !frame || budget < minimum;
        // A short word is worth more than a margin. A long unbroken URL
        // should not strip the padding from an otherwise comfortable table.
        int padded = 2 * count;
        for (int i = 0; i < count; i++)
            padded += Math.Min(natural[i], Math.Clamp(word[i], 3, 12));
        int pad = stacked ? (width >= 8 ? 1 : 0) : (budget >= padded ? 1 : 0);
        int[] widths = stacked
            ? [width - (frame ? 2 : 0) - 2 * pad]
            : Fit(natural, budget - count * 2 * pad);

        position = rows[0].Source;
        if (frame) yield return Rule(widths, pad, position, "┌┬┐");
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            position = row.Source;
            bool separate = stacked || row.Header;
            for (int start = 0; start < count; start += widths.Length)
            {
                int height = 0;
                foreach (var line in Wrap(row.Fields, start, widths))
                {
                    if (++height > 1) separate = true;
                    foreach (var text in line)
                        if (text.Length != 0) { position = text[0].Source; break; }
                    var cells = new List<MdCell>();
                    if (frame) cells.Add(new MdCell('│', position, Border));
                    for (int i = 0; i < widths.Length; i++)
                    {
                        var align = table.ColumnDefinitions?.ElementAtOrDefault(start + i)?.Alignment;
                        AddField(cells, line[i], widths[i], align, pad, frame, position);
                    }
                    yield return new MdRow(position, cells.ToArray());
                }
            }

            if (separate && r + 1 < rows.Count)
                yield return frame ? Rule(widths, pad, position, "├┼┤") :
                    new MdRow(position, Enumerable.Repeat(new MdCell('─', position, Border), width).ToArray());
        }
        if (frame) yield return Rule(widths, pad, position, "└┴┘");
    }

    // Give each small column its natural width, then share the remaining
    // budget among the longer columns. Never stretch a short table to fit.
    private static int[] Fit(int[] natural, int budget)
    {
        var widths = new int[natural.Length];
        int remaining = widths.Length;
        foreach (int i in Enumerable.Range(0, widths.Length).OrderBy(i => natural[i]))
        {
            widths[i] = Math.Min(natural[i], budget / remaining--);
            budget -= widths[i];
        }
        return widths;
    }

    // Advance the columns together. A single huge cell in a narrow split
    // should not allocate every continuation before the page limit applies.
    private static IEnumerable<MdCell[][]> Wrap(List<MdCell>[] fields, int start, int[] widths)
    {
        var columns = widths.Select((w, i) => MdFlow.Wrap(fields[start + i], w).GetEnumerator()).ToArray();
        try
        {
            while (true)
            {
                var line = new MdCell[columns.Length][];
                bool any = false;
                for (int i = 0; i < columns.Length; i++)
                {
                    if (columns[i].MoveNext()) { line[i] = columns[i].Current; any = true; }
                    else line[i] = [];
                }
                if (!any) yield break;
                yield return line;
            }
        }
        finally { foreach (var c in columns) c.Dispose(); }
    }

    private static void AddField(List<MdCell> cells, MdCell[] text, int width, TableColumnAlign? align,
        int pad, bool frame, int position)
    {
        int first = text.Length > 0 ? text[0].Source : position;
        int last = text.Length > 0 ? text[^1].Source : position;
        int gap = width - text.Length;
        int left = align switch
        {
            TableColumnAlign.Center => gap / 2,
            TableColumnAlign.Right => gap,
            _ => 0
        };
        for (int x = 0; x < pad + left; x++) cells.Add(new MdCell(' ', first, MdStyle.Decoration));
        cells.AddRange(text);
        for (int x = left; x < pad + gap; x++) cells.Add(new MdCell(' ', last, MdStyle.Decoration));
        if (frame) cells.Add(new MdCell('│', last, Border));
    }

    private static MdRow Rule(int[] widths, int pad, int source, string joints)
    {
        var cells = new List<MdCell> { new(joints[0], source, Border) };
        for (int i = 0; i < widths.Length; i++)
        {
            for (int x = 0; x < widths[i] + 2 * pad; x++) cells.Add(new MdCell('─', source, Border));
            cells.Add(new MdCell(joints[i + 1 == widths.Length ? 2 : 1], source, Border));
        }
        return new MdRow(source, cells.ToArray());
    }
}
