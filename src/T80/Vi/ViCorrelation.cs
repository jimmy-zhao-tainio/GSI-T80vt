using T80.Correlation;
using System.Text.Json;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private readonly SearchBook searches = new();
    private string SearchRefs() => searches.References;

    internal string SearchCommand(string value)
    {
        var args = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (args.Length < 2) throw new IOException("Expected an operation and a search reference");
        string op = args[0].ToLowerInvariant();
        if (op is not ("page" or "status" or "inspect" or "members" or "dismiss" or "undo" or "cancel" or "release" or "visit")
            || args.Length > (op is "page" or "members" ? 4 : 2)) throw new IOException("Invalid search command");
        if (op == "visit")
        {
            VisitSearch(args[1]);
            return JsonSerializer.Serialize(new { @ref = args[1], visited = true });
        }
        int Number(int index, int fallback) => args.Length <= index ? fallback :
            int.TryParse(args[index], out int n) && n >= 0 ? n : throw new IOException("Expected a nonnegative integer");
        return searches.Call(new(op, args[1], Number(2, 0), Number(3, op == "page" ? 0 : 20)), Folder);
    }

    private void VisitSearch(string reference)
    {
        var (snapshot, x, y) = searches.Locate(reference);
        var view = new CorrelationView(snapshot);
        view.Camera.Locate(x, y, center: true);
        try { Visit(view); }
        catch { view.Dispose(); throw; }
        graphVersion++;
        scan?.Cancel();
        scan = null;
        correlation?.Dispose();
        correlation = view;
        showingField = false;
        field = null;
        boundary = null;
        coupling = null;
        scanError = null;
        unread = false;
        redraw();
    }

    private CancellationTokenSource? scan;
    // A later graph request or :corrstop takes precedence over a delayed Lisp result.
    private long graphVersion;
    private CorrelationView? correlation;
    private ObservationField? field;
    private BoundaryView? boundary;
    private CouplingView? coupling;
    private bool showingField;
    private (ViPane Left, ViPane Right)? pair;
    private string? scanError;
    private bool unread;
    internal bool Correlating { get; private set; }
    internal Task ScanPending { get; private set; } = Task.CompletedTask;
    internal CorrelationView? Matrix => Correlating && !showingField ? correlation : null;
    internal ObservationField? Field => Correlating && showingField ? field?.ActiveView : null;
    internal BoundaryView? Boundary => Correlating && showingField ? boundary : null;
    internal CouplingView? Coupling => Correlating && showingField ? coupling : null;
    private bool HistoryDisplay => Boundary != null || Coupling != null;
    internal bool PlotAnimating => Field?.Animating == true || Matrix?.Animating == true || Boundary?.Animating == true ||
        !Correlating && Panes.All.Any(p => p.Markdown && !p.Bounds.IsEmpty && p.CellAnimating);

    private void ShowField(Analysis.FieldReport report, bool reveal = true)
    {
        var view = report is { History: null, Coupling: null } ? new ObservationField(report) : null;
        var changes = report.Coupling == null ? null : new CouplingView(report.Coupling);
        var history = report.History == null ? null : new BoundaryView(report.History);
        graphVersion++;
        scan?.Cancel();
        scan = null;
        scanError = null;
        unread = !reveal;
        correlation?.Dispose();
        correlation = null;
        field = view;
        boundary = history;
        coupling = changes;
        showingField = true;
        Correlating = reveal;
    }

    internal void MatrixRelease()
    {
        Matrix?.Release();
        Field?.Release();
        Boundary?.Release();
    }
    private string? ScanStatus => scan != null ? "CORR ..." : scanError != null ? "CORR ERR" :
        unread && showingField ? "CORR READY" :
        unread && correlation is { Gaps.Length: > 0 } view ? $"GAP {view.Gaps.Length}" : null;

    private void StopScan()
    {
        graphVersion++;
        scan?.Cancel();
        scan = null;
        scanError = null;
        Correlating = unread = false;
        correlation?.Dispose();
        correlation = null;
        field = null;
        boundary = null;
        coupling = null;
        showingField = false;
        pair = null;
    }

    private void Correlate(string argument, bool background)
    {
        if (playbackDepth > 0) throw new IOException("Correlation unavailable in macros");
        if (argument.Length == 0 && !background)
        {
            if (scan != null) { Message = "CORR ..."; return; }
            if (scanError != null) { Message = scanError; scanError = null; return; }
            if (showingField && (field != null || boundary != null || coupling != null) || correlation != null)
            {
                graphVersion++;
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
        graphVersion++;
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
            showingField = false;
            field = null;
            boundary = null;
            coupling = null;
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
        if (token == ":" && HistoryDisplay) { BeginPrompt(":"); return; }
        if (Boundary is { } current)
        {
            if (current.Map != null && token is "<Esc>" or "q" or "f" or "s")
            {
                current.ReturnToHistory();
                if (token is "f" or "s") current.Key(token);
                return;
            }
        }
        if (token is "<Esc>" or "q") { MatrixRelease(); Correlating = false; return; }
        if (token == "<CR>")
        {
            if (Coupling is { } changes) changes.Key(token);
            else if (Boundary is { } history) VisitHistory(history, history.Primary, history.Secondary);
            else if (Field?.Expectation is { } reading) VisitExpectation(reading);
            else if (Field is { } chart)
            {
                var (first, second) = chart.Targets();
                if (first == null) { Message = "No source line"; return; }
                Visit(first, second);
            }
            else if (Matrix is { } view) Visit(view);
            return;
        }
        if (shifted)
            token = token switch { "j" => "h", "k" => "j", "l" => "k", ";" => "l", _ => token };
        if (token == "p" && showingField && field?.ToggleRequirements() == true) return;
        Matrix?.Key(token);
        Field?.Key(token);
        Boundary?.Key(token);
        Coupling?.Key(token);
    }

    internal void MatrixScroll(Point pt, bool horizontal, int delta)
    {
        Matrix?.Scroll(pt, horizontal, delta);
        Field?.Scroll(pt, horizontal, delta);
        if (HistoryDisplay)
        {
            epoch++;
            Boundary?.Scroll(pt, horizontal, delta);
            Coupling?.Scroll(pt, horizontal, delta);
        }
        redraw();
    }

    internal void MatrixMove(Point pt)
    {
        if (HistoryDisplay)
        {
            if (prompt == null && (Boundary?.Move(pt) == true || Coupling?.Move(pt) == true)) { epoch++; Message = null; redraw(); }
        }
        else if (Matrix?.Move(pt) == true || Field?.Move(pt) == true) redraw();
    }

    private void Visit(CorrelationView view) => Visit(view.Column, view.Row);

    private void VisitHistory(BoundaryView history, HistoricalSite x, HistoricalSite? y)
    {
        static SourcePoint Point(Analysis.SourceLocation site) => new(site.Path, site.Line, site.Text, default);
        Visit(Point(x.Use), y == null ? null : Point(y.Use), history, x, y);
    }

    private void Visit(SourcePoint column, SourcePoint? row, BoundaryView? history = null,
        HistoricalSite? first = null, HistoricalSite? second = null)
    {
        // Load both sides before changing the layout. Never reload a dirty
        // buffer or silently jump to a different line after an edit.
        var loaded = new Dictionary<string, Document>(history == null ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var folder = Folder;
        string DirectoryFor(string path) => history == null ? Path.GetDirectoryName(path)! : folder;
        Document Source(SourcePoint point, HistoricalSite? site)
        {
            if (site != null)
            {
                string key = site.Revision + ":" + point.Path;
                if (loaded.TryGetValue(key, out var other)) return other;
                string label = $"{point.Path}@{site.Revision[..10]}";
                var previous = buffers.FirstOrDefault(b => b.HistoricalName == label && b.HistoricalRevision == site.Revision &&
                    b.Path == null && !b.Dirty);
                if (previous != null) return previous;
                var snapshot = Document.Snapshot(label, site.Revision, string.Join("\n", history!.Lines(site.Use)));
                loaded.Add(key, snapshot);
                return snapshot;
            }
            if (!File.Exists(point.Path)) throw new IOException("Missing " + point.Path);
            var open = buffers.FirstOrDefault(b => Same(b.Path, point.Path));
            int n = point.Line - 1;
            bool Matches(Rope text) => n < text.Lines && text.Slice(text.Start(n), text.End(n) - text.Start(n)) == point.Text;
            if (!loaded.TryGetValue(point.Path, out var disk)) loaded.Add(point.Path, disk = Document.Open(point.Path));
            if (!Matches(disk.Text) || open != null && !Matches(open.Text))
                throw new IOException("Source changed at " + Path.GetFileName(point.Path) + ":" + point.Line);
            return open ?? disk;
        }
        var x = Source(column, first);
        if (row == null)
        {
            bool split = Doc.Dirty && Doc != x;
            if (split && Panes.All.Count >= 64) throw new IOException("Too many panes");
            if (loaded.ContainsValue(x)) Add(x, DirectoryFor(column.Path));
            Normal();
            if (split) Panes.Split(true, x);
            PlaceSource(x, column.Line, first?.Use.Column);
            Pane.Center(Pane.Rows / 2);
            MatrixRelease();
            Correlating = false;
            return;
        }
        var y = Source(row, second);
        PlacePair(x, y, column.Line, row.Line, () =>
        {
            foreach (var (path, document) in loaded)
                if (document == x || document == y) Add(document, DirectoryFor(path));
        }, first?.Use.Column, second?.Use.Column);
    }

    private void VisitExpectation(Analysis.Observation record)
    {
        Document Side(int i)
        {
            var cell = record.Cells[i];
            string name = ObservationField.ExpectTitle(i, cell) + "  " + record.Label;
            string text = ObservationField.ExpectValue(cell).ReplaceLineEndings("\n");
            return buffers.FirstOrDefault(b => b.Path == null && !b.Dirty && b.HistoricalRevision == "EXPECT" &&
                b.HistoricalName == name && b.Text.ToString() == text) ?? Document.Snapshot(name, "EXPECT", text);
        }
        var x = Side(0);
        var y = Side(1);
        int line = 1;
        string left = x.Text.ToString(), right = y.Text.ToString();
        int i = 0;
        for (; i < Math.Min(left.Length, right.Length) && left[i] == right[i]; i++)
            if (left[i] == '\n') line++;
        if (left == right) line = 1;
        PlacePair(x, y, line, line, () =>
        {
            if (!buffers.Contains(x)) Add(x, Folder);
            if (!buffers.Contains(y)) Add(y, Folder);
        });
    }

    private void PlacePair(Document x, Document y, int lineX, int lineY, Action register,
        int? colX = null, int? colY = null)
    {
        bool reuse = pair is { } old && Panes.All.Contains(old.Left) && Panes.All.Contains(old.Right)
            && (!old.Left.Document.Dirty || old.Left.Document == x)
            && (!old.Right.Document.Dirty || old.Right.Document == y);
        bool protect = !reuse && Doc.Dirty && Doc != x;
        if (Panes.All.Count + (reuse ? 0 : protect ? 2 : 1) > 64) throw new IOException("Too many panes");
        register();
        Normal();
        if (reuse) Panes.Activate(pair!.Value.Left);
        else if (protect) Panes.Split(true, x);
        PlaceSource(x, lineX, colX);
        var left = Pane;
        if (reuse) Panes.Activate(pair!.Value.Right);
        else Panes.Split(true, y);
        PlaceSource(y, lineY, colY);
        pair = (left, Pane);
        // Keep corresponding source positions on the same display row,
        // even when one is near the beginning of its file.
        int above = Math.Min(Math.Min(lineX, lineY) - 1, Math.Min(left.Rows, Pane.Rows) / 2);
        left.Center(above);
        Pane.Center(above);
        MatrixRelease();
        Correlating = false;
    }

    private void PlaceSource(Document document, int line, int? offset)
    {
        Show(document);
        Pane.ShowSource(reveal: true);
        At = offset == null ? First(line - 1) : Math.Min(Text.End(line - 1), Text.Start(line - 1) + offset.Value - 1);
        Clamp();
    }
}
