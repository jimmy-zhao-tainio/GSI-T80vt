using T80.Lisp;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private bool MarkdownSource => Path.GetExtension(Doc.Path)?.ToLowerInvariant() is ".md" or ".markdown" ||
        Panes.All.Any(p => p.Document == Doc && p.Markdown) ||
        Doc.Path == null && Text.Length <= MarkdownPage.MaxLength && MarkdownPage.FenceAt(Text.ToString(), At) != null;

    internal bool CellAtCaret => live != null || Preview?.CellSlot(At) != null;

    private ViPane? Preview => Pane.Markdown ? Pane :
        Panes.All.FirstOrDefault(p => p.Document == Doc && p.Markdown);

    private void RunCell(bool clear)
    {
        if (playbackDepth != 0 || recorder != 0 || operatorToken.HasValue)
            throw new IOException("Cell requires interactive input");
        if (!Pending.IsCompleted) throw new IOException("Lisp busy");
        if (Text.Length > MarkdownPage.MaxLength) throw new IOException("Markdown page too large");
        var fence = MarkdownPage.FenceAt(Text.ToString(), At) ??
            throw new IOException("No complete Lisp block here");
        if (clear) { Doc.SetCell(fence, null); return; }
        if (string.IsNullOrWhiteSpace(fence.Code)) throw new IOException("Empty Lisp block");

        // Establish that a preview can be laid out before executing anything.
        var preview = Preview;
        if (preview == null)
        {
            var origin = Pane;
            Split("vsplit", "");
            preview = Pane;
            if (!preview.ShowMarkdown())
            {
                Panes.Close();
                throw new IOException("Unable to display Markdown");
            }
            Panes.Activate(origin);
        }
        var request = new Request("eval", fence.Code,
            Directory: Path.TrimEndingDirectorySeparator(Folder) + Path.DirectorySeparatorChar);
        Pending = EvaluateCell(request, fence, preview);
    }

    private async Task EvaluateCell(Request request, MdFence fence, ViPane preview)
    {
        int generation = image.Generation;
        var doc = Doc;
        long revision = doc.Revision, ticket = epoch;
        var reply = await image.Ask(request, generation);
        if (disposed || generation != image.Generation) return;
        // A caret move is harmless. Never attach a delayed result to a
        // different revision, even if it has a block at the same offset.
        if (doc.Revision != revision || !buffers.Contains(doc))
        {
            if (reply.Handle != 0) _ = image.Ask(new Request("drop", Handle: reply.Handle), generation);
            if (Visible && Doc == doc && prompt == null && Message == null)
                Message = reply.Error ?? "Cell result discarded after edit";
        }
        else if (reply.Error != null)
        {
            doc.SetCell(fence, null);
            if (Visible && Doc == doc) Message = reply.Error;
        }
        else
        {
            doc.SetCell(fence, new Result(image, generation, reply, "", inline: true));
            if (Visible && ticket == epoch && preview.Document == doc && Panes.All.Contains(preview) &&
                preview.CellSlot(fence.Start) is { } slot)
                preview.RevealCell(slot);
        }
        redraw();
    }

    internal bool OpenRecipe(InspectionView view, bool portable, string? folder)
    {
        try
        {
            string code = view.Model.Recipe(portable);
            LeaveCell();
            Open(directory: folder);
            if (Message != null) throw new IOException(Message);
            Doc.Replace(0, 0, code, 0, 0);
            Pane.SoftWrap = true;
            At = 0;
            redraw();
            return true;
        }
        catch (Exception ex) when (FileError(ex))
        {
            view.Model.Notice = ex.Message;
            return false;
        }
    }

    private sealed record CellFocus(ViPane Pane, ViPane ReturnTo, Result Result);
    private CellFocus? live;
    private Point? networkOrigin;
    private int cellEvents;
    internal bool DraggingCell => networkOrigin.HasValue;

    private void ClearCells()
    {
        LeaveCell();
        foreach (var doc in buffers) doc.ClearCells();
    }

    private void LeaveCell()
    {
        if (live == null) return;
        ReleaseCell();
        live.Pane.InCell = false;
        if (Panes.All.Contains(live.ReturnTo)) Panes.Activate(live.ReturnTo);
        live = null;
    }

    private bool FocusCell(ViPane preview, MdSlot slot, ViPane? returnTo = null)
    {
        if (preview.Document.Cell(slot.Fence) is not { } result || !Pending.IsCompleted ||
            recorder != 0 || playbackDepth != 0 || operatorToken.HasValue) return false;
        Normal();
        live = new(preview, returnTo ?? Pane, result);
        Panes.Activate(preview);
        preview.InCell = true;
        preview.RevealCell(slot, preserveScroll: returnTo != null);
        return true;
    }

    private bool CellKey(string token)
    {
        if (live == null)
        {
            if (insert || Visual || waiting != null || command.Count != 0 || prompt != null || historyWindow != null ||
                (token != "<F6>" && !(token == "<CR>" && Pane.Markdown))) return false;
            return Preview is { } preview && preview.CellSlot(At) is { } slot && FocusCell(preview, slot);
        }
        if (live.Result.Inspector is { } inspector)
        {
            if (inspector.Filtering)
            {
                if (token.Length == 1) inspector.Type(token[0]);
                else inspector.Key(token switch { "<Esc>" => "ESCAPE", "<CR>" => "ENTER", "<BS>" => "BACK", _ => "" });
                return true;
            }
            if (token is "l" or "L" or "m" or "M")
            {
                OpenRecipe(inspector, token is "m" or "M", Folder);
                return true;
            }
        }
        if (token is "<Esc>" or "q" or "Q" or "<F6>" || live.Result.Released)
        {
            LeaveCell();
            return true;
        }
        if (token[0] == '\0') return true;
        string key = token switch
        {
            " " => "SPACE", "<CR>" => "ENTER", "<BS>" => "BACK", "<Del>" => "DELETE",
            "<F5>" => "", "<PageUp>" => "PAGEUP", "<PageDown>" => "PAGEDOWN",
            _ when token.Length == 1 && char.IsAsciiDigit(token[0]) => "D" + token,
            _ => token.Trim('<', '>').ToUpperInvariant()
        };
        SendCell(live.Result, key);
        return true;
    }

    private void SendCell(Result result, string key, Point? at = null)
    {
        if (cellEvents < 8 && (!result.RoomSetup || cellEvents == 0)) Pending = Send();

        async Task Send()
        {
            cellEvents++;
            try { await result.Send(key, at, redraw); }
            finally
            {
                cellEvents--;
                if (!disposed) redraw();
            }
        }
    }

    private bool PickCell(Point point, bool twice, bool pan)
    {
        if (Panes.Hit(point) is not { } pane || pane.CellHit(point) is not { } slot) return false;
        var back = live?.Pane == pane ? live.ReturnTo : pane;
        if (live != null && !Pending.IsCompleted) return true;
        LeaveCell();
        if (!FocusCell(pane, slot, back)) return true;
        epoch++;
        Message = null;
        var origin = pane.CellArea(slot).Location;
        var local = new Point(point.X - origin.X, point.Y - origin.Y);
        var result = live!.Result;
        if (result.NetworkPress(local, pan, twice)) networkOrigin = origin;
        else if (!pan) SendCell(result, twice && result.Inspector != null ? "DOUBLE" : "CLICK", local);
        redraw();
        return true;
    }

    internal bool CellWheel(Point point, int delta, Func<int> steps)
    {
        if (live == null || Pane.CellHit(point) is not { } slot || Doc.Cell(slot.Fence) != live.Result) return false;
        var area = Pane.CellArea(slot);
        var local = new Point(point.X - area.X, point.Y - area.Y);
        if (!live.Result.NetworkWheel(local, -delta / 120d))
        {
            int amount = steps();
            for (int i = 0; i < Math.Abs(amount); i++)
                SendCell(live.Result, amount < 0 ? "WHEEL-UP" : "WHEEL-DOWN", local);
        }
        redraw();
        return true;
    }

    internal void DragCell(Point point)
    {
        if (networkOrigin is not { } origin) return;
        live?.Result.NetworkDrag(new Point(point.X - origin.X, point.Y - origin.Y));
        redraw();
    }

    internal void ReleaseCell()
    {
        if (networkOrigin == null) return;
        live?.Result.NetworkRelease();
        networkOrigin = null;
    }
}
