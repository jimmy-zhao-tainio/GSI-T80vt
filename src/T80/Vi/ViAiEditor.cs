using System.Runtime.InteropServices;
using System.Text;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    // Set only while synchronously dispatching an operator action. Real
    // input remains independent even while a command awaits the Lisp worker.
    private CancellationToken? operatorToken;

    private string EditorState()
    {
        var state = new StringBuilder();
        if (Matrix is { } view)
        {
            state.Append("Matrix ").AppendLine(view.Describe());
            state.Append("X ").Append(view.Column.Path).Append(':').Append(view.Column.Line).AppendLine();
            state.Append("Y ").Append(view.Row.Path).Append(':').Append(view.Row.Line).AppendLine();
        }
        else if (Boundary is { } history)
        {
            state.AppendLine(history.Describe()).AppendLine(history.Selected);
            if (history.Use != null || history.Map != null)
            {
                var x = history.Primary;
                state.AppendLine($"X {x.Revision} {x.Use.Path}:{x.Use.Line}:{x.Use.Column}");
            }
            if (history.Secondary is { } y) state.AppendLine($"Y {y.Revision} {y.Use.Path}:{y.Use.Line}:{y.Use.Column}");
        }
        else if (Coupling is { } changes)
            state.AppendLine(changes.Describe()).AppendLine(changes.Selected);
        else if (Field is { } chart)
        {
            state.Append("Observations ").AppendLine(chart.Describe());
            state.AppendLine(chart.Selected);
            var (first, second) = chart.Targets();
            if (first != null) state.Append("X ").Append(first.Path).Append(':').Append(first.Line).AppendLine();
            if (second != null) state.Append("Y ").Append(second.Path).Append(':').Append(second.Line).AppendLine();
        }
        else if (ScanStatus != null) state.AppendLine(ScanStatus);
        string searches = SearchRefs();
        if (searches.Length > 0) state.Append("Searches ").AppendLine(searches);
        state.Append("Mode ").Append(insert ? "insert" : Visual ? "visual" : "normal")
            .Append(", ").Append(statusLine ? "statusline" : "nostatusline")
            .Append(", ").Append(shifted ? "jkl;" : "hjkl").AppendLine();
        int i = 0;
        foreach (var pane in Panes.All)
        {
            var doc = pane.Document;
            int line = doc.Text.LineAt(pane.Caret);
            state.Append("Pane ").Append(++i).Append(pane == Pane ? " active " : " ")
                .Append(pane.Markdown ? "markdown" : "source").Append(pane.SoftWrap ? " wrap" : " nowrap")
                .Append(" buffer ").Append(doc.Id).Append(' ')
                .Append(Path.GetFileName(doc.Path) ?? (doc.IsAnswer ? "[ai]" : "[scratch]"))
                .Append(doc.Dirty ? " modified" : " clean")
                .Append(" line ").Append(line + 1).Append('/').Append(doc.Text.Lines)
                .Append(" point ").Append(pane.Caret).Append(" top ").Append(pane.Top + 1)
                .Append(" at ").Append(pane.Bounds.X).Append(',').Append(pane.Bounds.Y)
                .Append(' ').Append(pane.WholeColumns).Append('x').Append(pane.Rows);
            if (doc.Status != null) state.Append(" status ").Append(doc.Status);
            state.AppendLine();
        }
        if (Message != null) state.Append("Message ").AppendLine(Message);
        return state.ToString();
    }

    private static bool SearchVisitsEditor(string value)
    {
        if (value.Length is 0 or > 8192 || value.AsSpan().ContainsAny('\0', '\r', '\n'))
            throw new IOException("Invalid search input");
        return value.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() switch
        {
            "status" or "page" or "inspect" or "members" or "dismiss" or "undo" or "cancel" or "release" => false,
            "visit" => true,
            _ => throw new IOException("Unknown search command")
        };
    }

    private Func<Task> PrepareEditorAction(string operation, string value, CancellationToken token)
    {
        if (value.Length is 0 or > 8192 || value.Contains('\0')) throw new IOException("Invalid editor input");
        switch (operation)
        {
            case "focus":
                if (Correlating) throw new IOException("Leave the matrix before focusing a pane");
                if (!int.TryParse(value, out int index) || index < 1 || index > Panes.All.Count)
                    throw new IOException("No such pane");
                return () => Dispatch(() =>
                {
                    Normal();
                    Panes.Activate(Panes.All[index - 1]);
                });
            case "ex":
                if (Correlating && !HistoryDisplay) throw new IOException("Leave the matrix before running Ex commands");
                string line = value.TrimStart();
                if (line.StartsWith(':')) line = line[1..].TrimStart();
                if (line.Length == 0 || line.Contains('\n') || line.Contains('\r'))
                    throw new IOException("Expected one Ex command");
                return () => Dispatch(() =>
                {
                    if (insert || prompt != null) Normal();
                    Ex(line);
                    EndCommand();
                });
            case "keys":
                var tokens = KeySequence(value).ToArray();
                return async () =>
                {
                    long start = epoch;
                    foreach (var key in tokens)
                    {
                        if (epoch != start) throw new IOException("Editor changed during AI request");
                        if (!Visible) break;
                        await Dispatch(() => DispatchKey(key));
                    }
                    if (epoch == start && Visible && (prompt != null || prefix != "" || waiting != null || op != null || count != 0))
                    {
                        Normal();
                        throw new IOException("Incomplete editor key sequence");
                    }
                };
            default: throw new IOException("Unknown editor operation");
        }

        async Task Dispatch(Action action)
        {
            token.ThrowIfCancellationRequested();
            Message = null;
            var before = Pending;
            var scanBefore = ScanPending;
            try
            {
                operatorToken = token;
                action();
            }
            catch (Exception ex) when (FileError(ex) || ex is ExternalException)
            {
                Normal();
                throw new IOException(ex.Message, ex);
            }
            finally { operatorToken = null; }
            if (Pending != before) await Pending;
            if (ScanPending != scanBefore) await ScanPending.WaitAsync(token);
            token.ThrowIfCancellationRequested();
        }
    }

    private static IEnumerable<string> KeySequence(string keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            char c = keys[i];
            if (c == '<' && keys.IndexOf('>', i + 1) is int end && end > i && end - i <= 12)
            {
                string name = keys[i..(end + 1)];
                string? key = name switch
                {
                    "<Space>" => " ", "<lt>" => "<", "<Enter>" => "<CR>",
                    "<Esc>" or "<CR>" or "<Tab>" or "<Left>" or "<Right>" or "<Up>" or "<Down>" or
                    "<Home>" or "<End>" or "<BS>" or "<Del>" or "<PageUp>" or "<PageDown>" or "<C-Enter>" => name,
                    ['<', 'C', '-', var ch, '>'] when char.IsAsciiLetter(ch) => $"<C-{char.ToLowerInvariant(ch)}>",
                    _ when name.StartsWith("<F") && int.TryParse(name.AsSpan(2, name.Length - 3), out int n)
                        && n is >= 1 and <= 12 => name,
                    _ => null
                };
                if (key != null)
                {
                    yield return key;
                    i = end;
                    continue;
                }
            }
            if (c == '\r' && i + 1 < keys.Length && keys[i + 1] == '\n') i++;
            yield return c switch
            {
                '\r' or '\n' => "<CR>", '\t' => "<Tab>", '\e' => "<Esc>", '\b' => "<BS>",
                _ when char.IsControl(c) => throw new IOException("Unexpected control key"),
                _ => c.ToString()
            };
        }
    }
}
