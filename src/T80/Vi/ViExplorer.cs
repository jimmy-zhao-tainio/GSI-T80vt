namespace T80.Vi;

internal sealed partial class ViDesk
{
    private FileExplorer? explorer;
    internal bool Exploring => explorer != null;

    internal void ScrollExplorer(int rows)
    {
        if (explorer != null && rows != 0 && explorer.Move(rows)) redraw();
    }

    private void BeginExplorer(string text)
    {
        int start = 1;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        string name = text[start..end];
        var action = map.Command(name.EndsWith('!') ? name[..^1] : name);
        if (action is not ("edit" or "split" or "vsplit")) return;

        browsing = null;
        explorer = new FileExplorer(":" + name + " ", Folder, text[end..].TrimStart().Trim('"'));
        prompt = explorer.Prompt;
        promptCaret = prompt.Length;
    }

    private void Explore(string token)
    {
        var list = explorer!;
        if (list.Key(token) is { } path)
        {
            // Submit one literal path through the original Ex route. History,
            // macros and the unsaved-buffer checks must see the same command.
            explorer = null;
            SubmitPrompt(list.Leader + "\"" + path + "\"");
            return;
        }
        prompt = list.Prompt;
        promptCaret = prompt.Length;
    }

    private sealed class FileExplorer
    {
        private sealed record Entry(string Name, bool Folder, long Size, DateTime Modified);
        private Entry[] entries = [], matches = [];
        private string directory, filter = "";
        private int current, top, rows = 10, cellHeight;
        private Rectangle panel;
        internal string Leader { get; }
        internal string Prompt => Leader + filter;

        internal FileExplorer(string leader, string folder, string initial)
        {
            Leader = leader;
            directory = folder;
            Filter(initial);
        }

        // Snapshot names and metadata once on entering a directory. Typing,
        // moving the cursor and repainting use only this snapshot.
        private void Load(string path)
        {
            var info = new DirectoryInfo(path);
            var items = info.EnumerateFileSystemInfos()
                .Select(f => new Entry(f.Name, f is DirectoryInfo, f is FileInfo file ? file.Length : 0, f.LastWriteTime))
                .OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (info.Parent != null) items.Insert(0, new Entry("..", true, 0, default));
            entries = items.ToArray();
            directory = Path.TrimEndingDirectorySeparator(info.FullName);
        }

        private void Filter(string value)
        {
            int slash = value.LastIndexOfAny(['\\', '/']);
            if (slash >= 0)
            {
                Load(Path.GetFullPath(value[..(slash + 1)], directory));
                value = value[(slash + 1)..];
            }
            else if (entries.Length == 0) Load(directory);
            filter = value;
            matches = filter.Length == 0 ? entries :
                entries.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => Same(e.Name, filter))
                    .ThenByDescending(e => e.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
            top = current = 0;
            if (filter.Length == 0 && matches.Length > 1 && matches[0].Name == "..") current = 1;
        }

        private void Parent()
        {
            if (Directory.GetParent(directory) is not { } parent) return;
            string child = Path.GetFileName(directory);
            Load(parent.FullName);
            Filter("");
            int previous = Array.FindIndex(matches, item => Same(item.Name, child));
            if (previous >= 0) current = previous;
        }

        internal bool Move(int amount)
        {
            int old = current;
            current = (int)Math.Clamp((long)current + amount, 0, Math.Max(0, matches.Length - 1));
            return old != current;
        }

        internal string? Key(string token)
        {
            switch (token)
            {
                case "<Up>": Move(-1); break;
                case "<Down>": Move(1); break;
                case "<Home>": current = 0; break;
                case "<End>": current = Math.Max(0, matches.Length - 1); break;
                case "<PageUp>": Move(-rows); break;
                case "<PageDown>": Move(rows); break;
                case "<Tab>": if (!Move(1)) current = 0; break;
                case "<S-Tab>": if (!Move(-1)) current = Math.Max(0, matches.Length - 1); break;
                case "<Left>": Parent(); break;
                case "<BS>" when filter.Length == 0: Parent(); break;
                case "<BS>": Filter(filter[..Before(filter, filter.Length, 0)]); break;
                case "<C-u>": Filter(""); break;
                case "<CR>" or "<Right>" when matches.Length != 0:
                    var item = matches[current];
                    string path = Path.Combine(directory, item.Name);
                    if (item.Name == "..") Parent();
                    else if (item.Folder) { Load(path); Filter(""); }
                    else if (token == "<CR>") return path;
                    break;
                default:
                    if (token[0] == '\0') Filter(filter + token[1..].Replace("\n", "").Trim('"'));
                    else if (token.Length == 1) Filter(filter + token);
                    break;
            }
            return null;
        }

        internal bool Pick(Point point, out bool selected)
        {
            selected = false;
            if (!panel.Contains(point)) return false;
            int index = top + (point.Y - panel.Y) / cellHeight - 1;
            if (index >= top && index < matches.Length)
            {
                selected = true;
                current = index;
            }
            return true;
        }

        internal void Draw(VgaSurface font, Rectangle area)
        {
            int w = font.CellWidth, columns = area.Width / w;
            int h = cellHeight = font.CellHeight;
            int available = area.Height / h - 2; // Directory strip and command line.
            if (available < 1 || columns < 1) { panel = Rectangle.Empty; return; }
            rows = Math.Min(available, Math.Min(14, Math.Max(1, entries.Length)));
            top = Math.Clamp(top, Math.Max(0, current - rows + 1), Math.Min(current, Math.Max(0, matches.Length - rows)));
            panel = new Rectangle(area.Left, area.Bottom - (rows + 2) * h, columns * w, (rows + 1) * h);
            font.Fill(panel, VgaSurface.Black);
            var strip = new Rectangle(panel.Left, panel.Top, panel.Width, h);
            font.Fill(strip, VgaSurface.Dim);
            string count = $"{(matches.Length == 0 ? 0 : current + 1)}/{matches.Length} ";
            int margin = columns > 4 ? w : 0;
            int right = panel.Right;
            if (columns >= count.Length + 6)
            {
                right -= w * (count.Length + 1);
                font.Print(count, right + w, strip.Y, panel.Right - right - w, VgaSurface.Black, VgaSurface.Dim);
            }
            int width = right - panel.Left - margin;
            font.Print(Tail(directory, width / w), panel.X + margin, strip.Y, width, VgaSurface.Black, VgaSurface.Dim);
            for (int i = 0; i < rows && top + i < matches.Length; i++)
            {
                int at = top + i, y = strip.Bottom + i * h;
                var entry = matches[at];
                int paper = current == at ? VgaSurface.White : VgaSurface.Black;
                int ink = current == at ? VgaSurface.Black : VgaSurface.White;
                int dim = current == at ? VgaSurface.Black : VgaSurface.Dim;
                if (current == at) font.Fill(new Rectangle(panel.X, y, panel.Width, h), paper);
                int limit = panel.Right - margin;
                if (columns >= 52 && entry.Modified != default)
                {
                    limit -= 16 * w;
                    font.Print(entry.Modified.ToString("yyyy-MM-dd HH:mm"), limit, y, 16 * w, dim, paper);
                    limit -= 2 * w;
                }
                if (columns >= 30 && !entry.Folder)
                {
                    string size = entry.Size.ToString();
                    limit -= size.Length * w;
                    font.Print(size, limit, y, size.Length * w, dim, paper);
                    limit -= 2 * w;
                }
                string label = entry.Name + (entry.Folder ? "\\" : "");
                font.Print(label, panel.X + margin, y, limit - panel.X - margin, ink, paper);
            }
        }

        private static string Tail(string path, int cells)
        {
            if (path.Length <= cells) return path;
            int start = path.Length;
            for (int i = 1; i < cells && start > 0; i++) start = Before(path, start, 0);
            return start == 0 ? path : "~" + path[start..];
        }
    }
}
