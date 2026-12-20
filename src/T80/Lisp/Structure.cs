namespace T80.Lisp;

// Recoverable source ranges for the standard Common Lisp readtable. In particular,
// prefix operators stay attached to what they read. Nothing here invokes the reader,
// evaluates #. or decides which #+ and #- branches are active.
internal sealed class Structure
{
    internal sealed class Form(int start, int end, Form? parent = null)
    {
        internal readonly int Start = start;
        internal int End = end;
        internal readonly Form? Parent = parent;
        internal readonly List<Form> Children = [];
        internal int Open = -1, Close = -1, Arity;
        internal bool Complete = true;
        internal int Length => End - Start;

        internal Form WithPrefix
        {
            get
            {
                var form = this;
                while (form.Parent is { Arity: > 0 } prefix) form = prefix;
                return form;
            }
        }

        internal Form? Sibling(int direction)
        {
            if (Parent == null || direction == 0) return null;
            var forms = Parent.Children;
            int next = forms.IndexOf(this) + Math.Sign(direction);
            return (uint)next < forms.Count ? forms[next] : null;
        }

        internal Form? ChildAt(int position)
        {
            int low = 0, high = Children.Count;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (Children[mid].Start <= position) low = mid + 1;
                else high = mid;
            }
            return low > 0 && Children[low - 1].End >= position ? Children[low - 1] : null;
        }
    }

    private readonly string text;
    private readonly bool[] comments, literal;
    private readonly int[] paired;
    internal Form Root { get; }
    internal int UnexpectedClose { get; private set; } = -1;

    internal Structure(string text)
    {
        this.text = text;
        Root = new(0, text.Length);
        comments = new bool[text.Length];
        // literal[i] describes the insertion point BEFORE character i, including EOF.
        literal = new bool[text.Length + 1];
        paired = new int[text.Length];
        Array.Fill(paired, -1);
        Scan();
    }

    internal int Pair(int index) => (uint)index < text.Length ? paired[index] : -1;
    internal bool Muted(int index) => (uint)index < text.Length && comments[index];
    internal bool Literal(int index) => literal[index];

    private void Pair(int i, int j)
    {
        paired[i] = j;
        paired[j] = i;
    }

    private static bool Separator(char c) => char.IsWhiteSpace(c) || c is '(' or ')' or '"' or ';' or '\'' or '`' or ',';

    private void Scan()
    {
        // Keep the stack in the parent links. A large unfinished paste must not
        // overflow the UI thread's stack.
        int i = 0;
        var scope = Root;
        Form Begin(int start)
        {
            var form = new Form(start, text.Length, scope);
            scope.Children.Add(form);
            scope = form;
            return form;
        }
        void Finish(bool complete = true)
        {
            do
            {
                scope.End = i;
                scope.Complete &= complete;
                complete = scope.Complete;
                scope = scope.Parent!;
                scope.Complete &= complete;
            } while (scope.Arity > 0 && scope.Children.Count == scope.Arity);
        }

        while (i < text.Length)
        {
            int start = i;
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == ';' || text.AsSpan(i).StartsWith("#|"))
            {
                bool closed = false;
                if (c == ';')
                {
                    while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
                }
                else
                {
                    i += 2;
                    int depth = 1;
                    while (i < text.Length && depth > 0)
                    {
                        if (text.AsSpan(i).StartsWith("#|")) { depth++; i += 2; }
                        else if (text.AsSpan(i).StartsWith("|#")) { depth--; i += 2; }
                        else i++;
                    }
                    closed = depth == 0;
                    if (!closed) { Begin(start); Finish(false); }
                }
                Array.Fill(comments, true, start, i - start);
                Array.Fill(literal, true, start + 1, i - start - (closed ? 1 : 0));
                continue;
            }
            if (c == ')')
            {
                if (UnexpectedClose < 0 && (scope == Root || scope.Arity > 0)) UnexpectedClose = i;
                while (scope.Arity > 0) Finish(false);
                if (scope == Root) { Begin(i++); Finish(false); continue; }
                scope.Close = i;
                Pair(scope.Open, i++);
                Finish();
                continue;
            }

            var node = Begin(start);
            if (c == '(') { node.Open = i++; continue; }
            if (c is '\'' or '`' or ',')
            {
                i++;
                if (c == ',' && i < text.Length && text[i] is '@' or '.') i++;
                node.Arity = 1;
                continue;
            }
            if (c == '"')
            {
                Finish(Quoted(ref i, c));
                continue;
            }
            if (c == '#')
            {
                i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                if (i == text.Length) { Finish(false); continue; }
                char dispatch = char.ToUpperInvariant(text[i++]);
                if (dispatch == '(') { node.Open = i - 1; continue; }
                if (dispatch is '+' or '-' or '\'' or '.' or '=' or 'A' or 'S' or 'P' or 'C')
                {
                    node.Arity = dispatch is '+' or '-' ? 2 : 1;
                    continue;
                }
                if (dispatch == '#') { Finish(); continue; }
                if (dispatch == '\\')
                {
                    // The first character of #\ is literal even if it is a
                    // parenthesis, space, semicolon or another reader macro.
                    literal[i] = true;
                    if (i == text.Length) { Finish(false); continue; }
                    i++;
                }
            }

            // '#' is a non-terminating macro. A symbol can contain mixed plain,
            // single-escaped and multiple-escaped segments.
            while (i < text.Length && !Separator(text[i]))
            {
                if (text[i] == '|') node.Complete &= Quoted(ref i, '|');
                else if (text[i++] == '\\')
                {
                    literal[i] = true;
                    if (i < text.Length) i++;
                    else node.Complete = false;
                }
            }
            Finish();
        }
        while (scope != Root) Finish(false);
    }

    private bool Quoted(ref int i, char quote)
    {
        int start = i++;
        while (i < text.Length)
        {
            literal[i] = true;
            char c = text[i++];
            if (c == quote) { Pair(start, i - 1); return true; }
            if (c == '\\' && i < text.Length) literal[i++] = true;
        }
        literal[i] = true;
        return false;
    }

    // Prefer a form starting here to the one ending here. Closing delimiters
    // belong to their list. A caret immediately after a form still addresses it.
    internal Form? At(int position, bool topLevel = false)
    {
        var scope = Root;
        while (scope.Close != position && scope.ChildAt(position) is { } child)
        {
            scope = child;
            if (topLevel) break;
        }
        return scope == Root ? null : scope.WithPrefix;
    }

    internal Form? ListAt(int position, bool inside = false)
    {
        var scope = Root;
        Form? result = null;
        while (scope.ChildAt(position) is { } child)
        {
            scope = child;
            while (!inside && scope.Arity == 1 && scope.Children.Count > 0)
                scope = scope.Children[0];
            if (scope.Open >= 0 && (!inside || (scope.Open < position && (scope.Close < 0 || position <= scope.Close))))
                result = scope;
        }
        return result;
    }

    internal int Navigate(int position, int direction)
    {
        var list = ListAt(position, inside: true) ?? Root;
        if (direction > 0)
            return list.Children.Find(f => f.End > position)?.End ?? list.End;
        return list.Children.FindLast(f => f.Start < position)?.Start ?? list.WithPrefix.Start;
    }
}
