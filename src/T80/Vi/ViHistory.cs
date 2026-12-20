using T80.Lisp;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private ViHistoryStore? historyStore;
    private Task historyWrites = Task.CompletedTask;
    private string? lastEx;
    private long? historyEpoch;

    // The scratch split has its own search and dot repeat. It never joins
    // the file/buffer list, so cancelling it cannot lose a document edit.
    private sealed record HistoryWindow(char Leader, ViPane Origin, string Pattern, bool Backward,
        Predicate<char>? Word, (string[] Keys, VisualExtent? Extent) Repeat);
    private HistoryWindow? historyWindow;

    private void LoadHistory(Func<ViHistoryStore>? provider)
    {
        if (provider == null) return;
        try
        {
            historyStore = provider();
            var (commands, searches) = historyStore.Load();
            commandHistory.AddRange(commands);
            searchHistory.AddRange(searches);
            PublishHistory();
        }
        catch (Exception ex) when (FileError(ex)) { Message = "Vi history: " + ex.Message; }
    }

    private void PublishHistory() => image.History = new([.. commandHistory], [.. searchHistory]);

    // Serialize writes outside the input loop. Closing the window drains
    // this queue without waiting for the UI thread or a Lisp evaluation.
    private void Persist(Action<ViHistoryStore> update)
    {
        if (historyStore is not { } store) return;
        var ui = SynchronizationContext.Current;
        historyWrites = historyWrites.ContinueWith(_ =>
        {
            try { update(store); }
            catch (Exception ex) when (FileError(ex))
            {
                if (disposed) return;
                ui?.Post(_ =>
                {
                    if (disposed) return;
                    Message = "Vi history: " + ex.Message;
                    redraw();
                }, null);
            }
        }, TaskScheduler.Default);
    }

    private void RememberHistory(char leader, string value)
    {
        if (!ViHistoryStore.Valid(value)) return;
        if (leader == ':')
        {
            // Opening the list should neither add itself nor displace @:.
            string name = value.TrimStart().Split([' ', '\t', '!'], 2)[0];
            if (map.Command(name) == "history") return;
            lastEx = value;
        }
        ViHistoryStore.Remember(History(leader), value);
        PublishHistory();
        // A leading space after the colon keeps a command in this window only.
        if (leader != ':' || !char.IsWhiteSpace(value[0]))
            Persist(store => store.Append(leader != ':', value));
    }

    private void RepeatEx()
    {
        if (lastEx == null) throw new IOException("No previous command in this window");
        int times = Count;
        EndCommand();
        while (times-- > 0 && Visible)
        {
            if (--playbackBudget < 0) throw new IOException("Repeat limit");
            Ex(lastEx);
            if (Message != null || !Pending.IsCompleted || AiWorking || Correlating) break;
        }
    }

    private void HistoryCommand(string arg, bool clear)
    {
        if (operatorToken.HasValue || playbackDepth != 0 || recorder != 0)
            throw new IOException("History requires interactive input");
        char leader = arg.Length == 0 ? ':' : arg[0];
        if (leader is not (':' or '/' or '?')) throw new IOException("Expected : / or ?");
        if (clear)
        {
            if (arg.Length > 1) throw new IOException("Unexpected history argument");
            bool? search = arg.Length == 0 ? null : leader != ':';
            if (search != true) { commandHistory.Clear(); lastEx = null; }
            if (search != false) searchHistory.Clear();
            PublishHistory();
            Persist(store => store.Clear(search));
            return;
        }
        if (!Pending.IsCompleted || AiWorking) throw new IOException("Editor busy");
        if (Panes.All.Count >= 64) throw new IOException("Too many panes");
        string filter = arg.Length <= 1 ? "" : arg[1..].TrimStart();
        historyEpoch = epoch;
        Pending = ReadHistory(leader, filter);
    }

    private async Task ReadHistory(char leader, string filter)
    {
        int generation = image.Generation;
        long ticket = epoch;
        var origin = Pane;
        try
        {
            var reply = await image.Ask(new Request("vi-history", filter, Key: leader.ToString()), generation);
            if (disposed || !Visible || ticket != epoch || generation != image.Generation || origin != Pane) return;
            if (reply.Error != null) { Message = reply.Error; return; }
            var scratch = Document.Snapshot(leader == ':' ? "[commands]" : $"[search {leader}]", "", reply.Value);
            historyWindow = new(leader, origin, pattern, backward, continuesWord, repeat);
            folders.Add(scratch, Folder);
            Panes.Split(false, scratch);
            pattern = "";
            continuesWord = null;
            backward = false;
            repeat = ([], null);
            Normal();
            At = Text.Start(Last);
        }
        finally
        {
            historyEpoch = null;
            if (!disposed) redraw();
        }
    }

    private void CloseHistory()
    {
        if (historyWindow is not { } window) return;
        historyWindow = null;
        Normal();
        folders.Remove(Doc);
        Panes.Close();
        Panes.Activate(window.Origin);
        (pattern, backward, continuesWord, repeat) =
            (window.Pattern, window.Backward, window.Word, window.Repeat);
        Message = null;
    }

    private void AcceptHistory()
    {
        char leader = historyWindow!.Leader;
        string line = Text.Slice(Start, End - Start);
        CloseHistory();
        if (line.Length == 0) return;
        command.Add(leader.ToString());
        SubmitPrompt(leader + line);
    }
}
