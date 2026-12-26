using System.Runtime.InteropServices;
using System.Text;
using T80.Layout;
using T80.Views;

namespace T80.Lisp;

// The buffer and immutable frames live in the window. Only explicit evaluation
// or a gesture on a live result can run code. A form may finish long after the
// operator went back to PowerShell or continued editing.
internal sealed class LispDesk(Transcript transcript, Action redraw) : IDisposable
{
    private readonly LispSession image = new();
    internal LispSession Image => image;
    private string? file;
    private Tile? last, returnTo;
    private bool closed, busy;
    private int inFlight;
    private string? pathEntry;
    private bool saving;
    private string? loaded;
    internal const int MaxSource = 1_048_576;
    internal EditorView Editor { get; } = new();
    internal bool Visible { get; private set; }
    internal bool Dirty => Editor.Buffer.Text != (loaded ?? "").ReplaceLineEndings("\n");
    internal bool Busy => busy || inFlight != 0;

    internal void Toggle()
    {
        Visible = !Visible;
        if (Visible)
        {
            returnTo = transcript.Focus?.Result != null ? transcript.Focus : null;
            if (image.Prepare() is string error) Editor.Message = error;
        }
        else if (returnTo?.Result is { Released: false } r)
        {
            transcript.Select(returnTo, true);
            if (r.Active) _ = Event(r, "");
        }
        redraw();
    }

    internal static string ReadSource(string path)
    {
        if (new FileInfo(path).Length > MaxSource) throw new InvalidDataException("Source exceeds 1 MiB.");
        return File.ReadAllText(path, new UTF8Encoding(false, true));
    }

    internal bool Open(string? path, string? example = null)
    {
        if (!Visible) Toggle();
        try
        {
            if (path == null && example == null) return true;
            var full = path == null ? null : Path.GetFullPath(path);
            var contents = full == null ? example! : ReadSource(full);
            if (Dirty)
                throw new IOException("Current buffer has unsaved changes.");
            file = full;
            loaded = contents;
            Editor.Open(contents);
            return true;
        }
        catch (Exception ex) when (FileError(ex)) { Editor.Message = ex.Message; return false; }
        finally { redraw(); }
    }

    internal static bool FileError(Exception ex) =>
        ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException;

    private void Save(string path)
    {
        try
        {
            var target = Path.GetFullPath(path);
            bool original = string.Equals(target, file, StringComparison.OrdinalIgnoreCase);
            if (original && File.Exists(target) && ReadSource(target) != loaded)
                throw new IOException("File has changed on disk.");
            var text = Editor.Buffer.Text;
            var utf8 = new UTF8Encoding(false);
            if (utf8.GetByteCount(text) > MaxSource) throw new IOException("Source exceeds 1 MiB.");
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, text, utf8);
                File.Move(temp, target, original);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            file = target;
            loaded = text;
            Editor.Message = target;
        }
        catch (Exception ex) when (FileError(ex)) { Editor.Message = ex.Message; }
    }

    private void Entry(string? path)
    {
        pathEntry = path;
        Editor.Prompt = path == null ? null : (saving ? "save  " : "open  ") + path;
    }

    internal void Type(char ch)
    {
        if (char.IsControl(ch)) return;
        if (pathEntry != null) Entry(pathEntry + ch);
        else { Editor.Clear(); Editor.Buffer.Type(ch); }
        redraw();
    }

    internal void Paste(string s)
    {
        if (pathEntry != null) Entry(pathEntry + s.ReplaceLineEndings("").Trim('"'));
        else if (s.Length + Editor.Buffer.Text.Length > MaxSource) Editor.Message = "Source exceeds editor limit.";
        else { Editor.Clear(); Editor.Buffer.Insert(s); }
        redraw();
    }

    internal async Task<bool> Evaluate(bool all = true, bool outer = false, string? transform = null,
        bool inspect = false, bool fromShell = false)
    {
        if (busy) return false;
        var b = Editor.Buffer;
        var (at, count) = all ? (0, b.Text.Length) : b.Expression(outer);
        if (!inspect && count == 0) { Editor.Message = "No expression."; redraw(); return false; }
        string code = inspect ? "" : b.Text.Substring(at, count), before = b.Text;
        int originalAnchor = b.Anchor, originalCaret = b.Caret;
        string folder = (file == null ? Environment.CurrentDirectory : Path.GetDirectoryName(file)!) + Path.DirectorySeparatorChar;
        var request = inspect ? new Request("inspect") : transform != null
            ? new Request("edit", code, Key: transform)
            : new Request("eval", code, Directory: folder);
        int generation = image.Generation;
        Editor.Clear();
        busy = true;
        Editor.Message = "...";
        redraw();
        try
        {
            var answer = await image.Ask(request);
            if (closed) return false;
            bool same = b == Editor.Buffer && before == b.Text && b.Caret == originalCaret && originalAnchor == b.Anchor;
            if (answer.Error != null)
            {
                if (same)
                {
                    var offset = Math.Clamp(answer.Offset, 0, count);
                    var forms = EditBuffer.Forms(code);
                    var form = answer.End > offset
                        ? forms.LastOrDefault(f => f.Start < answer.End && f.Start + f.Length > offset)
                        : forms.FirstOrDefault(f => f.Start + f.Length > offset);
                    Editor.Error(at + (form.Length == 0 ? offset : form.Start), answer.Error);
                }
                else Editor.Message = answer.Error;
                return false;
            }
            if (answer.Replacement is string replacement)
            {
                if (!same) { Editor.Message = "Buffer changed during transform."; return false; }
                b.Select(at, at + count);
                b.Insert(replacement);
                b.Select(at, b.Caret);
                Editor.Message = "";
                return true;
            }
            string caption = code.TrimStart().Split('\n', 2)[0];
            var result = new Result(image, generation, answer, caption)
            {
                RunKey = all && !inspect && same && Visible && answer.View != null ? b.RunKey : null
            };
            Editor.Message = answer.Value;
            if (transcript.Suspended) { result.Dispose(); return false; }
            var old = transcript.Focus;
            bool inspecting = transcript.Inspecting;
            last = transcript.InsertResult(result);
            if (!Visible || !same)
            {
                if (old != null && !transcript.Contains(old)) old = null;
                transcript.Select(old, inspecting);
            }
            else if (result.Active || fromShell) Visible = false;
            return true;
        }
        finally { busy = false; if (!closed) redraw(); }
    }

    internal async Task Event(Result result, string key, Point? at = null)
    {
        // A gesture queued during playback could start another sound or
        // move off a rejected take before the operator sees the reason.
        if (inFlight >= 8 || (result.RoomSetup && Busy && key != "DISARM")) return;
        inFlight++;
        try { await result.Send(key, at, redraw); }
        finally { inFlight--; if (!closed) redraw(); }
    }

    internal void Reset()
    {
        image.Reset();
        Editor.Message = "Lisp image ended";
        redraw();
    }

    internal Task Interrupt() => image.Interrupt();

    internal bool Key(Keys keys)
    {
        var key = keys & Keys.KeyCode;
        bool shift = (keys & Keys.Shift) != 0, ctrl = (keys & Keys.Control) != 0;
        var b = Editor.Buffer;
        if (keys == (Keys.Control | Keys.V) || keys == (Keys.Shift | Keys.Insert))
        {
            try { if (Clipboard.ContainsText()) Paste(Clipboard.GetText()); }
            catch (ExternalException ex) { Editor.Message = ex.Message; }
        }
        else if (pathEntry != null)
        {
            if (key == Keys.Escape) Entry(null);
            else if (key == Keys.Back) Entry(pathEntry.Length == 0 ? "" : pathEntry[..^1]);
            else if (key == Keys.Enter)
            {
                var path = pathEntry.Trim().Trim('"');
                Entry(null);
                if (path.Length > 0) { if (saving) Save(path); else Open(path); }
            }
            else return false;
        }
        else if (key == Keys.Escape)
        {
            Visible = false;
            transcript.ReturnToCaret();
        }
        else if (keys == Keys.F5) _ = Evaluate();
        else if (keys == (Keys.Control | Keys.I)) _ = Evaluate(inspect: true);
        else if (keys == Keys.F10 && last?.Result is { Released: false } result)
        {
            transcript.Select(last, true);
            Visible = false;
            if (result.Active) _ = Event(result, "");
        }
        else if (keys == (Keys.Control | Keys.Enter)) _ = Evaluate(false);
        else if (keys == (Keys.Shift | Keys.Enter)) _ = Evaluate(false, true);
        else if (keys == key && image.EditorBindings.Contains(key.ToString())) _ = Evaluate(false, false, key.ToString());
        else if (key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageDown or Keys.PageUp
                 && (keys & Keys.Alt) == 0 && !(ctrl && key is Keys.Left or Keys.Right or Keys.Up or Keys.Down))
            Editor.Move(key, shift, ctrl);
        else
        {
            switch (keys)
            {
                case Keys.Control | Keys.C:
                case Keys.Control | Keys.X:
                    try
                    {
                        if (b.Selected.Length != 0)
                        {
                            Clipboard.SetText(b.Selected);
                            if (key == Keys.X) { Editor.Clear(); b.Insert(""); redraw(); }
                        }
                    }
                    catch (ExternalException ex) { Editor.Message = ex.Message; }
                    return true;
                case Keys.Control | Keys.O: saving = false; Entry(""); break;
                case Keys.Control | Keys.N:
                    if (Dirty)
                        Editor.Message = "Current buffer has unsaved changes.";
                    else { file = loaded = null; Editor.Open(""); }
                    redraw();
                    return true;
                case Keys.Control | Keys.S:
                case Keys.Control | Keys.Shift | Keys.S:
                    saving = true;
                    if (shift || file == null) Entry(""); else Save(file);
                    redraw();
                    return true;
                case Keys.Control | Keys.A: b.Select(0, b.Text.Length); break;
                case Keys.Control | Keys.Z: b.Undo(); break;
                case Keys.Control | Keys.Y:
                case Keys.Control | Keys.Shift | Keys.Z: b.Redo(); break;
                case Keys.Enter: b.NewLine(); break;
                case Keys.Tab: b.Indent(); break;
                case Keys.Back: b.Backspace(); break;
                case Keys.Delete: b.Delete(); break;
                case Keys.Control | Keys.Left: b.Next(-1); break;
                case Keys.Control | Keys.Right: b.Next(1); break;
                case Keys.Control | Keys.Up: case Keys.Control | Keys.Space: b.Expand(); break;
                case Keys.Control | Keys.Down: b.Select(b.Caret, b.Caret); break;
                case Keys.Alt | Keys.Up: b.Wrap(); break;
                case Keys.Alt | Keys.Down: b.Unwrap(); break;
                case Keys.Alt | Keys.Left: b.Transpose(-1); break;
                case Keys.Alt | Keys.Right: b.Transpose(1); break;
                case Keys.Control | Keys.Shift | Keys.Left: b.Slurp(-1); break;
                case Keys.Control | Keys.Shift | Keys.Right: b.Slurp(1); break;
                case Keys.Alt | Keys.Shift | Keys.Left: b.Barf(-1); break;
                case Keys.Alt | Keys.Shift | Keys.Right: b.Barf(1); break;
                default: return false;
            }
            Editor.Clear();
        }
        redraw();
        return true;
    }

    public void Dispose()
    {
        closed = true;
        image.Dispose();
    }
}
