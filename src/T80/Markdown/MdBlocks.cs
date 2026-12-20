using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using System.Text;

namespace T80;

internal sealed record MdFence(int Start, int End, string Code);
internal sealed record MdInsert(MdFence Fence, int Height) : MdRow(Fence.Start, [], "");

// Markdown is parsed as text only. No HTML renderer, reader macros, link
// navigation, file reads or remote image requests run during layout.
internal sealed class MdBlocks(string source, Func<MdFence, int>? liveRows = null)
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation().UsePipeTables().UseTaskLists().UseEmphasisExtras().DisableHtml().Build();

    private const MdStyle Rule = MdStyle.Dim | MdStyle.Decoration;
    private static MdCell[] Prefix(string value, int offset, MdStyle style = Rule) =>
        value.Select(c => new MdCell(c, offset, style)).ToArray();

    internal IEnumerable<MdRow> Layout(int width) =>
        Group(Markdown.Parse(source, Pipeline), width, spaced: true);

    // Both evaluation and layout use the same parsed, closed, top-level
    // block. Markdig removes the opening indent and excludes the markers.
    private static MdFence? ReadFence(FencedCodeBlock block)
    {
        if (block.Parent is not MarkdownDocument || block.ClosingFencedCharCount == 0 ||
            block.Info is not { } info) return null;
        if (!info.Equals("lisp", StringComparison.OrdinalIgnoreCase) &&
            !info.Equals("common-lisp", StringComparison.OrdinalIgnoreCase) &&
            !info.Equals("cl", StringComparison.OrdinalIgnoreCase)) return null;
        string code = block.Lines.ToString().Replace("\r\n", "\n").Replace('\r', '\n');
        return new(block.Span.Start, block.Span.End + 1, code);
    }

    internal static MdFence? FenceAt(string source, int offset)
    {
        foreach (var block in Markdown.Parse(source, Pipeline))
            if (block is FencedCodeBlock fence && offset >= fence.Span.Start && offset <= fence.Span.End)
                return ReadFence(fence);
        return null;
    }

    private IEnumerable<MdRow> Group(ContainerBlock group, int width, bool spaced)
    {
        bool previous = false;
        foreach (var block in group)
        {
            bool first = true;
            foreach (var row in BlockRows(block, width))
            {
                if (first && previous && spaced) yield return new(Math.Max(0, row.Source - 1), []);
                first = false;
                previous = true;
                yield return row;
            }
        }
    }

    private IEnumerable<MdRow> BlockRows(Block block, int width)
    {
        switch (block)
        {
            case Table table:
                return MdTable.Layout(table, width, source);
            case ThematicBreakBlock rule:
                return [new(rule.Span.Start, Prefix(new string('─', width), rule.Span.Start))];
            case QuoteBlock quote:
                return Indent(quote, width, "│ ", "│ ", true);
            case ListBlock list:
                return ListRows(list, width);
            case FencedCodeBlock { Info: "t80-bars" } bars:
                return MdBars.Layout(bars, width) ?? Code(bars, width);
            case FencedCodeBlock fenced when liveRows != null && ReadFence(fenced) is { } fence:
                int height = liveRows(fence);
                return height > 0 ? [new MdInsert(fence, height)] : Code(fenced, width);
            case CodeBlock code:
                return Code(code, width);
            case HeadingBlock heading:
                return Prose(heading, width, heading.Level);
            case LeafBlock { Inline: not null } leaf:
                return Prose(leaf, width, 0);
            case ContainerBlock children:
                return Group(children, width, true);
            default:
                return [];
        }
    }

    private IEnumerable<MdRow> ListRows(ListBlock list, int width)
    {
        int.TryParse(list.OrderedStart, out int number);
        bool first = true;
        foreach (var block in list)
        {
            if (block is not ListItemBlock item) continue;
            if (!first && list.IsLoose) yield return new(Math.Max(0, item.Span.Start - 1), []);
            first = false;
            bool task = item.Count > 0 && item[0] is ParagraphBlock { Inline.FirstChild: TaskList };
            string bullet = list.IsOrdered ? $"{number++}. " : task ? "" : "• ";
            foreach (var row in Indent(item, width, bullet, new string(' ', bullet.Length), list.IsLoose))
                yield return row;
        }
    }

    private IEnumerable<MdRow> Indent(ContainerBlock group, int width, string first, string rest, bool spaced)
    {
        int pad = Math.Min(width - 1, first.Length);
        bool begin = true;
        foreach (var row in Group(group, width - pad, spaced))
        {
            int offset = begin ? group.Span.Start : row.Source;
            var lead = Prefix((begin ? first : rest)[..pad], offset);
            yield return new(offset, [.. lead, .. row.Cells], row.Before);
            begin = false;
        }
        if (begin) yield return new(group.Span.Start, Prefix(first[..pad], group.Span.Start));
    }

    private IEnumerable<MdRow> Prose(LeafBlock leaf, int width, int level)
    {
        MdStyle style = level switch
        {
            0 => MdStyle.None, 1 => MdStyle.Inverse, _ => MdStyle.Strong
        };
        var body = MdInline.Read(leaf.Inline, style, source);
        bool pad = level == 1 && width > 3;
        bool first = true;
        foreach (var (row, before) in MdFlow.Lines(body, pad ? width - 2 : width))
        {
            int at = first || row.Length == 0 ? leaf.Span.Start : row[0].Source;
            first = false;
            if (level == 0 || level > 2)
            {
                yield return new(at, row, before);
                continue;
            }
            List<MdCell> cells = [];
            if (pad) cells.Add(new(' ', at, MdStyle.Inverse | MdStyle.Decoration));
            cells.AddRange(row);
            if (pad) cells.Add(new(' ', at, MdStyle.Inverse | MdStyle.Decoration));
            if (cells.Count + 3 <= width)
            {
                cells.Add(new(' ', at, Rule));
                char bar = level == 1 ? '═' : '─';
                while (cells.Count < width) cells.Add(new(bar, at, Rule));
            }
            yield return new(at, cells.ToArray(), before);
        }
    }

    private static IEnumerable<MdRow> Code(CodeBlock code, int width)
    {
        int pad = width >= 5 ? 2 : 0;
        int room = width - pad;
        if (pad > 0 && code is FencedCodeBlock fence && !string.IsNullOrWhiteSpace(fence.Info))
        {
            var label = new List<MdCell>(Prefix("┌ ", code.Span.Start));
            foreach (Rune glyph in fence.Info.EnumerateRunes())
            {
                if (label.Count >= width) break;
                label.Add(new(glyph, code.Span.Start, Rule));
            }
            yield return new(code.Span.Start, label.ToArray());
        }
        for (int i = 0; i < code.Lines.Count; i++)
        {
            var slice = code.Lines.Lines[i].Slice;
            var row = new List<MdCell>();
            int pos = slice.Start, col = 0;
            foreach (Rune glyph in slice.ToString().EnumerateRunes())
            {
                int cells = glyph.Value == '\t' ? 4 - col % 4 : 1;
                for (int j = 0; j < cells; j++)
                {
                    if (row.Count == room)
                    {
                        yield return CodeRow(row, pad, row[0].Source, col > room);
                        row.Clear();
                    }
                    row.Add(new(Rune.IsControl(glyph) ? new Rune(' ') : glyph, pos, MdStyle.Literal));
                    col++;
                }
                pos += glyph.Utf16SequenceLength;
            }
            yield return CodeRow(row, pad, row.Count > 0 ? row[0].Source : slice.Start, col > room);
        }
    }

    private static MdRow CodeRow(List<MdCell> row, int pad, int at, bool continued) =>
        new(at, pad == 0 ? row.ToArray() : [.. Prefix("│ ", at), .. row], continued ? "" : "\n");
}
