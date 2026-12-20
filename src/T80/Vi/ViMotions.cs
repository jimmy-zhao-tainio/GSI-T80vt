namespace T80.Vi;

internal sealed partial class ViDesk
{
    private string pattern = "";
    private bool backward;
    private Predicate<char>? continuesWord;

    private int First(int line)
    {
        int at = Text.Start(line), end = Text.End(line);
        while (at < end && char.IsWhiteSpace(Text[at])) at++;
        return at;
    }

    private bool Motion(string action, int n)
    {
        int to;
        bool inclusive = false, lines = false;
        int direction = action is "up" or "screen-up" or "page-up" or "half-up" ? -1 : 1;
        switch (action)
        {
            case "left": case "right":
                to = Step(At, action == "left" ? -n : n, Start, End);
                break;
            case "up": case "down": case "screen-up": case "screen-down":
            case "half-up": case "half-down": case "page-up": case "page-down":
                int step = action switch
                {
                    "page-up" or "page-down" => Math.Max(1, Pane.Rows - 2),
                    "half-up" or "half-down" => Math.Max(1, Pane.Rows / 2),
                    _ => 1
                };
                bool visual = Pane.SoftWrap && action is not ("up" or "down");
                if (preferred < 0 || preferredVisual != visual)
                    preferred = visual ? Pane.VisualColumn : Pane.Column;
                preferredVisual = visual;
                int last = insert ? Text.Lines - 1 : Last;
                int delta = (int)Math.Clamp((long)direction * n * step, -int.MaxValue, int.MaxValue);
                if (visual)
                {
                    Move(Pane.MoveRows(delta, preferred, insert, last));
                    return true;
                }
                int row = (int)Math.Clamp((long)Line + delta, 0, last);
                if (row == Line && op != null) { EndCommand(); return true; }
                Move(Pane.Position(row, preferred), false, true);
                return true;
            case "home": to = Start; break;
            case "first": to = First(Line); break;
            case "end":
                to = Text.End(Math.Min(Last, Line + n - 1));
                if (to > Text.Start(Math.Min(Last, Line + n - 1))) to = Back(to);
                preferred = int.MaxValue / 2;
                preferredVisual = false;
                Move(to, true);
                return true;
            case "top": case "bottom":
                int target = count != 0 || opCount != 0 ? Math.Min(Last, n - 1) : action == "top" ? 0 : Last;
                to = First(target);
                lines = true;
                break;
            case "match":
                if (count > 0 && n <= 100)
                {
                    to = First((int)(((Last + 1L) * n + 99) / 100) - 1);
                    lines = true;
                }
                else
                {
                    to = Pane.Match(At);
                    if (to < 0) { Message = "No matching bracket"; return true; }
                    inclusive = true;
                }
                break;
            case "word": case "WORD": case "back-word": case "back-WORD": case "end-word": case "end-WORD":
                bool large = action.EndsWith("WORD", StringComparison.Ordinal);
                bool back = action.StartsWith("back", StringComparison.Ordinal);
                bool end = action.StartsWith("end", StringComparison.Ordinal);
                to = At;
                for (int i = 0; i < n; i++)
                {
                    int old = to;
                    if (back) to = PreviousWord(to, large);
                    else if (end) to = WordEnd(to, large);
                    else if (op == "change" && i == n - 1 && Kind(to, large) > 0) to = SpanEnd(to, large);
                    else to = NextWord(to, large);
                    if (to == old) break;
                }
                if (!back && !end && op != null && to > End && to == First(Text.LineAt(to)))
                    to = Text.End(Text.LineAt(to) - 1);
                inclusive = end;
                break;
            case "select-match": case "select-match-back":
                SelectMatch(action == "select-match-back", n);
                return true;
            case "next": case "prev":
                Search("", action == "next" ? backward : !backward, n);
                return true;
            case "search-word": case "search-word-back":
                if (Kind(At, false) <= 0) return true;
                int start = SpanStart(At, false);
                Search(Text.Slice(start, SpanEnd(At, false) - start), action == "search-word-back", n, start);
                return true;
            default: return false;
        }
        preferred = -1;
        Move(to, inclusive, lines);
        return true;
    }

    // Motions address positions. Operators turn the same motion into an
    // exclusive, inclusive or linewise range, in either direction.
    private void Move(int to, bool inclusive = false, bool lines = false)
    {
        if (op == null) { At = to; Clamp(); return; }
        int lo = Math.Min(At, to), hi = Math.Max(At, to);
        if (lines) (lo, hi) = Lines(Text.LineAt(lo), Text.LineAt(hi));
        else if (inclusive) hi = Forward(hi);
        Operate(op, lo, hi, lines);
    }

    private static bool IsKeyword(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool IsPunctuation(char c) => !char.IsWhiteSpace(c) && !IsKeyword(c);

    private int Kind(int at, bool large)
    {
        if (at < 0 || at >= Text.Length) return -1;
        char c = Text[at];
        return char.IsWhiteSpace(c) ? 0 : large || IsKeyword(c) ? 1 : 2;
    }

    private int SpanStart(int at, bool large)
    {
        int kind = Kind(at, large);
        while (at > 0 && Kind(at - 1, large) == kind) at--;
        return at;
    }

    private int SpanEnd(int at, bool large)
    {
        int kind = Kind(at, large);
        while (at < Text.Length && Kind(at, large) == kind) at++;
        return at;
    }

    private int NextWord(int at, bool large)
    {
        if (Kind(at, large) > 0) at = SpanEnd(at, large);
        while (Kind(at, large) == 0) at++;
        return at;
    }

    private int PreviousWord(int at, bool large)
    {
        while (at > 0 && Kind(at - 1, large) == 0) at--;
        return at > 0 ? SpanStart(at - 1, large) : 0;
    }

    private int WordEnd(int at, bool large)
    {
        at = Forward(at);
        while (Kind(at, large) == 0) at++;
        return Back(SpanEnd(at, large));
    }

    private void Object(char key, bool around)
    {
        if (Pane.Markdown)
        {
            if (key is 'w' or 'W' && Pane.ReadingWord(key == 'W', around, Count) is { } word)
            {
                anchor = word.Start;
                At = word.End;
                lineVisual = false;
            }
            return;
        }
        if (At == Text.Length) return;
        int lo = At, hi = At;
        if (key is 'w' or 'W' && At < Text.Length)
        {
            bool large = key == 'W';
            lo = Math.Max(Start, SpanStart(At, large));
            hi = Math.Min(End, SpanEnd(At, large));
            for (int i = 1; i < Count && hi < Text.Length; i++)
                hi = SpanEnd(NextWord(hi, large), large);
            if (around)
            {
                int end = hi;
                while (hi < Text.Length && Text[hi] is ' ' or '\t') hi++;
                if (hi == end) while (lo > Start && Text[lo - 1] is ' ' or '\t') lo--;
            }
        }
        else
        {
            char open = key switch { ')' or 'b' => '(', ']' => '[', '}' or 'B' => '{', _ => key };
            if (open is '"' or '\'')
            {
                while (lo >= Start && Text[lo] != open) lo--;
                if (lo < Start) return;
                hi = lo + 1;
                while (hi < End && Text[hi] != open) hi++;
                if (hi == End) return;
            }
            else if (open is '(' or '[' or '{')
            {
                lo = Math.Min(lo, Text.Length - 1);
                for (; lo >= 0; lo--)
                    if (Text[lo] == open && (hi = Pane.Mate(lo)) >= At) break;
                if (lo < 0) return;
            }
            else return;
            if (around) hi++;
            else lo++;
        }
        if (op != null) Operate(op, lo, hi);
        else if (Visual && hi > lo)
        {
            lineVisual = false;
            anchor = lo;
            At = Back(hi);
        }
    }

    private void FindChar(string action, char key)
    {
        int step = action.EndsWith("back", StringComparison.Ordinal) ? -1 : 1;
        int p = At, start = Start, end = End;
        for (int i = 0; i < Count; i++)
        {
            do p += step; while (p >= start && p < end && Text[p] != key);
            if (p < start || p >= end) { Message = "Character not found"; return; }
        }
        if (action.StartsWith("till", StringComparison.Ordinal)) p -= step;
        preferred = -1;
        Move(p, true);
    }

    private int FindWrapped(int from, bool reverse)
    {
        int found = Text.Find(pattern, from, reverse, ignoreCase, continuesWord);
        return found >= 0 ? found :
            Text.Find(pattern, reverse ? Text.Length : 0, reverse, ignoreCase, continuesWord);
    }

    private void SelectMatch(bool reverse, int n)
    {
        if (pattern.Length == 0) { Message = "No previous search"; return; }
        // Include a match containing the cursor. In Visual mode another gn
        // extends the selection once the caret reaches the far edge.
        int length = pattern.Length;
        int start = FindWrapped(reverse ? At : At - length + 1, reverse);
        if (start < 0) { Message = "Pattern not found"; return; }
        if (Visual && At == (reverse ? start : Back(start + length))) n++;
        for (int i = 1; i < n; i++)
        {
            int next = FindWrapped(start + (reverse ? -length : length), reverse);
            if (next == start) break;
            start = next;
        }
        preferred = -1;
        if (op != null)
        {
            if (op == "yank") At = start;
            Operate(op, start, start + length);
            return;
        }
        int last = Back(start + length);
        if (!Visual) anchor = reverse ? last : start;
        lineVisual = false;
        At = reverse ? start : last;
    }

    private void Search(string value, bool reverse, int n, int? wordStart = null)
    {
        if (value.Length != 0)
        {
            pattern = value;
            backward = reverse;
            continuesWord = wordStart == null ? null : IsKeyword(value[0]) ? IsKeyword : IsPunctuation;
        }
        if (pattern.Length == 0) { Message = "No previous search"; return; }
        // # must search before the current word even from inside it.
        int target = wordStart ?? At;
        for (int i = 0; i < n; i++)
        {
            int next = FindWrapped(target + (reverse ? -1 : 1), reverse);
            if (next < 0) { Message = "Pattern not found"; return; }
            if (next == target) break;
            target = next;
        }
        preferred = -1;
        if (op == null) { highlight = target; highlightEnd = target + pattern.Length; }
        Move(target);
    }
}
