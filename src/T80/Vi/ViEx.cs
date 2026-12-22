using System.Text;
using System.Text.RegularExpressions;
using T80.Lisp;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    internal Action<Result>? DisplayResult { get; set; }
    private readonly record struct Range(int Lo, int Hi);

    // Execution and completion share the same option spellings.
    private static readonly Dictionary<string, Action<ViDesk>> Options = new(StringComparer.Ordinal)
    {
        ["ic"] = v => v.ignoreCase = true, ["ignorecase"] = v => v.ignoreCase = true,
        ["noic"] = v => v.ignoreCase = false, ["noignorecase"] = v => v.ignoreCase = false,
        ["clipboard=unnamedplus"] = v => v.copyYanks = true, ["cb=unnamedplus"] = v => v.copyYanks = true,
        ["clipboard="] = v => v.copyYanks = false, ["cb="] = v => v.copyYanks = false,
        ["clipboard?"] = ClipboardStatus, ["cb?"] = ClipboardStatus,
        ["wrap"] = v => v.Pane.SoftWrap = true, ["nowrap"] = v => v.Pane.SoftWrap = false,
        ["wrap!"] = ToggleWrap, ["invwrap"] = ToggleWrap,
        ["statusline"] = v => v.statusLine = true, ["nostatusline"] = v => v.statusLine = false,
        ["statusline!"] = v => v.statusLine = !v.statusLine,
        ["jkl;"] = v => v.shifted = true, ["hjkl"] = v => v.shifted = false
    };

    private static void ClipboardStatus(ViDesk desk) =>
        desk.Message = desk.copyYanks ? "clipboard=unnamedplus" : "clipboard=";
    private static void ToggleWrap(ViDesk desk) => desk.Pane.SoftWrap = !desk.Pane.SoftWrap;

    private static string[] RuntimeFiles() =>
        Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.lisp")
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool AllowsRange(string action) =>
        action is "substitute" or "eval" or "lisp" or "ai" || action.StartsWith("lisp:", StringComparison.Ordinal);

    private static bool AllowsHistoryDisplay(string action) =>
        action is "runtime" or "source" or "eval" or "lisp" or "correlate-stop" ||
        action.StartsWith("lisp:interactive:", StringComparison.Ordinal);

    private static bool AllowsHistory(string action) =>
        action is "quit" or "force-quit" or "undo" or "redo" or "substitute" or "no-highlight";

    private static bool AllowsMarkdown(string action) =>
        action is not ("substitute" or "undo" or "redo" or "eval" or "eval-form" or "lisp" or "source" or "runtime")
        && !action.StartsWith("lisp:", StringComparison.Ordinal);

    private int CommandLength(string line)
    {
        int i = 0;
        while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] != '!')
        {
            if (i > 0 && !char.IsLetterOrDigit(line[i]) && line[i] != '-' &&
                map.Command(line[..i]) == "substitute") break;
            i++;
        }
        return i;
    }

    private void Ex(string line)
    {
        line = line.TrimStart();
        if (line.Length == 0) return;
        if (int.TryParse(line, out int number) && number > 0) { At = First(Math.Min(Last, number - 1)); return; }
        if (line == "$") { At = First(Last); return; }
        Range? range = null;
        if (line.StartsWith('%')) { range = new Range(0, Text.Length); line = line[1..].TrimStart(); }
        else if (Regex.Match(line, @"^(\d+)(?:,(\d+|\$))?") is { Success: true } match)
        {
            if (!int.TryParse(match.Groups[1].Value, out int from)) throw new IOException("Invalid range");
            string end = match.Groups[2].Value;
            int to = end == "$" ? Last + 1 : from;
            if (end.Length > 0 && end != "$" && !int.TryParse(end, out to)) throw new IOException("Invalid range");
            if (from < 1 || from > to || to > Last + 1) throw new IOException("Invalid range");
            range = new Range(Text.Start(from - 1), Text.End(to - 1));
            line = line[match.Length..].TrimStart();
        }
        int i = CommandLength(line);
        string name = line[..i];
        if (name.StartsWith('b') && name.Length > 1 && int.TryParse(name.AsSpan(1), out _) &&
            map.Command(name) == null) { name = "b"; i = 1; }
        var action = map.Command(name) ?? throw new IOException("Unknown command " + name);
        if (HistoryDisplay && !AllowsHistoryDisplay(action))
            throw new IOException("Leave the history display for this command");
        bool bang = i < line.Length && line[i] == '!' && action != "substitute";
        string arg = line[(bang ? i + 1 : i)..].TrimStart();
        if (range != null && !AllowsRange(action)) throw new IOException("Unexpected range");
        Execute(action, arg, bang, range);
    }

    private void Execute(string action, string arg, bool force, Range? range = null)
    {
        if (historyWindow != null)
        {
            if (action is "quit" or "force-quit") { CloseHistory(); return; }
            if (!AllowsHistory(action))
                throw new IOException("Command unavailable in history");
        }
        if (operatorToken.HasValue && action is "ai" or "ai-stop" or "ai-code")
            throw new IOException("Recursive AI command");
        if (Pane.Markdown && !AllowsMarkdown(action))
            throw new IOException("Markdown view is read-only");
        if (Visual && range == null)
        {
            var (lo, hi) = Selection();
            range = new Range(lo, hi);
        }
        anchor = preferred = -1;
        if (arg.Length > 0 && action is not ("history" or "edit" or "split" or "vsplit" or "write" or "write-quit" or
            "save-quit" or "set" or "substitute" or "buffer" or "eval" or "lisp" or "source" or "runtime" or "ai" or "correlate" or "correlate-visit") &&
            !action.StartsWith("lisp:interactive:", StringComparison.Ordinal))
            throw new IOException("Unexpected argument");
        switch (action)
        {
            case "history": HistoryCommand(arg, force); break;
            case "command-history": HistoryCommand(":", false); break;
            case "search-history": HistoryCommand("/", false); break;
            case "reverse-history": HistoryCommand("?", false); break;
            case "repeat-ex": RepeatEx(); break;
            case "correlate": Correlate(arg, force); break;
            case "correlate-stop": StopScan(); break;
            case "correlate-visit": VisitSearch(arg); break;
            case "ai": AskEditor(arg, range); break;
            case "ai-stop": aiRequest?.Cancel(); break;
            case "ai-code": ShowAiCode(); break;
            case "markdown-cell": RunCell(force); break;
            case "markdown":
                if (Pane.Markdown) Pane.ShowSource(reveal: false);
                else if (!Pane.ShowMarkdown()) Message = "Unable to display Markdown";
                break;
            case "markdown-split":
                Split("vsplit", "");
                if (!Pane.ShowMarkdown())
                {
                    Panes.Close();
                    Message = "Unable to display Markdown";
                }
                break;
            case "write": Save(arg, force); break;
            case "write-quit": case "save-quit":
                if (action == "write-quit" || Doc.Dirty || arg.Length != 0) Save(arg, force);
                Quit(false, false);
                break;
            case "write-all": case "write-all-quit":
                foreach (var b in buffers.Where(b => b.Dirty)) b.Save(force: force);
                if (action == "write-all-quit") Quit(true, false);
                break;
            case "quit": case "quit-all": case "force-quit":
                Quit(action == "quit-all", force || action == "force-quit");
                break;
            case "edit": case "new":
                EditFile(arg.Length == 0 ? null : arg, force, action == "new");
                break;
            case "buffers":
                Message = string.Join("  ", buffers.Select((d, i) =>
                    $"{i + 1}{(d == Doc ? "%" : "")}{(d.Dirty ? "+" : "")} {Path.GetFileName(d.Path) ?? d.HistoricalName ?? (d.LiveOp != null ? d.LiveOp + ".lisp" : "-")}"));
                break;
            case "buffer": case "buffer-next": case "buffer-prev": Switch(action, arg); break;
            case "split": case "vsplit": case "new-split": case "new-vsplit": Split(action, arg); break;
            case "cycle": case "reverse-cycle": Panes.Switch(action == "cycle" ? 1 : -1); break;
            case "focus-left": case "focus-right": case "focus-up": case "focus-down": Panes.Focus(action[6..]); break;
            case "only": Panes.Only(); break;
            case "set":
                foreach (var option in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Options.TryGetValue(option, out var apply)) throw new IOException("Unknown option " + option);
                    apply(this);
                }
                break;
            case "undo": case "redo":
                for (int i = 0; i < Count; i++)
                {
                    if ((action == "undo" ? Doc.Undo() : Doc.Redo()) is not int caret) break;
                    At = caret;
                }
                break;
            case "substitute": Substitute(arg, range ?? new Range(Start, End)); break;
            case "no-highlight": break;
            case "eval-form":
                if (range == null)
                {
                    // Use the source editor's structural scanner. In particular
                    // include any reader prefix, and never run adjacent forms.
                    var form = new Structure(Text.ToString()).At(At, topLevel: true);
                    if (form == null) throw new IOException("No Lisp form");
                    if (!form.Complete) throw new IOException("Incomplete Lisp form");
                    range = new Range(form.Start, form.End);
                }
                LispAction("eval", "", range);
                break;
            case "runtime":
                var files = RuntimeFiles();
                if (arg.Length == 0) Message = string.Join("  ", files.Select(Path.GetFileNameWithoutExtension));
                else
                {
                    string path = files.FirstOrDefault(p => Same(Path.GetFileNameWithoutExtension(p), arg)) ??
                        throw new IOException("Unknown runtime " + arg);
                    LispAction(action, path, null);
                }
                break;
            default:
                if (action is "source" or "eval" or "lisp" || action.StartsWith("lisp:", StringComparison.Ordinal))
                    LispAction(action, arg, range);
                else throw new IOException("Unknown action " + action);
                break;
        }
        Clamp();
    }

    private void Substitute(string arg, Range range)
    {
        if (arg.Length == 0) throw new IOException("Missing pattern");
        int index = 1;
        char delimiter = arg[0];
        string Part()
        {
            var value = new StringBuilder();
            while (index < arg.Length)
            {
                char ch = arg[index++];
                if (ch == delimiter) return value.ToString();
                if (ch == '\\' && index < arg.Length && (arg[index] == delimiter || arg[index] == '\\'))
                    ch = arg[index++];
                value.Append(ch);
            }
            return value.ToString();
        }
        string old = Part();
        if (index == arg.Length && arg[^1] != delimiter) throw new IOException("Missing replacement");
        string replacement = Part();
        string flags = arg[index..];
        if (flags.Any(c => c is not ('g' or 'i'))) throw new IOException("Unsupported flags");
        if (old.Length == 0) old = pattern;
        if (old.Length == 0) throw new IOException("No previous search");
        pattern = old;
        continuesWord = null;
        backward = false;
        bool global = flags.Contains('g');
        bool ic = ignoreCase || flags.Contains('i');
        var result = new StringBuilder();
        int at = range.Lo, scan = at;
        while (scan < range.Hi)
        {
            int hit = Text.Find(old, scan, false, ic);
            if (hit < 0 || hit + old.Length > range.Hi) break;
            result.Append(Text.Slice(at, hit - at)).Append(replacement);
            at = hit + old.Length;
            scan = global ? at : Text.End(Text.LineAt(hit)) + 1;
        }
        if (at == range.Lo) throw new IOException("Pattern not found");
        Edit(range.Lo, at, result.ToString(), range.Lo);
    }

    private void LispAction(string action, string arg, Range? selected)
    {
        if (!Pending.IsCompleted) throw new IOException("Lisp busy");
        if (playbackDepth > 0) throw new IOException("Asynchronous action in macro");
        bool interactive = action.StartsWith("lisp:interactive:", StringComparison.Ordinal);
        bool transform = !interactive && action.StartsWith("lisp:", StringComparison.Ordinal);
        Range range = selected ?? (action == "source" ? new Range(0, Text.Length) : new Range(Start, End));
        string directory = Folder;
        string source;
        if (interactive) source = "";
        else if (action is "source" or "runtime" && arg != "")
        {
            string path = Resolve(arg);
            directory = Path.GetDirectoryName(path)!;
            source = File.ReadAllText(path, new UTF8Encoding(false, true));
        }
        else source = arg.Length != 0 ? arg : Text.Slice(range.Lo, range.Hi - range.Lo);
        bool entireSource = !interactive && arg.Length == 0 && range.Lo == 0 && range.Hi == Text.Length;
        string? live = action == "source" && entireSource ? Doc.LiveOp : null;
        var target = live == null ? null : Doc.LiveTarget;
        if (live != null && target is not { IsDisposed: false }) throw new IOException(ClosedBlock);
        var request = transform ? ViMap.Transform(action, source) :
            new Request(interactive ? "vi-interactive" : live ?? "eval", source, Key: action,
                Audio: target?.AudioInput(),
                Directory: Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar,
                Editor: new ViContext(entireSource ? null : Text.ToString(), Doc.Id, Doc.Path, At, range.Lo, range.Hi,
                    selected != null, Count, interactive ? arg : "", Doc.Dirty, Pane.SoftWrap));
        Pending = Evaluate(request, range, action == "source" && entireSource ? Doc.RunKey : null);
    }

    private async Task Evaluate(Request request, Range range, object? runKey)
    {
        int generation = image.Generation;
        var origin = Pane;
        var doc = Doc;
        long revision = doc.Revision, ticket = epoch, graph = graphVersion;
        var answer = await image.Ask(request, generation, operatorToken ?? default);
        if (disposed || generation != image.Generation) return;
        bool same = Visible && ticket == epoch && Doc == doc && Doc.Revision == revision;
        if (request.Op == doc.LiveOp)
        {
            if (same)
            {
                if (answer.Error != null) Message = answer.Error;
                else ApplyLive(request.Source, answer.Value);
            }
            redraw();
            return;
        }
        if (answer.Error == null && answer.Editor is { } update)
        {
            try
            {
                if (same) ApplyUpdate(update);
                // A standalone observation is a snapshot of saved files. A caret
                // move cannot invalidate it. Never replay a stale editor action.
                else if (graph == graphVersion && answer.View == null && answer.Replacement == null &&
                    update is { Field: { } report, Changes.Length: 0, Point: null, Mark: null,
                        Status: null, Message: null, Wrap: null, Correlation: null, SearchVisit: null })
                {
                    bool idle = Visible && Pane == origin && Doc == doc && Doc.Revision == revision &&
                        !Pane.Markdown && !insert && !Visual && !Selecting && prompt == null &&
                        command.Count == 0 && recorder == 0 && Message == null;
                    ShowField(report, reveal: idle);
                }
            }
            catch (Exception ex) when (FileError(ex))
            {
                if (answer.Handle != 0) _ = image.Ask(new Request("drop", Handle: answer.Handle), generation);
                Message = ex.Message;
                redraw();
                return;
            }
        }
        if (answer.View != null)
        {
            var result = new Result(image, generation, answer, request.Source.Split('\n', 2)[0]) { RunKey = runKey };
            if (same && DisplayResult != null) { Visible = false; DisplayResult(result); }
            else result.Dispose();
        }
        else if (same)
        {
            if (answer.Error != null) Message = answer.Error;
            else if (answer.Replacement is string replacement)
            {
                try
                {
                    doc.Replace(range.Lo, range.Hi - range.Lo, replacement, At, range.Lo);
                    At = range.Lo;
                    Clamp();
                    Pane.Reveal();
                }
                catch (Exception ex) when (FileError(ex)) { Message = ex.Message; }
            }
            else Message = answer.Editor?.Message ??
                (request.Key == "runtime" || answer.Editor is { Searched: false } or { Boundary: not null } ||
                answer.Value.Length == 0 ? null : answer.Value);
        }
        redraw();
    }

    private void ApplyUpdate(ViUpdate update)
    {
        if (HistoryDisplay && (update.Changes.Length != 0 || update.Point != null || update.Wrap != null))
            throw new IOException("Leave the history display before editing the source");
        // The worker has validated the entire edit sequence on the same
        // rope revision. No prefix of a failed or superseded call is sent.
        int before = At;
        int after = update.Point ?? before;
        bool join = false;
        foreach (var edit in update.Changes)
        {
            Doc.Replace(edit.Start, edit.End - edit.Start, edit.Text, before, after, join);
            join = true;
        }
        if (update.Wrap is bool wrap) Pane.SoftWrap = wrap;
        if (update.Correlation is { } recipe) BeginScan(recipe);
        if (update.Status != null) Doc.Status = update.Status;
        if (update.Point != null)
        {
            At = after;
            // A region can start on the LF itself. Normal-mode clamping
            // would add the previous glyph to this exact selection.
            if (update.Mark == null) Clamp();
            preferred = -1;
            anchor = update.Mark is int end ? Back(end) : -1;
            lineVisual = false;
        }
        if (update.Boundary is { } action)
        {
            var view = boundary ?? throw new IOException("No boundary reading");
            if (view.Apply(action) is { } sites) VisitHistory(view, sites.X, sites.Y);
            else { Correlating = true; unread = false; }
        }
        if (update.SearchVisit is { } visit) VisitSearch(visit);
        if (update.Field is { } data) ShowField(data);
    }
}
