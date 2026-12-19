using T80.Lisp;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    internal delegate Task<string> AskOperator(string prompt,
        Func<string, CancellationToken, Task<string>> evaluate,
        Func<string, string, CancellationToken, Task<string>> editor, CancellationToken token);
    internal AskOperator Assistant { get; set; } = CodexClient.Ask;
    internal bool AiWorking => aiRequest != null;
    internal Task AiPending { get; private set; } = Task.CompletedTask;
    private CancellationTokenSource? aiRequest;
    private string? aiAnswer, aiCode, aiFolder;
    private bool aiReady, discardedEdits;
    private Result? pendingInstrument;
    private string? AiStatus => aiRequest != null ? "AI" : aiReady ? "AI READY" : null;

    private void ResetAi()
    {
        aiRequest?.Cancel();
        aiRequest = null;
        pendingInstrument?.Dispose();
        pendingInstrument = null;
        aiReady = false;
        aiAnswer = aiCode = aiFolder = null;
    }

    private void AskEditor(string question, Range? selected)
    {
        if (playbackDepth > 0) throw new IOException("AI unavailable in macros");
        if (aiRequest != null) throw new IOException("AI busy");
        if (question.Length == 0)
        {
            if (pendingInstrument == null) ShowAnswer();
            else ShowInstrument();
            return;
        }

        Range range = selected ?? new Range(0, Text.Length);
        if (question.Length > 8192) throw new IOException("AI question exceeds 8192 characters");
        var context = new ViContext(null, Doc.Id, Doc.Path, At, range.Lo, range.Hi, selected != null, Count,
            question, Doc.Dirty, Pane.SoftWrap);
        aiRequest = new CancellationTokenSource();
        AiPending = Ask(context, aiRequest);
    }

    private async Task Ask(ViContext context, CancellationTokenSource request)
    {
        var doc = Doc;
        long revision = doc.Revision, ticket = epoch;
        int generation = image.Generation;
        bool operated = false, searched = false;
        using var turn = new ViAiTurn(image, generation, Text, context, Folder, Pane.Markdown);
        bool Active() => !disposed && generation == image.Generation && aiRequest == request && !request.IsCancellationRequested;
        bool Current() => Active() && Visible && ticket == epoch && doc == Doc && revision == doc.Revision;

        Task<string> EvaluateLisp(string source, CancellationToken token)
        {
            if (!Current()) throw new IOException("Editor changed during AI request");
            if (Correlating && Boundary == null) throw new IOException("Leave the matrix before using Vi Lisp");
            return turn.Evaluate(source, token);
        }

        async Task<string> Editor(string operation, string value, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (operation == "search" && Active())
            {
                searched = true;
                // Read frozen evidence without applying staged edits or
                // rebasing a stale turn onto the user's current document.
                if (!SearchVisitsEditor(value)) return SearchCommand(value);
            }
            if (!Current()) throw new IOException("Editor changed during AI request");
            if (operation == "state") return EditorState();
            if (operation == "commands") return map.Describe();
            if (!Pending.IsCompleted) throw new IOException("Lisp busy");
            var run = operation == "search" ? null : PrepareEditorAction(operation, value, token);
            // A native command may read, save, switch or close this document.
            // It must see any preceding staged Lisp edits in the same order.
            var update = turn.Update;
            ApplyUpdate(update);
            bool sameRegion = update.Changes.Length == 0;
            long before = Doc.Revision;
            string? reply = null;
            try
            {
                if (run == null) reply = SearchCommand(value);
                else await run();
                operated = true;
            }
            finally
            {
                if (ticket == epoch && Visible && !disposed)
                {
                    Range? region = null;
                    if (Visual)
                    {
                        var (lo, hi) = Selection();
                        region = new Range(lo, hi);
                    }
                    else if (sameRegion && doc == Doc && before == Doc.Revision && context.Region)
                        region = new Range(context.Start, context.End);
                    doc = Doc;
                    revision = doc.Revision;
                    context = new ViContext(null, doc.Id, doc.Path, At, region?.Lo ?? 0, region?.Hi ?? Text.Length,
                        region != null, 1, context.Argument, doc.Dirty, Pane.SoftWrap);
                    turn.Retarget(Text, context, Folder, Pane.Markdown);
                    redraw();
                }
            }
            if (ticket != epoch) throw new IOException("Editor changed during AI request");
            return reply ?? (Visible ? EditorState() : "Editor closed or displaying an instrument.");
        }

        try
        {
            string prompt = turn.Prompt(map.RuntimeCommands, EditorState());
            string answer = await Assistant(prompt, EvaluateLisp, Editor, request.Token);
            if (disposed || request.IsCancellationRequested || generation != image.Generation) return;
            aiFolder = Path.GetDirectoryName(context.File) ?? folders.GetValueOrDefault(doc) ?? Environment.CurrentDirectory;
            aiAnswer = answer;
            aiCode = turn.Code;
            aiReady = true;
            pendingInstrument?.Dispose();
            pendingInstrument = DisplayResult == null ? null : turn.TakeView();

            // Do not steal focus or replay edits over a newer revision.
            // A late answer is still available via :ai.
            var update = turn.Update;
            bool current = Current();
            discardedEdits = !current && update.Changes.Length > 0;
            if (!current) return;
            ApplyUpdate(update);
            if (pendingInstrument != null) ShowInstrument();
            else if (operated || update.Correlation != null || update.SearchVisit != null || update.Field != null || update.Boundary != null)
            {
                aiReady = false;
                Message = update.Message ?? Message;
            }
            else if (update.Changes.Length != 0 || update.Point != null || update.Message != null || update.Status != null)
                Message = update.Message;
            else if (!searched && !update.Searched) ShowAnswer();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (FileError(ex) || ex is InvalidOperationException or TimeoutException)
        {
            if (!disposed && !request.IsCancellationRequested && epoch == ticket)
                Message = "AI  " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            if (aiRequest == request) aiRequest = null;
            request.Cancel();
            request.Dispose();
            if (!disposed) redraw();
        }
    }

    private void ShowAiCode()
    {
        if (string.IsNullOrEmpty(aiCode)) throw new IOException("No AI Lisp forms");
        OpenAnswer(aiCode, false);
    }

    private void ShowInstrument()
    {
        var view = pendingInstrument!;
        pendingInstrument = null;
        Visible = false;
        aiReady = false;
        DisplayResult!(view);
    }

    private void ShowAnswer()
    {
        if (aiAnswer == null) throw new IOException("No AI answer");
        OpenAnswer(aiAnswer, true);
        if (discardedEdits) Message = "AI edits discarded after further input";
        aiReady = false;
    }

    private void OpenAnswer(string body, bool markdown)
    {
        // A saved answer or edited scratch buffer belongs to the user.
        static bool Disposable(Document d) => d.IsAnswer && d.Path == null && !d.Dirty;
        var reuse = Panes.All.FirstOrDefault(p => Disposable(p.Document));
        if (reuse == null && Panes.All.Count >= 64) throw new IOException("Too many panes");
        var result = Add(Document.Answer(body), aiFolder!);
        if (reuse != null)
        {
            Panes.Activate(reuse);
            Panes.SetDocument(result);
        }
        else Panes.Split(Pane.WholeColumns >= 104, result);
        foreach (var old in buffers.Where(d => Disposable(d) && Panes.All.All(p => p.Document != d)).ToArray())
            Forget(old);
        if (markdown && !Pane.ShowMarkdown()) Pane.SoftWrap = true;
    }
}
