using System.Runtime.InteropServices;
using T80.Lisp;

namespace T80.Vi;

// A desk shares the window's Lisp image. Normal commands need neither a
// worker nor a round trip. Only an explicit evaluation or a bound closure
// leaves the UI thread.
internal sealed partial class ViDesk : IDisposable
{
    private readonly LispSession image;
    private readonly ViMap map = new();
    private readonly Action redraw;
    private readonly List<Document> buffers = [];
    private readonly Dictionary<Document, string> folders = [];
    private readonly Dictionary<Document, int> positions = [];
    private long epoch;
    private long f5Epoch = -1;
    private bool disposed;
    private bool shifted, ignoreCase, insert, lineVisual, preferredVisual;
    private bool statusLine = true;
    private int anchor = -1, preferred = -1;
    private string? prompt;
    private int highlight = -1, highlightEnd = -1;

    internal ViDesk(LispSession image, Action redraw, Func<ViHistoryStore>? historyProvider = null)
    {
        this.image = image;
        this.redraw = redraw;
        Panes = new ViPanes(Add(new Document(), Environment.CurrentDirectory));
        image.Search = call => call.Op is "boundary-reading" or "boundary-cursor"
            ? (boundary ?? throw new IOException("No boundary reading")).Borrow(call.Op == "boundary-cursor")
            : searches.Call(call, Folder);
        image.Replied += map.Apply;
        image.Resetting += ResetImage;
        LoadHistory(historyProvider);
    }

    internal ViPanes Panes { get; private set; }
    internal Action? LastPaneClosed { get; set; }
    internal bool Visible { get; private set; }
    internal bool Dirty => buffers.Any(b => b.Dirty);
    internal bool Inserting => insert;
    internal string? Message { get; private set; }
    internal Task Pending { get; private set; } = Task.CompletedTask;
    internal bool StatusAnimating => statusLine && !Correlating && (AiWorking || !Pending.IsCompleted);
    private ViPane Pane => Panes.Current;
    private Document Doc => Pane.Document;
    private string Folder => Path.GetDirectoryName(Doc.Path) ?? folders[Doc];
    private Rope Text => Doc.Text;
    private int At { get => Pane.Caret; set => Pane.Caret = value; }
    private int Line => Text.LineAt(At);
    private int Start => Text.Start(Line);
    private int End => Text.End(Line);
    private int Last => Text.Lines - (Text.Length > 0 && Text[Text.Length - 1] == '\n' ? 2 : 1);
    private bool Visual => anchor >= 0;

    private void ResetImage()
    {
        aiRequest?.Cancel();
        ClearCells();
        map.Reset();
        completion = null;
        foreach (var buffer in buffers) buffer.Status = null;
        epoch++;
        if (Visible) Message = "Lisp image ended";
    }

    internal void Open(string? path = null, string? directory = null, Weather.WeatherView? weather = null)
    {
        epoch++;
        LeaveCell();
        CloseHistory();
        Correlating = false;
        Visible = true;
        Normal();
        Message = null;
        try
        {
            string root = directory ?? Environment.CurrentDirectory;
            Document doc = weather != null ? WeatherBuffer(weather, root) :
                path == null ? Add(new Document(), root) : Get(Path.GetFullPath(path, root));
            var previous = Doc;
            Show(doc);
            if (previous != doc && previous.Path == null && !previous.Dirty && previous.Text.Length == 0 &&
                Panes.All.All(p => p.Document != previous)) Forget(previous);
        }
        catch (Exception ex) when (FileError(ex)) { Message = ex.Message; }
        redraw();
    }

    // VS Code positions are zero-based UTF-16 coordinates in the source.
    internal void PositionFromHost(int line, int column, string mode)
    {
        if (Message != null) return;
        line = Math.Clamp(line, 0, Last);
        At = Text.Start(line) + Math.Clamp(column, 0, Text.End(line) - Text.Start(line));
        Clamp();
        if (mode == "split")
        {
            var source = Pane;
            source.SoftWrap = true;
            Ex("mdsplit");
            Panes.Activate(source);
        }
        else if (mode == "markdown") Ex("md");
        foreach (var pane in Panes.All) pane.Center();
        redraw();
    }

    internal void SaveFromHost()
    {
        if (historyWindow != null || !Doc.Dirty || Correlating || Exploring || prompt != null) return;
        try { Save("", false); }
        catch (Exception ex) when (FileError(ex)) { Message = ex.Message; }
        redraw();
    }

    internal void Toggle()
    {
        epoch++;
        LeaveCell();
        Visible = !Visible;
        redraw();
    }

    internal void WarnUnsaved()
    {
        epoch++;
        Correlating = false;
        Visible = true;
        Message = "Unsaved changes";
        redraw();
    }

    internal void Draw(VgaSurface font, Rectangle area, bool cursor)
    {
        if (Matrix is { } view) { view.Draw(font, area, Message); return; }
        if (Field is { } chart) { chart.Draw(font, area, Message); return; }
        if (HistoryDisplay)
        {
            var message = Message ?? (Pending.IsCompleted ? null : "LISP ...");
            Boundary?.Draw(font, area, message);
            Coupling?.Draw(font, area, message);
            if (prompt != null) ViPanes.DrawPrompt(font, area, cursor, prompt, promptCaret);
            completion?.Draw(font, area);
            return;
        }
        var (lo, hi) = Visual ? Selection() : (highlight, highlightEnd);
        string mode = insert ? "INSERT" : Visual ? (lineVisual ? "V-LINE" : "VISUAL") : "NORMAL";
        ViStatus? status = statusLine ? new ViStatus(mode, recorder, !Pending.IsCompleted, AiStatus, ScanStatus) : null;
        MdVisual? reading = Visual && Pane.Markdown ? new(anchor, At, lineVisual) : null;
        Panes.Draw(font, area, cursor, insert, prompt, Message, lo, hi, status, promptCaret, reading);
        explorer?.Draw(font, area);
        completion?.Draw(font, area);
    }

    private sealed record DragOrigin(ViPane Pane, long Epoch, int First, int Last, bool Words);
    private DragOrigin? drag;
    internal bool Selecting => drag != null && drag.Epoch == epoch && drag.Pane == Pane && Visible &&
        !Correlating && !Exploring && !Pane.Bounds.IsEmpty;

    internal void ReleaseSelection() => drag = null;

    internal void Pick(Point point, bool twice = false, bool extend = false, bool pan = false)
    {
        ReleaseSelection();
        if (completion?.Hit(point) is int index)
        {
            CompleteAt(index);
            redraw();
            return;
        }
        if (HistoryDisplay || Field != null)
        {
            if (prompt != null || (Boundary?.Press(point) ?? Coupling?.Press(point) ?? Field?.Press(point)) != true) return;
            if (twice) Input("<CR>");
            else { epoch++; Message = null; redraw(); }
            return;
        }
        if (Matrix is { } view)
        {
            if (!view.Camera.Bounds.Contains(point)) return;
            view.Press(point);
            if (twice) Input("<CR>");
            else { epoch++; Message = null; redraw(); }
            return;
        }
        if (explorer != null && explorer.Pick(point, out bool selected))
        {
            if (twice && selected) Input("<CR>");
            else redraw();
            return;
        }
        if (historyWindow == null && !extend && PickCell(point, twice, pan)) return;
        LeaveCell();
        if (pan) return;
        var target = Panes.Hit(point);
        if (historyWindow != null && target != Pane) { CloseHistory(); redraw(); return; }
        bool selectable = target != null && !Exploring && (!target.Markdown || !twice);
        if (target == null)
        {
            if (Panes.StatusAt(point) is not { } tab || tab == Pane || prompt != null || Message != null) return;
        }
        epoch++;
        int previous = anchor;
        if (insert) Feed("<Esc>");
        else Normal();
        bool extending = selectable && extend && target == Pane;
        int start = extending ? (previous >= 0 ? previous : At) : -1;
        Message = null;
        Panes.Pick(point);
        if (Pane.Markdown)
        {
            if (twice && Pane.Bounds.Contains(point)) Pane.ShowSource(reveal: true);
            else Message = Pane.LinkAt(point);
        }
        Clamp();
        if (selectable)
        {
            lineVisual = extending && previous >= 0 && lineVisual;
            anchor = start;
            bool words = twice && !extending && At < End;
            if (words)
            {
                anchor = At;
                Object('w', false);
            }
            drag = new(Pane, epoch, Visual ? anchor : At, At, words);
        }
        redraw();
    }

    // Both endpoints are inclusive, just like v followed by a motion.
    // A stationary click only places the cursor. Crossing a split never
    // changes the document underneath the first endpoint.
    internal bool DragSelection(Point point, bool scroll = false)
    {
        if (!Selecting || drag is not { } origin) return false;
        int old = At, oldAnchor = anchor;
        bool outside = Panes.Drag(point, scroll);
        Clamp();
        if (origin.Words)
        {
            bool reverse = At < origin.First;
            anchor = reverse ? origin.Last : origin.First;
            if (At < End)
                At = reverse ? Math.Max(Start, SpanStart(At, false)) : Back(Math.Min(End, SpanEnd(At, false)));
        }
        else if (At != origin.First) anchor = origin.First;
        // A short row under the pointer must not reset a horizontal pan.
        if (Pane.Markdown && Visual) Message = null;
        Pane.HoldViewport();
        if (old != At || oldAnchor != anchor || scroll) redraw();
        return outside;
    }

    internal void Type(char ch)
    {
        if (!char.IsControl(ch)) Input(ch.ToString());
    }

    internal void Paste(string text)
    {
        if (text.Length != 0) Input("\0" + text.Replace("\r\n", "\n").Replace('\r', '\n'));
    }

    internal bool Key(Keys keys)
    {
        if (Pane.Markdown && Visual && prompt == null && !Correlating &&
            keys is (Keys.Control | Keys.C) or (Keys.Control | Keys.Shift | Keys.C))
        {
            Input("<C-c>");
            return true;
        }
        if (keys == (Keys.Alt | Keys.Z))
        {
            if (Pane.Markdown || Correlating) return true;
            epoch++;
            preferred = -1;
            Pane.SoftWrap = !Pane.SoftWrap;
            redraw();
            return true;
        }
        if (keys is (Keys.Control | Keys.Shift | Keys.V) or (Keys.Shift | Keys.Insert) or (Keys.Control | Keys.V))
        {
            try { if (Clipboard.ContainsText()) Paste(Clipboard.GetText()); }
            catch (ExternalException ex) { Message = ex.Message; redraw(); }
            return true;
        }
        var code = keys & Keys.KeyCode;
        if ((keys & Keys.Alt) != 0) return false; // including AltGr
        string? token = keys switch
        {
            Keys.Shift | Keys.Tab when prompt?.StartsWith(':') == true || Field?.Expectation != null || Field?.Instrument == "pair" => "<S-Tab>",
            Keys.Control | Keys.OemOpenBrackets or Keys.Control | Keys.C => "<Esc>",
            Keys.Control | Keys.Enter => "<C-Enter>",
            _ => code switch
            {
                Keys.Escape => "<Esc>", Keys.Enter => "<CR>", Keys.Back => "<BS>",
                Keys.Tab => "<Tab>", Keys.Delete => "<Del>",
                Keys.Left => "<Left>", Keys.Right => "<Right>", Keys.Up => "<Up>", Keys.Down => "<Down>",
                Keys.Home => "<Home>", Keys.End => "<End>", Keys.PageUp => "<PageUp>", Keys.PageDown => "<PageDown>",
                >= Keys.F1 and <= Keys.F12 => "<" + code + ">",
                >= Keys.A and <= Keys.Z when (keys & Keys.Control) != 0 => $"<C-{(char)('a' + (code - Keys.A))}>",
                _ => null
            }
        };
        if (token == null) return false;
        // A repeat of the key that started the run must not invalidate its
        // reply. Intervening input still advances the editor epoch.
        if (token == "<F5>" && f5Epoch == epoch && !Pending.IsCompleted) return true;
        Input(token);
        if (token == "<F5>") f5Epoch = epoch;
        return true;
    }

    private void Input(string token)
    {
        if (historyEpoch == epoch)
        {
            // A cold Lisp worker can still be starting. Do not edit the
            // source or run a command before its history row is visible.
            if (token == "<Esc>") { epoch++; redraw(); }
            return;
        }
        epoch++;
        Message = null;
        try { DispatchKey(token); }
        catch (Exception ex) when (FileError(ex) || ex is ExternalException)
        {
            Normal();
            Message = ex.Message;
        }
        redraw();
    }

    private void DispatchKey(string token)
    {
        if (HistoryDisplay && prompt != null) { PromptKey(prompt, token); return; }
        if (Correlating) { MatrixKey(token); return; }
        if (CellKey(token)) return;
        highlight = highlightEnd = -1;
        playbackBudget = 100_000;
        bool inPrompt = prompt != null;
        bool reading = Pane.Markdown;
        Feed(token);
        // Reading a command or changing a display option must leave a
        // manually scrolled view alone. Motions and searches set Caret.
        if (Visible && !inPrompt && prompt == null && !reading && !Pane.Markdown) Pane.Reveal();
    }

    private static bool FileError(Exception ex) =>
        ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException;

    private void Normal()
    {
        highlight = highlightEnd = -1;
        if (insert && At > Start) At = Back(At);
        insert = false;
        prompt = null;
        completion = null;
        explorer = null;
        browsing = null;
        anchor = preferred = -1;
        Clamp();
        EndCommand();
    }

    private void Clamp()
    {
        // A displayed space can be anchored to a soft newline in the source.
        if (insert || Pane.Markdown) return;
        int line = Math.Min(Last, Line);
        int next = Math.Min(At, Math.Max(Text.Start(line), Back(Text.End(line))));
        if (next > 0 && next < Text.Length && char.IsSurrogatePair(Text[next - 1], Text[next])) next--;
        if (next != At) At = next;
    }

    private (int Start, int End) Selection()
    {
        int lo = Math.Min(anchor, At), hi = Math.Max(anchor, At);
        if (!lineVisual) return (lo, Forward(hi));
        return Lines(Text.LineAt(lo), Text.LineAt(hi));
    }

    public void Dispose()
    {
        disposed = true;
        ClearCells();
        image.Search = null;
        historyWrites.GetAwaiter().GetResult();
        searches.Dispose();
        StopScan();
        ResetAi();
        image.Replied -= map.Apply;
        image.Resetting -= ResetImage;
        Panes.Dispose();
    }
}
