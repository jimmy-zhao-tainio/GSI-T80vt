namespace T80.Correlation;

internal readonly record struct LineFeatures(ulong Tokens, ulong Shape, ulong Names, ulong Ordered, ulong Structure);

// A lexical comparison, not a binding pass. Keep member and invocation names
// recognizable, and give repeated local spellings stable slots on each line.
internal sealed class SourceLexer
{
    private enum Syntax { C, Python, Lisp, Sql, Shell, Plain }
    private enum Kind { Identifier, Keyword, Symbol, Number, String, Comment, Space }
    private readonly Normalization options;
    private readonly Syntax syntax;
    private int commentDepth;
    private string? multiline;

    internal SourceLexer(string extension, Normalization options)
    {
        this.options = options;
        syntax = extension.ToLowerInvariant() switch
        {
            ".py" or ".pyi" => Syntax.Python,
            ".lisp" or ".lsp" or ".cl" or ".el" or ".asd" or ".clj" or ".cljs" or ".scm" or ".rkt" => Syntax.Lisp,
            ".sql" => Syntax.Sql,
            ".sh" or ".bash" or ".ps1" or ".psm1" or ".psd1" or ".rb" or ".pl" or ".r" => Syntax.Shell,
            ".log" or ".txt" or ".trace" => Syntax.Plain,
            _ => Syntax.C
        };
    }

    private const ulong Seed = 14695981039346656037;
    private static ulong Fold(ulong a, ulong b) => unchecked((a ^ b) * 1099511628211);
    private static ulong Hash(ReadOnlySpan<char> s, Kind kind)
    {
        ulong hash = Fold(Seed, (ulong)kind);
        foreach (var c in s) hash = Fold(hash, c);
        return hash;
    }

    private static ulong Mix(ulong value)
    {
        value = unchecked((value ^ (value >> 30)) * 0xbf58476d1ce4e5b9);
        value = unchecked((value ^ (value >> 27)) * 0x94d049bb133111eb);
        return value ^ (value >> 31);
    }

    internal static ulong Bit(ulong feature, int slot) => 1UL << (int)(Mix(Fold(feature, (ulong)slot)) & 63);

    // Keep a minimum hash in each of eight lanes. A very long line still
    // has at most eight occupied bits, without privileging its prefix.
    private ref struct Sketch
    {
        private readonly Span<ulong> minima;
        internal ulong Bits;
        internal Sketch(Span<ulong> storage)
        {
            minima = storage;
            minima.Fill(ulong.MaxValue);
        }

        internal void Add(ulong feature)
        {
            ulong hash = Mix(feature);
            int lane = (int)(hash & 7);
            if (hash >= minima[lane]) return;
            minima[lane] = hash;
            int shift = lane * 8;
            Bits = (Bits & ~(255UL << shift)) | (1UL << (shift + (int)(hash >> 3 & 7)));
        }
    }

    internal LineFeatures? Line(ReadOnlySpan<char> line, CancellationToken token)
    {
        var tokens = new Sketch(stackalloc ulong[8]);
        var shapes = new Sketch(stackalloc ulong[8]);
        var names = new Sketch(stackalloc ulong[8]);
        Span<ulong> locals = stackalloc ulong[16];
        int localCount = 0;
        ulong previous = Seed, previousShape = Seed, previousName = Seed;
        ulong sequence = Seed, structure = Seed;
        bool useful = false, first = true;
        ReadOnlySpan<char> last = default;
        for (int i = 0; i < line.Length;)
        {
            token.ThrowIfCancellationRequested();
            int start = i;
            Kind kind = Next(line, ref i);
            var word = line[start..i];
            if (kind == Kind.Space && options.Whitespace || kind == Kind.Comment && options.Comments) continue;
            if (kind != Kind.Space && word is not ("{" or "}" or "(" or ")" or "[" or "]" or ";" or ","))
                useful = true;
            ulong raw = Hash(word, kind), value = raw;
            ulong shape = kind is Kind.Symbol or Kind.Keyword ? raw : (ulong)kind + 1;
            if (kind == Kind.Identifier)
            {
                names.Add(raw);
                names.Add(Fold(previousName, raw));
                previousName = raw;
                if (options.LocalIdentifiers && !KeepName(line[i..], last, first))
                {
                    int slot = locals[..localCount].IndexOf(raw);
                    if (slot < 0)
                    {
                        slot = localCount;
                        if (localCount < locals.Length) locals[localCount++] = raw;
                    }
                    value = Fold(shape, (ulong)slot);
                }
            }
            else if (options.Literals && kind is Kind.Number or Kind.String) value = shape;

            tokens.Add(value);
            tokens.Add(Fold(previous, value));
            shapes.Add(shape);
            shapes.Add(Fold(previousShape, shape));
            previous = value;
            previousShape = shape;
            sequence = Fold(sequence, value);
            structure = Fold(structure, shape);
            if (kind is not (Kind.Space or Kind.Comment))
            {
                last = word;
                first = false;
            }
        }
        if (!useful) return null;
        return new(tokens.Bits | Bit(sequence, 10), shapes.Bits | Bit(structure, 11),
            names.Bits, sequence, structure);
    }

    private bool KeepName(ReadOnlySpan<char> rest, ReadOnlySpan<char> last, bool first)
    {
        if (first && (syntax == Syntax.Plain || rest.TrimStart().IsEmpty)) return true;
        if (syntax == Syntax.Lisp) return last is "(" or "function";
        if (last is "." or "::" or "->" or "?.") return true;
        if (!rest.TrimStart().StartsWith("(")) return false;
        // A declared routine name can vary between otherwise identical bodies.
        return last.IsEmpty || last is "return" or "await" or "yield" or "throw" ||
            !char.IsLetterOrDigit(last[^1]) && last[^1] != '_';
    }

    private Kind Next(ReadOnlySpan<char> s, ref int i)
    {
        int start = i;
        char c = s[i];
        var rest = s[i..];
        if (multiline != null) return FinishMultiline(s, ref i);
        string open = syntax == Syntax.Lisp ? "#|" : "/*";
        if (commentDepth > 0 || syntax is Syntax.C or Syntax.Lisp or Syntax.Sql && rest.StartsWith(open))
        {
            string close = syntax == Syntax.Lisp ? "|#" : "*/";
            if (commentDepth == 0) { i += 2; commentDepth++; }
            while (i < s.Length)
            {
                if (s[i..].StartsWith(close))
                {
                    i += 2;
                    if (--commentDepth == 0) break;
                }
                else if (syntax == Syntax.Lisp && s[i..].StartsWith(open)) { i += 2; commentDepth++; }
                else i++;
            }
            return Kind.Comment;
        }
        if (syntax == Syntax.C && rest.StartsWith("//") || syntax == Syntax.Sql && rest.StartsWith("--") ||
            syntax == Syntax.Lisp && c == ';' || syntax is Syntax.Python or Syntax.Shell && c == '#')
        {
            i = s.Length;
            return Kind.Comment;
        }
        if (syntax == Syntax.Lisp && rest.StartsWith("#\\") && rest.Length >= 3)
        {
            i += 3;
            while (i < s.Length && char.IsLetter(s[i])) i++;
            return Kind.String;
        }
        if (c == '"' || c == '\'' && syntax != Syntax.Lisp || c == '`' && syntax == Syntax.C)
        {
            if (syntax is Syntax.Python or Syntax.C && rest.Length >= 3 && rest[1] == c && rest[2] == c)
            {
                multiline = rest[..3].ToString();
                i += 3;
                return FinishMultiline(s, ref i);
            }
            bool verbatim = syntax == Syntax.C && i > 0 && s[i - 1] == '@';
            i++;
            while (i < s.Length)
            {
                char next = s[i++];
                if (next == '\\' && i < s.Length && !verbatim) i++;
                else if (next == c)
                {
                    if ((verbatim || syntax == Syntax.Sql) && i < s.Length && s[i] == c) i++;
                    else break;
                }
            }
            return Kind.String;
        }
        i++;
        if (char.IsWhiteSpace(c))
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            return Kind.Space;
        }
        if (char.IsAsciiDigit(c))
        {
            bool hex = c == '0' && i < s.Length && s[i] is 'x' or 'X';
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' ||
                s[i] == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]) ||
                !hex && s[i] is '+' or '-' && s[i - 1] is 'e' or 'E')) i++;
            return Kind.Number;
        }
        if (char.IsLetter(c) || c is '_' or '$' || syntax == Syntax.Lisp && LispPart(c))
        {
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$' ||
                syntax == Syntax.Lisp && LispPart(s[i]))) i++;
            return s[start..i] is "if" or "else" or "while" or "for" or "foreach" or "in" or "is" or
                "and" or "or" or "not" or "as" or "return" or "yield" or "break" or "continue" or "switch" or
                "case" or "throw" or "raise" or "try" or "catch" or "except" or "finally" or "new" or "using" or
                "class" or "struct" or "public" or "private" or "static" or "void" or "var" or "const" or
                "async" or "await" or "def" or "lambda" or "import" or "from" or "defun" or "let" or
                "cond" or "when" or "unless" or "progn" or "true" or "false" or "null" or "nil"
                ? Kind.Keyword : Kind.Identifier;
        }
        if (rest.Length >= 2 && rest[..2] is "=>" or "==" or "!=" or ">=" or "<=" or "&&" or "||" or "??" or
            "?." or "++" or "--" or "+=" or "-=" or "*=" or "/=" or "->" or "::" or "<<" or ">>" or
            "//" or "**" or ":=") i++;
        return Kind.Symbol;
    }

    private Kind FinishMultiline(ReadOnlySpan<char> line, ref int i)
    {
        int end = line[i..].IndexOf(multiline.AsSpan(), StringComparison.Ordinal);
        if (end < 0) i = line.Length;
        else { i += end + multiline!.Length; multiline = null; }
        return Kind.String;
    }

    private static bool LispPart(char c) => c is '-' or '+' or '*' or '/' or '!' or '=' or '>' or '<' or
        '&' or '%' or ':' or '?' or '~';
}
