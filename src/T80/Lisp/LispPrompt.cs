using System.Runtime.InteropServices;
using T80.Layout;

namespace T80.Lisp;

// A local input line over the waiting shell. The draft belongs to this
// window, independently of the Lisp file editor and PSReadLine's buffer.
internal sealed class LispPrompt(LispSession image, Transcript transcript, Action redraw,
    Func<string>? clipboard = null) : IDisposable
{
    private readonly List<string> history = [];
    private int index, historySize;
    private string draft = "", directory = "";
    private bool closed;
    internal EditorView Input { get; } = new() { Wrap = true };
    internal bool Active { get; private set; }
    internal Task Pending { get; private set; } = Task.CompletedTask;
    internal bool Busy { get; private set; }
    internal Rectangle Bounds { get; private set; }
    internal bool Scrollable { get; private set; }

    internal void Open(string folder, string source = "")
    {
        if (closed || Busy) return;
        directory = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        Active = true;
        ResetInput();
        AddText(source);
        if (image.Prepare() is string error) Input.Message = error;
        Refresh();
    }

    private void ResetInput()
    {
        Input.Open("");
        index = history.Count;
        draft = "";
    }

    private void Refresh()
    {
        transcript.ReturnToCaret();
        redraw();
    }

    private void AddText(string value)
    {
        var b = Input.Buffer;
        if (value.Length > LispDesk.MaxSource - b.Text.Length + Math.Abs(b.Caret - b.Anchor))
            Input.Message = "Source too large.";
        else b.Insert(value);
    }

    internal void Paste(string? folder = null)
    {
        if (closed || Busy || (!Active && folder == null)) return;
        try
        {
            string value = clipboard == null ? Clipboard.GetText() : clipboard();
            if (value.Length == 0) return;
            if (Active) Insert(value);
            else Open(folder!, value);
        }
        catch (ExternalException ex)
        {
            if (!Active) return;
            Input.Message = ex.Message;
            Refresh();
        }
    }

    internal void Insert(string value)
    {
        if (!Active || Busy || value.Length == 0) return;
        Input.Clear();
        AddText(value);
        Refresh();
    }

    private void Recall(int direction)
    {
        if (history.Count == 0 || direction > 0 && index == history.Count || direction < 0 && index == 0) return;
        if (index == history.Count) draft = Input.Buffer.Text;
        index = Math.Clamp(index + direction, 0, history.Count);
        string source = index == history.Count ? draft : history[index];
        Input.Open(source);
        Input.Buffer.Select(source.Length, source.Length);
    }

    internal bool Key(Keys keys)
    {
        if (!Active) return false;
        var key = keys & Keys.KeyCode;
        if (Busy)
        {
            if (keys == (Keys.Control | Keys.C)) _ = image.Interrupt();
            return true;
        }
        var b = Input.Buffer;
        bool shift = keys.HasFlag(Keys.Shift), ctrl = keys.HasFlag(Keys.Control);
        if (key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown)
        {
            if (keys == Keys.Up && Input.FirstRow) Recall(-1);
            else if (keys == Keys.Down && Input.LastRow) Recall(1);
            else Input.Move(key, shift, ctrl);
            Refresh();
            return true;
        }
        Input.Clear();
        switch (keys)
        {
            case Keys.Escape:
                Active = false;
                Bounds = Rectangle.Empty;
                ResetInput();
                break;
            case Keys.Control | Keys.V:
            case Keys.Control | Keys.Shift | Keys.V:
            case Keys.Alt | Keys.V:
            case Keys.Shift | Keys.Insert:
                Paste();
                return true;
            case Keys.Control | Keys.C:
            case Keys.Control | Keys.Shift | Keys.C:
            case Keys.Control | Keys.X:
                if (b.Caret == b.Anchor)
                {
                    if (key == Keys.C && !shift) ResetInput();
                    break;
                }
                try
                {
                    Clipboard.SetText(b.Selected.ReplaceLineEndings());
                    if (key == Keys.X) b.Insert("");
                }
                catch (ExternalException ex) { Input.Message = ex.Message; }
                break;
            case Keys.Control | Keys.A: b.Select(0, b.Text.Length); break;
            case Keys.Control | Keys.Z: b.Undo(); break;
            case Keys.Control | Keys.Y: b.Redo(); break;
            case Keys.Back: case Keys.Delete:
                if (b.Caret == b.Anchor) Input.Move(key == Keys.Back ? Keys.Left : Keys.Right, true, false);
                b.Insert("");
                break;
            case Keys.Tab: b.Indent(); break;
            case Keys.Enter when b.UnexpectedClose >= 0:
                Input.Error(b.UnexpectedClose, "Unexpected closing parenthesis.");
                break;
            case Keys.Shift | Keys.Enter:
            case Keys.Enter when !b.Complete:
                b.NewLine();
                break;
            case Keys.Enter: case Keys.Control | Keys.Enter:
                if (string.IsNullOrWhiteSpace(b.Text)) ResetInput();
                else if (b.Text.Length > LispDesk.MaxSource) Input.Message = "Source too large.";
                else
                {
                    Busy = true;
                    Refresh();
                    Pending = Evaluate(b.Text);
                    return true;
                }
                break;
            default: return false;
        }
        Refresh();
        return true;
    }

    private async Task Evaluate(string source)
    {
        if (history.Count == 0 || history[^1] != source)
        {
            history.Add(source);
            historySize += source.Length;
            while (history.Count > 100 || historySize > LispDesk.MaxSource)
            {
                historySize -= history[0].Length;
                history.RemoveAt(0);
            }
        }
        int generation = image.Generation;
        var reply = await image.Ask(new Request("prompt", source, Directory: directory), generation);
        Busy = false;
        if (closed) return;
        ResetInput();
        if (reply.Error != null)
            reply = new Reply(reply.Value.Length == 0 ? reply.Error : reply.Value.TrimEnd() + "\n" + reply.Error);
        var result = new Result(image, generation, reply, "CL> " + source.TrimEnd('\n'), echo: true);
        if (transcript.Suspended) result.Dispose();
        else
        {
            var prior = transcript.Focus;
            bool inspect = transcript.Inspecting;
            transcript.InsertResult(result);
            if (prior != null && transcript.Contains(prior)) transcript.Select(prior, inspect);
        }
        redraw();
    }

    internal int Measure(int columns, int rows)
    {
        Bounds = Rectangle.Empty;
        if (!Active) return 1;
        int available = Math.Max(1, rows / 2);
        int lines = Input.MeasureRows(columns < 5 ? columns : columns - 4, available);
        Scrollable = lines > available;
        if (Input.Message.Length > 0 || Input.Buffer.Error != null) lines += 2;
        return Math.Min(available, lines);
    }

    internal void Draw(VgaSurface font, Rectangle area, bool cursor)
    {
        Bounds = area;
        int prefix = area.Width >= 5 * font.CellWidth ? 4 * font.CellWidth : 0;
        font.Fill(area, VgaSurface.Black);
        if (prefix != 0) font.Print(Busy ? "..." : "CL>", area.X, area.Y, prefix);
        Input.Draw(font, new Rectangle(area.X + prefix, area.Y, area.Width - prefix, area.Height), cursor && !Busy);
    }

    public void Dispose() => closed = true;
}
