namespace T80.Terminal;

// Text uses WM_CHAR so the active keyboard layout, dead keys and AltGr are
// handled by Windows. Only keys without an unambiguous text form land here.
internal static class KeyEncoder
{
    internal static string? Encode(Keys keys, bool applicationCursor)
    {
        Keys key = keys & Keys.KeyCode;
        bool shift = keys.HasFlag(Keys.Shift);
        bool ctrl = keys.HasFlag(Keys.Control);
        bool alt = keys.HasFlag(Keys.Alt);
        int mod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
        string prefix = alt ? "\x1b" : "";

        string Cursor(char code, bool ss3) => mod != 1 ? $"\x1b[1;{mod}{code}"
            : ss3 ? $"\x1bO{code}" : $"\x1b[{code}";
        string Special(int n) => mod == 1 ? $"\x1b[{n}~" : $"\x1b[{n};{mod}~";
        if (ctrl && !alt && key >= Keys.A && key <= Keys.Z)
            return ((char)(key - Keys.A + 1)).ToString();
        return key switch
        {
            Keys.Up => Cursor('A', applicationCursor),
            Keys.Down => Cursor('B', applicationCursor),
            Keys.Right => Cursor('C', applicationCursor),
            Keys.Left => Cursor('D', applicationCursor),
            Keys.Home => Cursor('H', applicationCursor),
            Keys.End => Cursor('F', applicationCursor),
            Keys.Insert => Special(2),
            Keys.Delete => Special(3),
            Keys.PageUp => Special(5),
            Keys.PageDown => Special(6),
            >= Keys.F1 and <= Keys.F4 => Cursor((char)('P' + key - Keys.F1), true),
            >= Keys.F5 and <= Keys.F12 => Special(new[] {15, 17, 18, 19, 20, 21, 23, 24}[key - Keys.F5]),
            Keys.Escape => "\x1b",
            Keys.Enter => prefix + "\r",
            Keys.Tab => shift ? "\x1b[Z" : "\t",
            Keys.Back => prefix + (ctrl ? "\b" : "\x7f"),
            Keys.Space when ctrl && !alt => "\0",
            _ => null
        };
    }

    internal static string Paste(string text, bool bracketed)
    {
        string clean = text.Replace("\0", "").Replace("\x1b", "").ReplaceLineEndings("\r");
        return bracketed ? "\x1b[200~" + clean + "\x1b[201~" : clean;
    }
}
