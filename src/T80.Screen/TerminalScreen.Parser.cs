using System.Text;

namespace T80.Screen;

public sealed partial class TerminalScreen
{
    private enum State { Text, Escape, Intermediate, Csi, DiscardCsi, Osc, DiscardOsc, IgnoreString }
    private State state;
    private readonly StringBuilder sequence = new();
    private char highSurrogate, intermediate;
    private bool stringEscape;

    /// <summary>Load a chunk of decoded terminal output. A chunk may end anywhere in a character or sequence.</summary>
    public void Feed(ReadOnlySpan<char> text)
    {
        foreach (char ch in text)
        {
            if (state is State.Osc or State.DiscardOsc or State.IgnoreString)
            {
                ConsumeString(ch);
                continue;
            }

            if (highSurrogate != 0)
            {
                bool paired = Rune.TryCreate(highSurrogate, ch, out var rune);
                highSurrogate = '\0';
                Print(paired ? rune : Rune.ReplacementChar);
                if (paired) continue;
            }

            if (ch < ' ' || ch is >= '\x7F' and <= '\x9F')
            {
                Control(ch);
                continue;
            }

            switch (state)
            {
                case State.Text:
                    if (char.IsHighSurrogate(ch)) highSurrogate = ch;
                    else Print(char.IsLowSurrogate(ch) ? Rune.ReplacementChar : new Rune(ch));
                    break;
                case State.Escape:
                    Escape(ch);
                    break;
                case State.Intermediate:
                    if (ch is >= ' ' and <= '/')
                        intermediate = '\0'; // Unsupported multi-byte designation, still consume the final.
                    else
                    {
                        if (intermediate == '(') graphics0 = ch == '0';
                        if (intermediate == ')') graphics1 = ch == '0';
                        if (intermediate == '#' && ch == '8')
                            foreach (var line in page.Lines) Array.Fill(line, new Cell("E"));
                        state = State.Text;
                    }
                    break;
                case State.Csi:
                case State.DiscardCsi:
                    if (ch is >= '@' and <= '~')
                    {
                        bool dispatch = state == State.Csi;
                        state = State.Text;
                        if (dispatch) Csi(sequence.ToString(), ch);
                    }
                    else if (sequence.Length < 4096) sequence.Append(ch);
                    else state = State.DiscardCsi;
                    break;
            }
        }
    }

    private void Control(char ch)
    {
        switch (ch)
        {
            case '\b': MoveTo(page.X - 1, page.Y); break;
            case '\t': Tab(1); break;
            case '\n': case '\v': case '\f': case '\x84': Index(); break;
            case '\r': MoveTo(0, page.Y); break;
            case '\x0E': shiftOut = true; break;
            case '\x0F': shiftOut = false; break;
            case '\x18': case '\x1A': case '\x9C': state = State.Text; break;
            case '\x1B': state = State.Escape; break;
            case '\x85': MoveTo(0, page.Y); Index(); break;
            case '\x88': tabStops.Add(page.X); break;
            case '\x8D': Index(reverse: true); break;
            case '\x9B': Begin(State.Csi); break;
            case '\x9D': Begin(State.Osc); break;
            case '\x90': case '\x98': case '\x9E': case '\x9F': Begin(State.IgnoreString); break;
        }
    }

    private void Escape(char ch)
    {
        state = State.Text;
        switch (ch)
        {
            case '[': Begin(State.Csi); break;
            case ']': Begin(State.Osc); break;
            case 'P': case 'X': case '^': case '_': Begin(State.IgnoreString); break;
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': Index(); break;
            case 'E': MoveTo(0, page.Y); Index(); break;
            case 'H': tabStops.Add(page.X); break;
            case 'M': Index(reverse: true); break;
            case 'Z': Reply?.Invoke("\x1B[?1;2c"); break;
            case 'c': Reset(); lastRune = default; break;
            case >= ' ' and <= '/': intermediate = ch; state = State.Intermediate; break;
        }
    }

    private void Begin(State next)
    {
        sequence.Clear();
        stringEscape = false;
        state = next;
    }

    private void ConsumeString(char ch)
    {
        if (ch is '\x18' or '\x1A')
        {
            state = State.Text;
            return;
        }
        if (ch == '\x9C' || (stringEscape && ch == '\\') || (state != State.IgnoreString && ch == '\a'))
        {
            bool osc = state == State.Osc;
            state = State.Text;
            if (osc) Osc?.Invoke(sequence.ToString());
            return;
        }

        // DCS, SOS, PM and APC bodies stay invisible even if split across reads.
        // Discard oversized OSC bodies through their terminator rather than leaking text.
        if (state == State.Osc)
        {
            if (stringEscape) sequence.Append('\x1B');
            if (ch != '\x1B') sequence.Append(ch);
            if (sequence.Length > 1024 * 1024) state = State.DiscardOsc;
        }
        stringEscape = ch == '\x1B';
    }

    private void Csi(string data, char command)
    {
        char prefix = data.Length != 0 && data[0] is '?' or '>' or '=' or '<' ? data[0] : '\0';
        if (command == 'm' && prefix == '\0')
        {
            Rendition(data);
            return;
        }

        var args = data.AsSpan(prefix == '\0' ? 0 : 1);
        bool reportMode = command == 'p' && args.EndsWith("$");
        if (reportMode) args = args[..^1];
        Span<int> values = stackalloc int[64];
        int n = 0, number = 0;
        foreach (char c in args)
        {
            if (c is >= '0' and <= '9')
                number = Math.Min(65535, number * 10 + c - '0');
            else if (c == ';' && n < values.Length - 1)
            {
                values[n++] = number;
                number = 0;
            }
            else return;
        }
        values[n++] = number;
        int first = values[0], count = Math.Max(1, first);
        int second = n > 1 ? values[1] : 0;

        if (command == 'c' && first == 0)
        {
            if (prefix == '\0') Reply?.Invoke("\x1B[?1;2c");
            if (prefix == '>') Reply?.Invoke("\x1B[>0;1;0c");
            return;
        }
        if (prefix is not ('\0' or '?')) return;
        bool dec = prefix == '?';
        if (reportMode)
        {
            int status = Mode(dec, first) switch { true => 1, false => 2, null => 0 };
            Reply?.Invoke($"\x1B[{(dec ? "?" : "")}{first};{status}$y");
            return;
        }
        switch (command)
        {
            case 'h': case 'l':
                foreach (int value in values[..n]) SetMode(dec, value, command == 'h');
                return;
            case 'n' when first == 6:
                Reply?.Invoke($"\x1B[{(dec ? "?" : "")}{page.Y - OriginRow + 1};{page.X + 1}R");
                return;
            case 'n' when first == 5 && !dec: Reply?.Invoke("\x1B[0n"); return;
            case 'J': ClearDisplay(first); return;
            case 'K': EraseLine(first); return;
        }
        if (dec) return;

        switch (command)
        {
            case 'A': MoveRows(-count); break;
            case 'B': case 'e': MoveRows(count); break;
            case 'C': case 'a': MoveTo(page.X + count, page.Y); break;
            case 'D': MoveTo(page.X - count, page.Y); break;
            case 'E': MoveRows(count, carriageReturn: true); break;
            case 'F': MoveRows(-count, carriageReturn: true); break;
            case 'G': case '\x60': MoveTo(count - 1, page.Y); break;
            case 'H': case 'f': MoveTo(Math.Max(second - 1, 0), OriginRow + count - 1); break;
            case 'd': MoveTo(page.X, OriginRow + count - 1); break;
            case 'I': Tab(count); break;
            case 'Z': Tab(count, -1); break;
            case 'g' when first == 0: tabStops.Remove(page.X); break;
            case 'g' when first == 3: tabStops.Clear(); break;
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 'r':
                int bottom = second == 0 ? Rows : Math.Min(second, Rows);
                if (count < bottom)
                {
                    page.Top = count - 1;
                    page.Bottom = bottom - 1;
                    MoveTo(0, OriginRow);
                }
                break;
            case 'S': case 'T':
                Scroll(page.Top, page.Bottom, count, command == 'S', allowHistory: true);
                page.PendingWrap = false;
                break;
            case 'L': case 'M':
                if (page.Y >= page.Top && page.Y <= page.Bottom)
                {
                    Scroll(page.Y, page.Bottom, count, command == 'M', allowHistory: false);
                    MoveTo(0, page.Y);
                }
                break;
            case '@': EditCells(count, insert: true); break;
            case 'P': EditCells(count, insert: false); break;
            case 'X': Erase(page.Y, page.X, Math.Min(Columns, page.X + count)); break;
            case 'b' when lastRune.Value != 0:
                for (int i = 0; i < count; i++) Print(lastRune);
                break;
            case 't' when first == 18: Reply?.Invoke($"\x1B[8;{Rows};{Columns}t"); break;
        }
    }

    private bool? Mode(bool dec, int mode) => (dec, mode) switch
    {
        (false, 4) => page.Insert,
        (true, 1) => ApplicationCursorKeys,
        (true, 6) => page.Origin,
        (true, 7) => page.Wrap,
        (true, 25) => CursorVisible,
        (true, 47 or 1047 or 1049) => AlternateScreen,
        (true, 2004) => BracketedPaste,
        _ => null
    };

    private void SetMode(bool dec, int mode, bool enabled)
    {
        switch (dec, mode)
        {
            case (false, 4): page.Insert = enabled; break;
            case (true, 1): ApplicationCursorKeys = enabled; break;
            case (true, 6): page.Origin = enabled; MoveTo(0, OriginRow); break;
            case (true, 7): page.Wrap = enabled; page.PendingWrap = false; break;
            case (true, 25):
                CursorVisible = enabled;
                if (enabled && !AlternateScreen) CursorShown?.Invoke();
                break;
            case (true, 47 or 1047 or 1049):
                if (enabled != AlternateScreen) page = enabled ? new Page(Columns, Rows) : primary;
                break;
            case (true, 1048):
                if (enabled) SaveCursor(); else RestoreCursor();
                break;
            case (true, 2004): BracketedPaste = enabled; break;
        }
    }
}
