using System.Runtime.InteropServices;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private readonly record struct Clip(string Text, bool Lines);
    private readonly record struct VisualExtent(bool Linewise, int LineDelta, int Steps);
    private VisualExtent? visualEdit;
    private readonly Dictionary<char, Clip> registers = [];
    private int insertOrigin;

    // Indices in the rope are UTF-16. A card glyph can stand for a pair.
    private int Forward(int at) => at >= Text.Length ? Text.Length :
        at + (at + 1 < Text.Length && char.IsSurrogatePair(Text[at], Text[at + 1]) ? 2 : 1);

    private int Back(int at) => at <= 0 ? 0 :
        at - (at >= 2 && char.IsSurrogatePair(Text[at - 2], Text[at - 1]) ? 2 : 1);

    private int Step(int at, int n, int min, int max)
    {
        while (n > 0 && at < max) { at = Forward(at); n--; }
        while (n < 0 && at > min) { at = Back(at); n++; }
        return at;
    }

    private void Edit(int lo, int hi, string value, int caret)
    {
        long revision = Doc.Revision;
        Doc.Replace(lo, hi - lo, value, insert ? insertOrigin : At, caret, changed);
        changed |= Doc.Revision != revision;
        At = caret;
        preferred = -1;
        highlight = highlightEnd = -1;
    }

    private void BeginInsert(string action)
    {
        anchor = -1;
        insertOrigin = At;
        insert = true;
        switch (action)
        {
            case "insert-first": At = First(Line); break;
            case "append": At = Math.Min(End, Forward(At)); break;
            case "append-end": At = End; break;
            case "open-above": Edit(Start, Start, "\n", Start); break;
            case "open-below": Edit(End, End, "\n", End + 1); break;
        }
    }

    private void InsertKey(string token)
    {
        string? value = token switch
        {
            "<BS>" or "<Del>" => "",
            "<CR>" => "\n", "<Tab>" => "\t",
            _ when token[0] == '\0' => token[1..],
            _ when token.Length == 1 => token,
            _ => null
        };
        if (value != null)
        {
            int lo = token == "<BS>" ? Back(At) : At;
            Edit(lo, token == "<Del>" ? Forward(At) : At, value, lo + value.Length);
            return;
        }
        switch (token)
        {
            case "<Left>": At = Back(At); preferred = -1; break;
            case "<Right>": At = Forward(At); preferred = -1; break;
            case "<Home>": At = Start; preferred = -1; break;
            case "<End>": At = End; preferred = -1; break;
            case "<Up>": case "<Down>": case "<PageUp>": case "<PageDown>":
                Motion(Special(token)!, 1); break;
        }
    }

    private (int Start, int End) Lines(int first, int last) =>
        (Text.Start(first), Math.Min(Text.Length, Text.End(last) + 1));

    // Dot repeats the extent from the new cursor, independent of how the
    // selection was made. Count whole characters, never UTF-16 halves.
    private void FinishSelection()
    {
        if (!Visual) return;
        if (visualEdit == null)
        {
            int lo = Math.Min(anchor, At), hi = Math.Max(anchor, At);
            int last = Text.LineAt(hi), delta = last - Text.LineAt(lo);
            int steps = 0;
            if (!lineVisual)
                for (int i = delta == 0 ? lo : Text.Start(last); i < hi; i = Forward(i)) steps++;
            visualEdit = new VisualExtent(lineVisual, delta, steps);
        }
        anchor = -1;
    }

    private void Reselect(VisualExtent size)
    {
        visualEdit = size; // Clipping at an edge must not shrink a later repeat.
        lineVisual = size.Linewise;
        int last = Math.Min(Last, Line + size.LineDelta);
        int start = last == Line ? At : Text.Start(last);
        anchor = lineVisual ? start : Step(start, size.Steps, start, Back(Text.End(last)));
    }

    private void LineCommand(string action, int n)
    {
        var (lo, hi) = Lines(Line, Math.Min(Last, Line + n - 1));
        Operate(action, lo, hi, true);
    }

    internal Action<string>? CopyToClipboard { get; set; }
    private bool copyYanks = true;

    private void Store(Clip clip, bool yank)
    {
        if (register == '_') return;
        // An explicit clipboard operation must succeed before a delete.
        // Mirroring a plain yank is secondary to keeping the local copy.
        if (register is '+' or '*')
        {
            if (CopyToClipboard == null) throw new IOException("Windows clipboard unavailable.");
            CopyToClipboard(clip.Text.Replace("\n", "\r\n"));
        }
        registers[register] = registers['"'] = clip;
        if (!yank || register != '"') return;
        registers['0'] = clip;
        if (!copyYanks || CopyToClipboard == null) return;
        try { CopyToClipboard(clip.Text.Replace("\n", "\r\n")); }
        catch (ExternalException) { Message = "Yanked locally. Windows clipboard unavailable."; }
    }

    private void Operate(string action, int lo, int hi, bool lines = false)
    {
        bool visual = Visual;
        FinishSelection();
        if (hi > lo) Store(new Clip(Text.Slice(lo, hi - lo), lines), action == "yank");
        if (action == "yank") { if (visual) At = lo; return; }
        if (action == "change")
        {
            BeginInsert("insert");
            if (lines && hi > lo && Text[hi - 1] == '\n') hi--;
        }
        else if (lines && hi == Text.Length && lo > 0 && Text[hi - 1] != '\n')
        {
            // Removing the final unterminated line consumes its separator.
            lo--;
        }
        if (hi > lo) Edit(lo, hi, "", lo);
        else At = lo;
        if (!insert && lines)
        {
            Clamp();
            At = First(Line);
        }
    }

    private void Put(bool before, int n)
    {
        Clip clip;
        if (register is '+' or '*')
            clip = new Clip(Clipboard.GetText().ReplaceLineEndings("\n"), false);
        else if (!registers.TryGetValue(register, out clip)) { Message = "Empty register"; return; }
        if (clip.Text.Length == 0) return;
        if ((long)(clip.Text.Length + 1) * n > 128 * 1024 * 1024)
            throw new InvalidDataException("Put too large");
        if (Visual) PutVisual(clip, n);
        else if (clip.Lines)
        {
            string body = clip.Text.EndsWith('\n') ? clip.Text : clip.Text + "\n";
            string value = string.Concat(Enumerable.Repeat(body, n));
            int target = before ? Start : Math.Min(Text.Length, End + 1);
            if (!before && End == Text.Length && Text.Length != 0)
                Edit(target, target, "\n" + value[..^1], target + 1);
            else Edit(target, target, value, target);
            At = First(Line);
        }
        else
        {
            int target = before ? At : Math.Min(End, Forward(At));
            var value = string.Concat(Enumerable.Repeat(clip.Text, n));
            Edit(target, target, value, target + value.Length - 1);
        }
    }

    private void PutVisual(Clip clip, int n, bool literal = false)
    {
        var (lo, hi) = Selection();
        FinishSelection();
        string value;
        int caret = lo;
        if (lineVisual || clip.Lines)
        {
            string body = clip.Text.EndsWith('\n') ? clip.Text[..^1] : clip.Text;
            value = string.Join('\n', Enumerable.Repeat(body, n));
            if (lineVisual)
            {
                // Leave the destination separator in place, including its
                // original line ending. An unterminated last line stays so.
                if (hi > lo && Text[hi - 1] == '\n') hi--;
            }
            else
            {
                // A line register splits the unselected prefix and suffix.
                value = "\n" + value + "\n";
                caret++;
            }
        }
        else
        {
            value = string.Concat(Enumerable.Repeat(clip.Text, n));
            if (literal) caret += value.Length - 1;
        }
        Edit(lo, hi, value, caret);
    }

    private void Join(int n)
    {
        int first = Visual ? Text.LineAt(Math.Min(anchor, At)) : Line;
        int last = Visual ? Text.LineAt(Math.Max(anchor, At)) : Math.Min(Last, first + Math.Max(2, n) - 1);
        FinishSelection();
        for (int i = first; i < last; i++)
        {
            int lo = Text.End(first), hi = First(first + 1);
            string space = lo > Text.Start(first) && !char.IsWhiteSpace(Text[lo - 1]) &&
                           hi < Text.End(first + 1) && Text[hi] != ')' ? " " : "";
            Edit(lo, hi, space, lo);
        }
    }

    private void ToggleCase(int n)
    {
        var (lo, hi) = Visual ? Selection() : (At, Step(At, n, Start, End));
        int destination = Visual ? lo : hi;
        FinishSelection();
        var chars = Text.Slice(lo, hi - lo).ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            chars[i] = char.IsUpper(chars[i]) ? char.ToLowerInvariant(chars[i]) : char.ToUpperInvariant(chars[i]);
        Edit(lo, hi, new string(chars), destination);
    }
}
