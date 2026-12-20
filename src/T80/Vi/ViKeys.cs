namespace T80.Vi;

internal sealed partial class ViDesk
{
    private string prefix = "";
    private string? op, waiting;
    private int count, opCount;
    private char register = '"';
    private bool changed;
    private readonly List<string> command = [];
    private (string[] Keys, VisualExtent? Extent) repeat = ([], null);
    private readonly Dictionary<char, string[]> macros = [];
    private readonly List<string> recording = [];
    private char recorder, lastMacro;
    private int playbackDepth, playbackBudget;
    private int Count => (int)Math.Min(1_000_000L, (long)Math.Max(1, count) * Math.Max(1, opCount));

    private void EndCommand()
    {
        if (changed && command.Count > 0) repeat = (command.ToArray(), visualEdit);
        visualEdit = null;
        command.Clear();
        changed = false;
        waiting = op = null;
        prefix = "";
        count = opCount = 0;
        register = '"';
    }

    private void Feed(string token)
    {
        if (prompt != null) { PromptKey(prompt, token); return; }
        if (historyWindow != null && !insert && !Visual && waiting == null && prefix.Length == 0 &&
            token is "<Esc>" or "<CR>" or "q")
        {
            if (token == "<CR>") AcceptHistory();
            else CloseHistory();
            return;
        }
        if (recorder != 0 && playbackDepth == 0) recording.Add(token);
        command.Add(token);

        if (Pane.Markdown && Visual && token == "<C-c>")
        {
            register = '+';
            YankReading();
            EndCommand();
            return;
        }
        if (Pane.Markdown && token is "<Esc>" or "q")
        {
            if (!Visual && prefix == "" && count == 0)
            {
                if (Doc.IsAnswer && !Doc.Dirty && Doc.Path == null && Panes.All.Count > 1) Quit(false, false);
                else Pane.ShowSource(reveal: false);
            }
            Normal();
            return;
        }
        if (token == "<Esc>") { Normal(); return; }
        if (insert) { InsertKey(token); return; }
        if (token[0] == '\0')
        {
            EndCommand();
            if (Pane.Markdown) return;
            command.Add(token);
            if (Visual) PutVisual(new Clip(token[1..], false), 1, literal: true);
            else Edit(At, At, token[1..], At + token.Length - 2);
            Complete();
            return;
        }
        if (waiting != null)
        {
            string pending = waiting;
            waiting = null;
            // q and @ normally take a register. Their Lisp-defined
            // two-key bindings take precedence for the history commands.
            string? chord = pending switch { "record" => "q", "play" => "@", _ => null };
            if (chord != null && token.Length == 1 && map.Key(chord + token) is { } bound)
                Run(bound, Count);
            else if (token.Length == 1) Argument(pending, token[0]);
            if (pending == "register" && token.Length == 1) return;
            Complete();
            return;
        }
        if (prefix == "" && token.Length == 1 && char.IsAsciiDigit(token[0]) && (token != "0" || count != 0))
        {
            count = Math.Min(1_000_000, count * 10 + token[0] - '0');
            return;
        }

        if (shifted && prefix is "" or "<C-w>")
            token = token switch { "j" => "h", "k" => "j", "l" => "k", ";" => "l", _ => token };
        string sequence = prefix + token;
        string? action = map.Key(sequence) ?? Special(sequence);
        if (action == null && map.Prefix(sequence)) { prefix = sequence; return; }
        prefix = "";
        if (action == null) { EndCommand(); return; }
        if (token == "<F5>" && action == "source" && MarkdownSource) action = "markdown-cell";
        if (Pane.Markdown && ReadKey(action)) { EndCommand(); return; }

        if ((op != null || Visual) && action is "insert" or "append")
        {
            waiting = action == "insert" ? "inside" : "around";
            return;
        }
        if (action is "delete" or "change" or "yank")
        {
            if (Visual)
            {
                var (lo, hi) = Selection();
                Operate(action, lo, hi, lineVisual);
            }
            else if (op == null)
            {
                op = action;
                opCount = count;
                count = 0;
                return;
            }
            else if (op == action) LineCommand(action, Count);
            else EndCommand();
        }
        else if (action is "find" or "find-back" or "till" or "till-back") waiting = action;
        else if (action is "search" or "search-back") BeginPrompt(action == "search" ? "/" : "?");
        else if (!Motion(action, Count) && op == null) Run(action, Count);
        Complete();
    }

    // Reading motions address visible glyphs. Editing actions never reach
    // the source command dispatcher while the page is formatted.
    private bool ReadKey(string action)
    {
        int rows = Pane.Rows;
        long step = action switch
        {
            "up" or "screen-up" => -1,
            "down" or "screen-down" => 1,
            "page-up" => -Math.Max(1, rows - 2),
            "page-down" => Math.Max(1, rows - 2),
            "half-up" => -Math.Max(1, rows / 2),
            "half-down" => Math.Max(1, rows / 2),
            _ => 0
        };
        if (step != 0 || (count == 0 && action is "top" or "bottom") ||
            action is "left" or "right" or "home" or "end" or "first" or "word" or "WORD" or
                "end-word" or "end-WORD" or "back-word" or "back-WORD" or "visual" or "visual-line")
        {
            Pane.ReadingMotion(action, Count, (int)Math.Clamp(step * Count, int.MinValue, int.MaxValue),
                Visual, ref preferred);
            if (action is "visual" or "visual-line") Run(action, Count);
        }
        else if (action == "yank" && Visual) YankReading();
        else if (Visual && action is "insert" or "append") return false;
        else if (action is "register" or "select-match" or "select-match-back" or
            "markdown" or "markdown-cell" or "ex" or "top" or "bottom" or "next" or "prev" or "search" or
            "search-back" or "focus-left" or "focus-right" or "focus-up" or "focus-down" or
            "cycle" or "reverse-cycle" or "only" or "quit" or "split" or "vsplit" or "center") return false;
        return true;
    }

    private void YankReading()
    {
        var (start, value) = Pane.CopyReading(new(anchor, At, lineVisual));
        if (value.Length != 0) Store(new Clip(value, lineVisual), yank: true);
        anchor = preferred = -1;
        At = start;
    }

    private void Complete()
    {
        if (insert || prompt != null || waiting != null) return;
        Clamp();
        EndCommand();
    }

    private static string? Special(string token) => token switch
    {
        "<Left>" or "<BS>" => "left", "<Right>" => "right",
        "<Down>" => "screen-down", "<Up>" => "screen-up", "<CR>" => "down",
        "<Home>" => "home", "<End>" => "end",
        "<PageUp>" => "page-up", "<PageDown>" => "page-down",
        "<Del>" => "delete-char", "<F5>" => "source", "<C-Enter>" => "eval",
        _ => null
    };

    private void Run(string action, int n)
    {
        preferred = -1;
        switch (action)
        {
            case "ex": BeginPrompt(":"); return;
            case "insert": case "append": case "insert-first": case "append-end":
            case "open-below": case "open-above": BeginInsert(action); return;
            case "delete-char": case "delete-back": case "substitute-char":
            case "delete-end": case "change-end":
                if (Visual)
                {
                    var (lo, hi) = Selection();
                    Operate(action is "change-end" or "substitute-char" ? "change" : "delete", lo, hi, lineVisual);
                }
                else if (action == "delete-back") Operate("delete", Step(At, -n, Start, End), At);
                else if (action is "delete-end" or "change-end")
                    Operate(action == "delete-end" ? "delete" : "change", At, Text.End(Math.Min(Last, Line + n - 1)));
                else Operate(action == "substitute-char" ? "change" : "delete", At, Step(At, n, Start, End));
                return;
            case "change-line": case "yank-line": LineCommand(action == "change-line" ? "change" : "yank", n); return;
            case "put": case "put-before": Put(action == "put-before", n); return;
            case "join-lines": Join(n); return;
            case "toggle-case": ToggleCase(n); return;
            case "visual": case "visual-line":
                bool lines = action == "visual-line";
                if (Visual && lines == lineVisual) anchor = -1;
                else { if (!Visual) anchor = At; lineVisual = lines; }
                return;
            case "register": case "play": case "replace-char": waiting = action; return;
            case "record":
                if (playbackDepth != 0) return;
                if (recorder == 0) waiting = "record";
                else
                {
                    recording.RemoveAt(recording.Count - 1);
                    macros[recorder] = recording.ToArray();
                    recording.Clear();
                    recorder = '\0';
                }
                return;
            case "repeat": Play(repeat.Keys, n, repeat.Extent); return;
            case "center": Pane.Center(); return;
            default: Execute(action, "", false); return;
        }
    }

    private void Argument(string pending, char key)
    {
        switch (pending)
        {
            case "register": register = key; break;
            case "record": recorder = key; recording.Clear(); break;
            case "play":
                if (key == '@') key = lastMacro;
                if (macros.TryGetValue(key, out var keys)) { lastMacro = key; Play(keys, Count); }
                else Message = "Empty macro";
                break;
            case "replace-char":
                var (lo, hi) = Visual ? Selection() : (At, Step(At, Count, Start, End));
                FinishSelection();
                if (hi > lo)
                {
                    var value = new System.Text.StringBuilder(hi - lo);
                    for (int at = lo; at < hi; at = Forward(at))
                        value.Append(Text[at] == '\n' ? '\n' : key);
                    Edit(lo, hi, value.ToString(), lo + value.Length - 1);
                }
                break;
            case "inside": case "around": Object(key, pending == "around"); break;
            default: FindChar(pending, key); break;
        }
    }

    private void Play(string[] keys, int n, VisualExtent? extent = null)
    {
        EndCommand();
        if (keys.Length == 0) return;
        if (playbackDepth >= 32) throw new InvalidDataException("Recursive macro");
        playbackDepth++;
        try
        {
            for (int i = 0; i < n; i++)
            {
                if (extent is { } size) Reselect(size);
                foreach (string key in keys)
                {
                    if (!Visible) return;
                    if (--playbackBudget < 0) throw new InvalidDataException("Macro limit");
                    Feed(key);
                    if (Message != null) return;
                }
            }
        }
        finally { playbackDepth--; }
    }
}
