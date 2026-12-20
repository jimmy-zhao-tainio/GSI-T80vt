using System.Text;

namespace T80.Vi;

// Each UTF-8 line starts with ':' or '/'. The remainder is literal text,
// including any leading spaces, quotes or Lisp reader syntax.
internal sealed class ViHistoryStore(string path)
{
    internal const int Limit = 100, EntryLimit = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string file = Path.GetFullPath(path);

    internal static ViHistoryStore Local()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (root.Length == 0) throw new IOException("Local application data unavailable.");
        return new(Path.Combine(root, "GSI-T80vt", "vi-history"));
    }

    internal (string[] Commands, string[] Searches) Load()
    {
        var (commands, searches) = Read();
        return (commands.ToArray(), searches.ToArray());
    }

    internal void Append(bool search, string text)
    {
        if (Valid(text)) Update(search, text);
    }

    internal void Clear(bool? search = null) => Update(search, null);

    internal static bool Valid(ReadOnlySpan<char> text) =>
        text.Length is > 0 and <= EntryLimit && text.IndexOfAny('\r', '\n', '\0') < 0;

    internal static void Remember(List<string> entries, string text)
    {
        entries.Remove(text);
        entries.Add(text);
        if (entries.Count > Limit) entries.RemoveAt(0);
    }

    private (List<string> Commands, List<string> Searches) Read()
    {
        List<string> commands = [], searches = [];
        FileStream input;
        try { input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return (commands, searches); }
        catch (DirectoryNotFoundException) { return (commands, searches); }
        using (input)
        {
            if (input.Length > 2 * Limit * (3 * EntryLimit + 3))
                throw new IOException("Vi history exceeds its size limit.");
            using var reader = new StreamReader(input, Utf8, detectEncodingFromByteOrderMarks: false);
            while (reader.ReadLine() is { } line)
                if (line.Length > 1 && line[0] is ':' or '/' && Valid(line.AsSpan(1)))
                    Remember(line[0] == '/' ? searches : commands, line[1..]);
        }
        return (commands, searches);
    }

    // Lock a stable sibling because the history file itself gets replaced.
    // Only retry contention with another window, and only briefly.
    private FileStream Lock()
    {
        long start = Environment.TickCount64;
        while (true)
        {
            try { return File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && Environment.TickCount64 - start < 500)
            {
                Thread.Sleep(10);
            }
        }
    }

    private void Update(bool? search, string? text)
    {
        string folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        using var guard = Lock();
        if (search == null) { File.Delete(file); return; }
        // Always start with the latest published state, never a window's
        // startup snapshot. This also keeps a clear from being undone.
        var (commands, searches) = Read();
        var entries = search.Value ? searches : commands;
        if (text == null) entries.Clear();
        else Remember(entries, text);

        string temp = Path.Combine(folder, Path.GetRandomFileName());
        var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            using (var writer = new StreamWriter(output, Utf8))
            {
                foreach (string command in commands) writer.WriteLine(":" + command);
                foreach (string pattern in searches) writer.WriteLine("/" + pattern);
            }
            File.Move(temp, file, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
