using System.Text.RegularExpressions;

namespace T80.Vi;

internal sealed partial class ViDesk
{
    private Completion? completion;
    private string[]? runtimeNames;
    internal string? PromptText => prompt;
    private static readonly Regex CommandStart = new(@"^:\s*(?:(?:%|\d+(?:,(?:\d+|\$))?)\s*)?");

    // Keep the original token and everything on either side of it. Cycling
    // must not repeatedly narrow the list or eat a bang, range or argument.
    private sealed class Completion(string original, int caret, int start, int end, string[] items)
    {
        internal readonly string Original = original;
        internal readonly int Caret = caret;
        internal readonly string[] Items = items;
        internal int Current = -1;
        private readonly List<(Rectangle Bounds, int Index)> hits = [];

        internal (string Text, int Caret) Select(int index)
        {
            Current = index;
            string value = Items[index];
            return (string.Concat(Original.AsSpan(0, start), value, Original.AsSpan(end)), start + value.Length);
        }

        internal int? Hit(Point point)
        {
            foreach (var hit in hits)
                if (hit.Bounds.Contains(point)) return hit.Index;
            return null;
        }

        internal void Draw(VgaSurface font, Rectangle area)
        {
            hits.Clear();
            int w = font.CellWidth, h = font.CellHeight;
            if (area.Height < 3 * h || area.Width < 4 * w || Current >= 0 && Items.Length == 1) return;
            int y = area.Bottom - 2 * h, x = area.X;
            font.Fill(new Rectangle(x, y, area.Width, h), VgaSurface.Black);
            int first = Math.Max(0, Current), used = Items[first].Length;
            while (first > 0 && used + 2 + Items[first - 1].Length <= area.Width / w)
                used += 2 + Items[--first].Length;
            for (int i = first; i < Items.Length; i++)
            {
                int width = Math.Min(Items[i].Length * w, area.Width);
                if (x + width > area.Right) break;
                var cell = new Rectangle(x, y, width, h);
                hits.Add((cell, i));
                bool selected = i == Current;
                if (selected) font.Fill(cell, VgaSurface.White);
                font.Print(Items[i], x, y, width, selected ? VgaSurface.Black : VgaSurface.Dim,
                    selected ? VgaSurface.White : VgaSurface.Black);
                x += width + 2 * w;
            }
        }
    }

    private void CompleteAt(int index)
    {
        browsing = null;
        (prompt, promptCaret) = completion!.Select(index);
    }

    private void CompletePrompt(string text, bool reverse)
    {
        if (completion is not { Current: >= 0, Items.Length: > 1 })
        {
            completion = null;
            // Keep the original picker, including :e<Tab> and :e!<Tab>.
            if (historyWindow == null && !HistoryDisplay && promptCaret == text.Length)
            {
                BeginExplorer(text);
                if (explorer != null) return;
            }
            completion = Suggestions(text, true);
        }
        if (completion == null) return;
        int n = completion.Items.Length;
        int index = completion.Current;
        CompleteAt(reverse ? (index <= 0 ? n - 1 : index - 1) : (index + 1) % n);
    }

    private bool Available(string action, bool range) =>
        (historyWindow == null || AllowsHistory(action)) && (!HistoryDisplay || AllowsHistoryDisplay(action)) &&
        (!range || AllowsRange(action)) && (!Pane.Markdown || AllowsMarkdown(action));

    private Completion? Suggestions(string text, bool requested)
    {
        int start = CommandStart.Match(text).Length;
        if (promptCaret < start) return null;
        int end = start + CommandLength(text[start..]);
        IEnumerable<string> choices;
        var comparison = StringComparison.Ordinal;
        string? command = null;
        if (promptCaret <= end)
        {
            bool range = text.AsSpan(1, start - 1).Trim().Length != 0;
            // The parser cannot see a substitute delimiter until its command
            // is complete. Preserve an existing pattern after a partial name.
            bool delimiter = promptCaret < end && !char.IsLetterOrDigit(text[promptCaret]) && text[promptCaret] != '-';
            if (delimiter) end = promptCaret;
            choices = map.Commands.Where(p => Available(p.Value, range) &&
                (!delimiter || p.Value == "substitute")).Select(p => p.Key);
            command = map.Command(text[start..promptCaret]);
        }
        else
        {
            string? action = map.Command(text[start..end]);
            if (action == null || action == "substitute") return null;
            start = end;
            if (start < text.Length && text[start] == '!') start++;
            if (start >= promptCaret || !char.IsWhiteSpace(text[start])) return null;
            while (start < promptCaret && char.IsWhiteSpace(text[start])) start++;
            end = text.Length;
            switch (action)
            {
                case "set":
                    start += text.AsSpan(start, promptCaret - start).LastIndexOf(' ') + 1;
                    end = text.IndexOf(' ', promptCaret);
                    if (end < 0) end = text.Length;
                    choices = Options.Keys;
                    break;
                case "runtime":
                    try { choices = runtimeNames ??= RuntimeFiles().Select(s => Path.GetFileNameWithoutExtension(s)!).ToArray(); }
                    catch (Exception ex) when (!requested && FileError(ex)) { return null; }
                    comparison = StringComparison.OrdinalIgnoreCase;
                    break;
                case "buffer":
                    choices = buffers.Select((d, i) => Path.GetFileName(d.Path) ?? (i + 1).ToString());
                    comparison = StringComparison.OrdinalIgnoreCase;
                    break;
                case "history": choices = [":", "/", "?"]; break;
                case "source" or "write" or "write-quit" or "save-quit" or "correlate" when requested:
                    if (action == "correlate")
                    {
                        int bar = text.IndexOf('|', start);
                        if (bar >= promptCaret) end = bar;
                        else if (bar >= 0)
                        {
                            start = bar + 1;
                            while (start < promptCaret && char.IsWhiteSpace(text[start])) start++;
                        }
                    }
                    if (start < promptCaret && text[start] == '"') start++;
                    if (end > start && text[end - 1] == '"') end--;
                    if (promptCaret > end) return null;
                    string path = text[start..promptCaret];
                    int slash = path.LastIndexOfAny(['\\', '/']);
                    start += slash + 1;
                    try
                    {
                        string folder = slash < 0 ? Folder : Path.GetFullPath(path[..(slash + 1)], Folder);
                        choices = new DirectoryInfo(folder).EnumerateFileSystemInfos()
                            .Select(f => f is DirectoryInfo ? f.Name + Path.DirectorySeparatorChar : f.Name).ToArray();
                    }
                    catch (Exception ex) when (FileError(ex)) { return null; }
                    comparison = StringComparison.OrdinalIgnoreCase;
                    break;
                default: return null;
            }
        }
        string prefix = text[start..promptCaret];
        if (!requested && prefix.Length == 0) return null;
        // A short alias such as :se should take the long spelling of the
        // same action first, even if a different command shares the prefix.
        var items = choices.Where(s => s.StartsWith(prefix, comparison))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => command != null && s != prefix && map.Command(s) == command)
            .ThenBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (items.Length == 0 || !requested && items.Length == 1 && items[0] == text[start..end]) return null;
        return new Completion(text, promptCaret, start, end, items);
    }
}
