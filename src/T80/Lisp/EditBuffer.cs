using System.Text;
using Form = T80.Lisp.Structure.Form;

namespace T80.Lisp;

internal sealed class EditBuffer
{
    internal object RunKey { get; } = new();
    private readonly record struct Snapshot(string Text, int Anchor, int Caret);
    private readonly List<Snapshot> undo = [], redo = [];
    private Structure? structure;
    private Structure Syntax => structure ??= new Structure(Text);
    private int Start => Math.Min(Anchor, Caret);
    private int End => Math.Max(Anchor, Caret);

    internal string Text { get; private set; }
    internal int Anchor { get; private set; }
    internal int Caret { get; private set; }
    internal string Selected => Text[Start..End];
    internal string? Error { get; private set; }

    internal EditBuffer(string text = "")
    {
        Text = text.ReplaceLineEndings("\n");
        Anchor = Caret = Text.Length;
    }

    internal static (int Start, int Length)[] Forms(string text) =>
        new Structure(text).Root.Children.Select(form => (form.Start, form.Length)).ToArray();

    internal bool Complete => Syntax.Root.Complete;
    internal int UnexpectedClose => Syntax.UnexpectedClose;
    internal int Mate(int position) => (uint)position < Text.Length && Text[position] is '(' or ')'
        ? Syntax.Pair(position) : -1;
    internal bool Muted(int position) => Syntax.Muted(position);

    internal void Select(int anchor, int caret)
    {
        Error = null;
        Anchor = Math.Clamp(anchor, 0, Text.Length);
        Caret = Math.Clamp(caret, 0, Text.Length);
    }

    private void Move(int position) => Select(position, position);
    private Snapshot Current => new(Text, Anchor, Caret);

    private void Restore(List<Snapshot> from, List<Snapshot> to)
    {
        Error = null;
        if (from.Count == 0) return;
        to.Add(Current);
        (Text, Anchor, Caret) = from[^1];
        from.RemoveAt(from.Count - 1);
        structure = null;
    }

    internal void Undo() => Restore(undo, redo);
    internal void Redo() => Restore(redo, undo);

    private void Replace(int start, int end, string replacement, int caret, int? anchor = null)
    {
        if (!Text.AsSpan(start, end - start).SequenceEqual(replacement))
        {
            if (undo.Count == 128) undo.RemoveAt(0);
            undo.Add(Current);
            redo.Clear();
            Text = string.Concat(Text.AsSpan(0, start), replacement, Text.AsSpan(end));
            structure = null;
        }
        Select(anchor ?? caret, caret);
    }

    internal void Insert(string text)
    {
        string value = text.ReplaceLineEndings("\n");
        Replace(Start, End, value, Start + value.Length);
    }

    internal void Type(char ch)
    {
        if (ch is '\r' or '\n') { NewLine(); return; }
        if (Start == End && ch == '"' && Caret < Text.Length && Text[Caret] == '"')
        {
            int pair = Syntax.Pair(Caret);
            if (pair >= 0 && pair < Caret) { Move(Caret + 1); return; }
        }
        if (Syntax.Literal(Start)) { Insert(ch.ToString()); return; }
        if (ch is '(' or '"')
        {
            char close = ch == '(' ? ')' : '"';
            Replace(Start, End, ch + Selected + close, Caret + 1, Anchor + 1);
            return;
        }
        if (ch == ')' && Start == End)
        {
            if (Caret < Text.Length && Text[Caret] == ')') { Move(Caret + 1); return; }
            var list = Syntax.ListAt(Caret, inside: true);
            if (list == null) { Error = "No open list."; return; }
            if (list.Close >= 0) { Move(list.End); return; }
        }
        Insert(ch.ToString());
    }

    internal void Backspace() => Erase(-1);
    internal void Delete() => Erase(1);

    private void Erase(int direction)
    {
        Error = null;
        if (Start != End) { Insert(""); return; }
        int index = direction < 0 ? Caret - 1 : Caret;
        if ((uint)index >= Text.Length) return;
        int other = Syntax.Pair(index);
        if (other < 0) Replace(index, index + 1, "", index);
        else if (Math.Abs(other - index) == 1)
        {
            int left = Math.Min(other, index);
            Replace(left, left + 2, "", left);
        }
        else Move(Caret + direction);
    }

    internal (int Start, int Length) Expression(bool topLevel = false)
    {
        if (Start != End) return (Start, End - Start);
        var form = Syntax.At(Caret, topLevel);
        return form == null ? (Caret, 0) : (form.Start, form.Length);
    }

    internal void Next(int direction) => Move(Syntax.Navigate(Caret, direction));

    internal void Expand()
    {
        var form = Syntax.At(Start);
        while (form != null && (form.End < End || (form.Start == Start && form.End == End)))
            form = form.Parent;
        if (form == null) Error = "No larger form.";
        else Select(form.Start, form.End);
    }

    internal void Wrap()
    {
        var (start, count) = Expression();
        Replace(start, start + count, "(" + Text.Substring(start, count) + ")", Caret + 1, Anchor + 1);
    }

    private Form? List()
    {
        var form = Syntax.ListAt(Start);
        if (form == null || !form.Complete || form.Close < End - 1)
        {
            Error = "Select a complete list.";
            return null;
        }
        return form;
    }

    private static bool NeedsSpace(char a, char b) =>
        !char.IsWhiteSpace(a) && !char.IsWhiteSpace(b) &&
        a is not ('(' or ')' or '"' or '\'' or '`' or ',') &&
        b is not ('(' or ')' or '"' or '\'' or '`' or ',' or ';');

    // Removing a delimiter can join two previously separate symbols.
    private void ReplaceForms(int start, int end, string body, int caret, int? anchor = null)
    {
        int shift = 0;
        if (start > 0 && body.Length > 0 && NeedsSpace(Text[start - 1], body[0]))
        {
            body = " " + body;
            shift = 1;
        }
        if (end < Text.Length && (body.Length > 0 || start > 0) &&
            NeedsSpace(body.Length > 0 ? body[^1] : Text[start - 1], Text[end]))
            body += " ";
        Replace(start, end, body, caret + shift, anchor + shift);
    }

    internal void Unwrap()
    {
        if (List() is not { } list) return;
        string body = Text[(list.Open + 1)..list.Close];
        int caret = Math.Clamp(Caret - list.Open - 1, 0, body.Length);
        ReplaceForms(list.Start, list.End, body, list.Start + caret);
    }

    internal void Transpose(int direction)
    {
        var here = Syntax.At(Start);
        if (here is not { Complete: true } || (Start != End && (here.Start != Start || here.End != End)) ||
            here.Sibling(direction) is not { Complete: true } other)
        {
            Error = "No adjacent form.";
            return;
        }
        var (a, b) = direction > 0 ? (here, other) : (other, here);
        string gap = Text[a.End..b.Start];
        if (gap.Length == 0 && NeedsSpace(Text[b.End - 1], Text[a.Start])) gap = " ";
        int delta = direction > 0 ? b.Length + gap.Length : a.Start - b.Start;
        ReplaceForms(a.Start, b.End, Text[b.Start..b.End] + gap + Text[a.Start..a.End],
            Caret + delta, Anchor + delta);
    }

    // Move one delimiter across a sibling. Keep comments and reader prefixes
    // intact, including a quote or vector marker attached to the opening paren.
    internal void Slurp(int direction)
    {
        if (List() is not { } list) return;
        var outer = list.WithPrefix;
        if (outer.End != list.End || outer.Sibling(direction) is not { Complete: true } other)
        {
            Error = "No adjacent form.";
            return;
        }
        if (direction > 0)
        {
            string tail = Text[list.End..other.End];
            if (list.Children.Count == 0) tail = tail.TrimStart();
            else if (other.Start == list.End) tail = " " + tail;
            Replace(list.Close, other.End, tail + ")", Math.Min(Caret, list.Close));
        }
        else
        {
            string head = Text[other.Start..outer.Start];
            if (list.Children.Count == 0) head = head.TrimEnd();
            else if (other.End == outer.Start) head += " ";
            string opener = Text[outer.Start..(list.Open + 1)];
            Replace(other.Start, list.Open + 1, opener + head, other.Start + opener.Length + head.Length);
        }
    }

    internal void Barf(int direction)
    {
        if (List() is not { } list) return;
        var children = list.Children;
        var outer = list.WithPrefix;
        if (outer.End != list.End || children.Count == 0) { Error = "No form to move out."; return; }
        if (direction > 0)
        {
            int start = children.Count == 1 ? list.Open + 1 : children[^2].End;
            string tail = Text[start..list.Close];
            ReplaceForms(start, list.End, ")" + (char.IsWhiteSpace(tail[0]) ? "" : " ") + tail, Math.Min(start, Caret));
        }
        else
        {
            int end = children.Count == 1 ? list.Close : children[1].Start;
            string head = Text[(list.Open + 1)..end];
            if (!char.IsWhiteSpace(head[^1])) head += " ";
            string opener = Text[outer.Start..(list.Open + 1)];
            ReplaceForms(outer.Start, end, head + opener, outer.Start + head.Length + opener.Length);
        }
    }

    private int LineStart(int offset) => Text.AsSpan(0, offset).LastIndexOf('\n') + 1;

    private int Indentation(int position, bool closing, Dictionary<int, int>? shifts = null)
    {
        int Column(int index)
        {
            int line = LineStart(index);
            return index - line + (shifts?.GetValueOrDefault(line) ?? 0);
        }

        if (Syntax.ListAt(position, inside: true) is not { } list) return 0;
        int column = Column(list.Open);
        if (closing && position == list.Close) return column;
        if (list.Children.Count == 0 || list.Children[0].Start >= position) return column + 1;
        var head = list.Children[0];
        if (head.Open >= 0 || Text[list.Start] == '#') return column + 1;
        string name = Text.Substring(head.Start, head.Length).ToLowerInvariant();
        if (name is "defun" or "defmacro" or "defmethod" or "defclass" or "lambda" or "let" or "let*"
            or "flet" or "labels" or "macrolet" or "progn" or "when" or "unless" or "cond" or "case"
            or "dolist" or "dotimes" or "loop" or "block" or "unwind-protect" or "multiple-value-bind"
            || name.StartsWith("with-", StringComparison.Ordinal)) return column + 2;
        if (list.Children.Count > 1 && list.Children[1].Start < position &&
            LineStart(list.Children[1].Start) == LineStart(list.Open)) return Column(list.Children[1].Start);
        return column + 2;
    }

    internal void NewLine()
    {
        int indent = Syntax.Literal(Start) && Start > 0 && !Syntax.Muted(Start - 1)
            ? 0 : Indentation(Start, false);
        Insert("\n" + new string(' ', indent));
    }

    internal void Indent()
    {
        int start = LineStart(Start);
        int last = End > Start && Text[End - 1] == '\n' ? End - 1 : End;
        int line = start, end, anchor = Anchor, caret = Caret;
        var shifts = new Dictionary<int, int>();
        var result = new StringBuilder();
        do
        {
            end = Text.IndexOf('\n', line);
            if (end < 0) end = Text.Length;
            int content = line;
            while (content < end && Text[content] is ' ' or '\t') content++;
            int spaces = Syntax.Literal(line) ? content - line : Indentation(content, true, shifts);
            int shift = spaces - (content - line);
            shifts[line] = shift;
            int Adjust(int offset) => offset < line ? 0 : spaces - Math.Min(offset - line, content - line);
            anchor += Adjust(Anchor);
            caret += Adjust(Caret);
            if (line > start) result.Append('\n');
            if (Syntax.Literal(line)) result.Append(Text, line, end - line);
            else result.Append(' ', spaces).Append(Text, content, end - content);
            line = end + 1;
        } while (line <= last);
        Replace(start, end, result.ToString(), caret, anchor);
    }
}
