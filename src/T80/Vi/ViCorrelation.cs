using T80.Correlation;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private CancellationTokenSource? scan;
    private CorrelationView? correlation;
    private (ViPane Left, ViPane Right)? pair;
    private string? scanError;
    private bool unread;
    internal bool Correlating { get; private set; }
    internal Task ScanPending { get; private set; } = Task.CompletedTask;
    internal CorrelationView? Matrix => Correlating ? correlation : null;
    private string? ScanStatus => scan != null ? "CORR ..." : scanError != null ? "CORR ERR" :
        unread && correlation is { Gaps.Length: > 0 } view ? $"GAP {view.Gaps.Length}" : null;

    private void StopScan()
    {
        scan?.Cancel();
        scan = null;
        scanError = null;
        Correlating = unread = false;
        correlation?.Dispose();
        correlation = null;
        pair = null;
    }

    private void Correlate(string argument, bool background)
    {
        if (playbackDepth > 0) throw new IOException("Correlation unavailable in macros");
        if (argument.Length == 0 && !background)
        {
            if (scan != null) { Message = "CORR ..."; return; }
            if (scanError != null) { Message = scanError; scanError = null; return; }
            if (correlation != null)
            {
                Correlating = true;
                unread = false;
                return;
            }
        }
        var paths = (argument.Length == 0 ? "." : argument).Split('|', StringSplitOptions.TrimEntries);
        if (paths.Length > 2 || paths.Any(string.IsNullOrEmpty)) throw new IOException("Invalid source paths");
        BeginScan(new Recipe(paths[0], paths[^1], new(), Weights.Structure, Background: background));
    }

    private void BeginScan(Recipe recipe)
    {
        scan?.Cancel();
        scan = new CancellationTokenSource();
        scanError = null;
        Correlating = unread = false;
        ScanPending = Scan(recipe, Folder, scan, epoch);
    }

    private async Task Scan(Recipe recipe, string folder, CancellationTokenSource request, long ticket)
    {
        try
        {
            string ResolveSource(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim('"'), folder));
            recipe = recipe with { X = ResolveSource(recipe.X), Y = ResolveSource(recipe.Y) };
            var result = await Task.Run(() => CorrelationView.Build(recipe, request.Token), request.Token);
            if (disposed || scan != request) { result.Dispose(); return; }
            correlation?.Dispose();
            correlation = result;
            // A scan completing during a keystroke must never redirect the next
            // key to the matrix. Recall it explicitly after leaving the buffer.
            Correlating = !recipe.Background && Visible && ticket == epoch;
            unread = !Correlating;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (FileError(ex))
        {
            if (!disposed && scan == request)
            {
                if (ticket == epoch && Visible) Message = ex.Message;
                else scanError = ex.Message;
            }
        }
        finally
        {
            if (scan == request) scan = null;
            request.Dispose();
            if (!disposed) redraw();
        }
    }

    private void MatrixKey(string token)
    {
        if (Matrix is not { } view) return;
        if (token is "<Esc>" or "q") { Correlating = false; view.Release(); return; }
        if (token == "<CR>") { Visit(view); return; }
        if (shifted)
            token = token switch { "j" => "h", "k" => "j", "l" => "k", ";" => "l", _ => token };
        view.Key(token);
    }

    internal void MatrixScroll(Point pt, bool horizontal, int delta)
    {
        if (Matrix is not { } view) return;
        view.Scroll(pt, horizontal, delta);
        redraw();
    }

    internal void MatrixMove(Point pt)
    {
        if (Matrix?.Move(pt) == true) redraw();
    }

    private void Visit(CorrelationView view)
    {
        // Load both sides before changing the layout. Never reload a dirty
        // buffer or silently jump to a different line after an edit.
        Document Source(SourcePoint point)
        {
            if (!File.Exists(point.Path)) throw new IOException("Missing " + point.Path);
            var document = Get(point.Path);
            var text = document.Text;
            int n = point.Line - 1;
            if (n >= text.Lines || text.Slice(text.Start(n), text.End(n) - text.Start(n)) != point.Text)
                throw new IOException("Source changed at " + Path.GetFileName(point.Path) + ":" + point.Line);
            return document;
        }
        var x = Source(view.Column);
        var y = Source(view.Row);
        bool reuse = pair is { } old && Panes.All.Contains(old.Left) && Panes.All.Contains(old.Right)
            && (!old.Left.Document.Dirty || old.Left.Document == x)
            && (!old.Right.Document.Dirty || old.Right.Document == y);
        bool protect = !reuse && Doc.Dirty && Doc != x;
        if (Panes.All.Count + (reuse ? 0 : protect ? 2 : 1) > 64) throw new IOException("Too many panes");
        Normal();
        if (reuse) Panes.Activate(pair!.Value.Left);
        else if (protect) Panes.Split(true, x);
        Place(x, view.Column.Line);
        var left = Pane;
        if (reuse) Panes.Activate(pair!.Value.Right);
        else Panes.Split(true, y);
        Place(y, view.Row.Line);
        pair = (left, Pane);
        // Keep corresponding source positions on the same display row,
        // even when one is near the beginning of its file.
        int above = Math.Min(Math.Min(view.Column.Line, view.Row.Line) - 1, Math.Min(left.Rows, Pane.Rows) / 2);
        left.Center(above);
        Pane.Center(above);
        view.Release();
        Correlating = false;

        void Place(Document document, int line)
        {
            Show(document);
            Pane.ShowSource(reveal: true);
            At = First(line - 1);
            Clamp();
        }
    }
}
