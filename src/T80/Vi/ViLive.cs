namespace T80.Vi;

internal sealed partial class Document
{
    // A source buffer can outlive its transcript entry. Do not retain the view's
    // sample or field cache, or silently redirect an edit to a different block.
    private WeakReference<LiveView>? live;
    internal string? LiveOp { get; private init; }
    internal LiveView? LiveTarget => live?.TryGetTarget(out var view) == true ? view : null;

    internal void LiveApplied()
    {
        // The block now owns this source. An explicit :w to a file gives
        // the buffer a separate on-disk revision that F5 must never advance.
        if (Path == null) saved = current;
    }

    internal static Document ForLive(LiveView view)
    {
        var doc = new Document { live = new(view), LiveOp = view.Operation };
        doc.current = doc.saved = new State(Rope.From(Normalize(view.Source)));
        return doc;
    }
}

internal sealed partial class ViDesk
{
    internal Func<LiveView, bool>? FocusLive { get; set; }
    internal bool EditingLive(LiveView view) => Doc.LiveTarget == view;

    private Document LiveBuffer(LiveView view, string root)
    {
        view.BeforeEdit();
        image.Prepare();
        return buffers.FirstOrDefault(b => b.LiveTarget == view) ?? Add(Document.ForLive(view), root);
    }

    private string ClosedBlock => Doc.LiveOp switch
    {
        "weather" => "Weather block closed",
        "mist" => "Mist block closed",
        _ => "Listen block closed"
    };

    private void ApplyLive(string source, string value)
    {
        try
        {
            if (Doc.LiveTarget is not { IsDisposed: false } target || FocusLive?.Invoke(target) == false)
                throw new IOException(ClosedBlock);
            target.ApplySource(source, value);
            Doc.LiveApplied();
            Visible = false;
        }
        catch (IOException e) { Message = e.Message; }
    }
}
