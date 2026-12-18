using System.Text;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax.Inlines;

namespace T80;

// Markdig spans refer to the original UTF-16 buffer, while a VGA cell
// holds one scalar. Formatting composes as we descend through the labels.
internal static class MdInline
{
    internal static List<MdCell> Read(ContainerInline? inline, MdStyle style = MdStyle.None, string? source = null)
    {
        var cells = new List<MdCell>();
        if (inline != null) Visit(inline, style, null);
        return cells;

        void Visit(ContainerInline parent, MdStyle ink, string? target)
        {
            foreach (var node in parent)
            {
                int start = node.Span.Start;
                switch (node)
                {
                    case LiteralInline literal:
                        Text(literal.Content.AsSpan(), LiteralStart(literal), ink, target);
                        break;
                    case EmphasisInline emphasis:
                        Visit(emphasis, ink | Decoration(emphasis), target);
                        break;
                    case CodeInline code:
                        int from = start + code.DelimiterCount;
                        int end = code.Span.End + 1 - code.DelimiterCount;
                        var content = code.ContentSpan;
                        // Code spans can drop one space at both ends.
                        if (end - from > content.Length && (source == null
                            ? end - from == content.Length + 2
                            : source[from] is ' ' or '\n' && source[end - 1] is ' ' or '\n'))
                            from++;
                        Text(content, from, ink | MdStyle.Code, target, end);
                        break;
                    case LineBreakInline br:
                        cells.Add(new MdCell(br.IsHard ? '\n' : ' ', br.Span.End, ink, target));
                        break;
                    case HtmlEntityInline entity:
                        foreach (var rune in entity.Transcoded.AsSpan().EnumerateRunes())
                            cells.Add(new MdCell(rune, start, ink, target));
                        break;
                    case TaskList task:
                        Text(task.Checked ? "[x]" : "[ ]", start, ink | MdStyle.Task, target);
                        break;
                    case AutolinkInline auto:
                        Text(auto.Url, start + 1, ink | MdStyle.Link,
                            target ?? (auto.IsEmail ? "mailto:" + auto.Url : auto.Url));
                        break;
                    case LinkInline link:
                        // An image used as a link label follows the outer
                        // link. No URL is fetched or executed while reading.
                        string? url = target ?? link.Url;
                        if (link.FirstChild != null) Visit(link, ink | MdStyle.Link, url);
                        else if (!string.IsNullOrEmpty(link.Url))
                            Text(link.Url, link.UrlSpan.Start, ink | MdStyle.Link, url, link.UrlSpan.End + 1);
                        break;
                    case ContainerInline nested:
                        Visit(nested, ink, target);
                        break;
                }
            }
        }

        void Text(ReadOnlySpan<char> text, int at, MdStyle ink, string? target, int end = 0)
        {
            int i = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                // In multiline code a newline becomes one space and each
                // continuation can omit quote markers or list indentation.
                if (source != null && end > 0)
                    while (at < end - (text.Length - i) && source[at] != text[i]
                        && !(source[at] == '\n' && text[i] == ' ')) at++;
                cells.Add(new MdCell(rune, at, ink, target));
                at += rune.Utf16SequenceLength;
                i += rune.Utf16SequenceLength;
            }
        }
    }

    private static int LiteralStart(LiteralInline literal)
    {
        // A pipe table trims its cells without adjusting the source span.
        // Count only leading padding in the backing slice. Its own index
        // is often paragraph-local and cannot be used as an absolute offset.
        var text = literal.Content;
        int skip = literal.IsFirstCharacterEscaped ? 1 : 0;
        while (skip + text.Length < literal.Span.Length && text.Start > skip
               && char.IsWhiteSpace(text.Text[text.Start - skip - 1])) skip++;
        return literal.Span.Start + skip;
    }

    private static MdStyle Decoration(EmphasisInline node) => node.DelimiterChar switch
    {
        '~' when node.DelimiterCount == 2 => MdStyle.Strike,
        '=' => MdStyle.Inverse,
        '*' or '_' when node.DelimiterCount == 2 => MdStyle.Strong,
        _ => MdStyle.Emphasis
    };
}
