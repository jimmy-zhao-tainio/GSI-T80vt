namespace T80.Vi;

internal sealed partial class ViDesk
{
    private Document Add(Document document, string folder)
    {
        buffers.Add(document);
        folders.Add(document, folder);
        // Start only the bundled image. The file stays inert until evaluation.
        if (Path.GetExtension(document.Path)?.ToLowerInvariant() is ".lisp" or ".lsp" or ".cl")
            image.Prepare();
        return document;
    }

    private void Forget(Document document)
    {
        document.ClearCells();
        buffers.Remove(document);
        folders.Remove(document);
        positions.Remove(document);
    }

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private string Resolve(string arg) => Path.GetFullPath(arg.Trim().Trim('"'), Folder);
    private Document Get(string path) => buffers.FirstOrDefault(b => Same(b.Path, path)) ??
        Add(Document.Open(path), Path.GetDirectoryName(path)!);

    private void Show(Document document)
    {
        if (document == Doc) return;
        positions[Doc] = At;
        Panes.SetDocument(document);
        At = positions.GetValueOrDefault(document);
        Clamp();
    }

    private void Switch(string action, string arg)
    {
        int index = buffers.IndexOf(Doc);
        if (action == "buffer-prev") index = (index + buffers.Count - 1) % buffers.Count;
        else if (action == "buffer-next") index = (index + 1) % buffers.Count;
        else if (int.TryParse(arg, out int number)) index = number - 1;
        else index = buffers.FindIndex(b => Same(Path.GetFileName(b.Path), arg));
        if ((uint)index >= (uint)buffers.Count) throw new IOException("No such buffer");
        Show(buffers[index]);
    }

    private void EditFile(string? arg, bool force, bool scratch)
    {
        var old = Doc;
        string? path = scratch ? null : arg == null ? old.Path : Resolve(arg);
        bool reload = !scratch && (arg == null || path != null && Same(old.Path, path));
        bool unique = Panes.All.Count(p => p.Document == old) == 1;
        if (old.Dirty && !force && (unique || reload)) throw new IOException("Unsaved changes");
        if (reload)
        {
            if (path == null && !force) throw new IOException("No file name");
            var fresh = path == null ? new Document() : Document.Open(path);
            int index = buffers.IndexOf(old);
            string folder = Folder;
            Forget(old);
            buffers.Insert(index, fresh);
            folders[fresh] = folder;
            foreach (var pane in Panes.All.Where(p => p.Document == old)) pane.SetDocument(fresh);
            return;
        }
        Show(path != null ? Get(path) : Add(new Document(), Folder));
        if (unique && (force || (old.Path == null && !old.Dirty))) Forget(old);
    }

    private void Save(string arg, bool force)
    {
        string? target = arg.Length == 0 ? null : Resolve(arg);
        if (target != null && buffers.Any(b => b != Doc && Same(b.Path, target)))
            throw new IOException("File already open in another buffer");
        Doc.Save(target, force);
        Message = Doc.Path;
    }

    private void Split(string action, string arg)
    {
        if (Panes.All.Count >= 64) throw new IOException("Too many panes");
        var doc = action is "new-split" or "new-vsplit" ? Add(new Document(), Folder) :
            arg.Length == 0 ? Doc : Get(Resolve(arg));
        Panes.Split(action is "vsplit" or "new-vsplit", doc);
    }

    private void Quit(bool all, bool force)
    {
        if (!all && Panes.All.Count > 1)
        {
            var old = Doc;
            bool lastView = Panes.All.Count(p => p.Document == old) == 1;
            if (lastView && old.Dirty && !force) throw new IOException("Unsaved changes");
            positions[old] = At;
            Panes.Close();
            if (lastView && force) Forget(old);
            return;
        }
        if (buffers.Any(b => b.Dirty && (!force || (!all && b != Doc))))
            throw new IOException("Unsaved changes");
        ResetAi();
        StopScan();
        ClearCells();
        Panes.Dispose();
        buffers.Clear();
        folders.Clear();
        positions.Clear();
        Panes = new ViPanes(Add(new Document(), Environment.CurrentDirectory));
        recorder = '\0';
        recording.Clear();
        Message = null;
        Visible = false;
        LastPaneClosed?.Invoke();
    }
}
