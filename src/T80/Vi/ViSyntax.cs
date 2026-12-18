using System.Runtime.CompilerServices;

namespace T80.Vi;

// Cache a prefix, shared by every pane on this document. Positions in a
// cached line are relative, so shifting the entire tail doesn't relex it.
internal sealed class ViSyntax
{
    private static readonly ConditionalWeakTable<Document, ViSyntax> Documents = new();
    internal static ViSyntax For(Document document) => Documents.GetValue(document, d => new ViSyntax(d));

    internal readonly record struct State(char Quote, int Depth);
    internal sealed record Line(string Text, State Before, State After, int[] Brackets, (int Start, int End)[] Comments);

    private readonly Document document;
    private readonly List<Line?> lines = [];
    private int count, ready, nextStart;
    private string? path;
    private bool lisp;

    private ViSyntax(Document document)
    {
        this.document = document;
        count = document.Text.Lines;
        SetLanguage();
        document.Changed += Changed;
    }

    private void SetLanguage()
    {
        path = document.Path;
        lisp = path == null || Path.GetExtension(path).ToLowerInvariant() is ".lisp" or ".lsp" or ".cl" or ".asd" or ".el";
        lines.Clear();
        ready = nextStart = 0;
    }

    private void Changed(int start, int removed, int inserted)
    {
        var text = document.Text;
        int first = text.LineAt(start), last = text.LineAt(start + inserted);
        int delta = text.Lines - count;
        count = text.Lines;
        if (first >= lines.Count) return;
        if (first < ready)
        {
            ready = first;
            nextStart = text.Start(first);
        }
        if (last - delta >= lines.Count - 1)
        {
            lines.RemoveRange(first, lines.Count - first);
            return;
        }

        // Keep the unchanged suffix aligned, but don't eagerly scan it:
        // even one unfinished quote can change the state through EOF.
        if (delta > 0) lines.InsertRange(first, Enumerable.Repeat<Line?>(null, delta));
        else if (delta < 0) lines.RemoveRange(first, -delta);
        for (int i = first; i <= last; i++) lines[i] = null;
    }

    internal Line Get(int row)
    {
        if (path != document.Path) SetLanguage();
        while (ready <= row)
        {
            State before = ready == 0 ? default : lines[ready - 1]!.After;
            if (ready == lines.Count) lines.Add(null);
            var line = lines[ready];
            if (line == null || line.Before != before)
                lines[ready] = line = Scan(ready, nextStart, before);
            nextStart += line.Text.Length + 1;
            ready++;
        }
        return lines[row]!;
    }

    private Line Scan(int row, int start, State before)
    {
        var source = document.Text;
        // Most rows fit inside one rope chunk, so scanning ahead needs no
        // repeated lookups of line numbers through the tree.
        var chunk = start == source.Length ? default : source.Chunk(start);
        int lf = chunk.IndexOf('\n');
        string s = lf >= 0 ? chunk[..lf].ToString() : source.Slice(start, source.End(row) - start);
        var (quote, depth) = before;
        List<int>? brackets = null;
        List<(int, int)>? comments = null;
        int comment = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i], next = i + 1 < s.Length ? s[i + 1] : '\0';
            bool block = lisp ? c == '#' && next == '|' : c == '/' && next == '*';
            if (depth != 0)
            {
                if (lisp && block) { depth++; i++; }
                else if (lisp ? c == '|' && next == '#' : c == '*' && next == '/')
                {
                    i++;
                    if (--depth == 0) (comments ??= []).Add((comment, i + 1));
                }
                continue;
            }
            if (c == '\\' && (lisp || quote != 0)) { i++; continue; }
            if (quote != 0)
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c == '"' || (lisp ? c == '|' : c is '\'' or '\x60')) quote = c;
            else if (lisp ? c == ';' : c == '/' && next == '/')
            {
                (comments ??= []).Add((i, s.Length));
                break;
            }
            else if (block) { comment = i++; depth = 1; }
            else if (c is '(' or ')' || (!lisp && c is '[' or ']' or '{' or '}'))
                (brackets ??= []).Add(i);
        }
        if (depth != 0) (comments ??= []).Add((comment, s.Length));
        return new Line(s, before, new State(quote, depth), brackets?.ToArray() ?? [], comments?.ToArray() ?? []);
    }

    // Vim's % starts on the delimiter at or after the cursor on this
    // line. Walk only real delimiters, counting nested pairs of its kind.
    internal int Match(int at, bool seek = true, int first = 0, int end = int.MaxValue)
    {
        var text = document.Text;
        if ((uint)at >= (uint)text.Length) return -1;
        int row = text.LineAt(at), col = at - text.Start(row);
        var line = Get(row);
        int index = Array.BinarySearch(line.Brackets, col);
        if (index < 0)
        {
            if (!seek || ~index == line.Brackets.Length) return -1;
            index = ~index;
        }
        char from = line.Text[line.Brackets[index]];
        const string pairs = "()[]{}";
        int kind = pairs.IndexOf(from);
        char to = pairs[kind ^ 1];
        int step = (kind & 1) == 0 ? 1 : -1;
        int depth = 1;
        index += step;
        while (true)
        {
            for (; (uint)index < (uint)line.Brackets.Length; index += step)
            {
                int i = line.Brackets[index];
                if (line.Text[i] == from) depth++;
                else if (line.Text[i] == to && --depth == 0) return text.Start(row) + i;
            }
            row += step;
            if (row < first || row >= end || row >= count) return -1;
            line = Get(row);
            index = step > 0 ? 0 : line.Brackets.Length - 1;
        }
    }
}
