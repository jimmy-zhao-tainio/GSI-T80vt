using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.IO.Compression;
using System.Text;

namespace T80.Analysis;

// Only committed regular files. Never consult a checkout, package manager,
// build target, analyzer, generator or a path read from a project on disk.
internal sealed class BoundarySources(HistoryGit git, CancellationToken token)
{
    internal sealed class File(string path, string id, string source)
    {
        public readonly string Id = id, Text = source;
        private SyntaxTree? tree;
        public SyntaxTree Tree => tree ??= CSharpSyntaxTree.ParseText(Text, path: path);
        private HashSet<string>? filter;
        private SimpleNameSyntax[]? matches;
        internal SimpleNameSyntax[] Names(HashSet<string> names, CancellationToken token)
        {
            if (matches == null || !names.SetEquals(filter!))
            {
                if (names.Count < 8 && !names.Any(n => Text.Contains(n, StringComparison.Ordinal)) && !Text.Contains('\\'))
                    matches = [];
                else matches = [.. Tree.GetRoot(token).DescendantNodes().OfType<SimpleNameSyntax>()
                    .Where(n => names.Contains(n.Identifier.ValueText))];
                filter = names;
            }
            return matches;
        }
    }

    private Dictionary<string, File> previous = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, byte[]> Archive = new(StringComparer.Ordinal);
    private long archived;

    internal void Keep(string path)
    {
        var file = previous[path];
        if (Archive.ContainsKey(file.Id)) return;
        using var stream = new MemoryStream();
        using (var zip = new BrotliStream(stream, CompressionLevel.Fastest, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes(file.Text));
        if ((archived += stream.Length) > 12 * 1024 * 1024)
            throw new InvalidDataException("Historical source exceeds 12 MiB compressed. Narrow the selector or history.");
        Archive[file.Id] = stream.ToArray();
    }

    internal Dictionary<string, File> Read(string commit)
    {
        var result = new Dictionary<string, File>(StringComparer.Ordinal);
        var pending = new List<(string Path, string Id, int Size)>();
        long total = 0, bytes = 0;
        string records = git.Run(["ls-tree", "-r", "-l", "-z", "--full-tree", commit]);
        foreach (var item in records.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            int tab = item.IndexOf('\t');
            string path = item[(tab + 1)..];
            if (!item.StartsWith("100", StringComparison.Ordinal) ||
                !(path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".csproj", StringComparison.Ordinal))) continue;
            var fields = item[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string id = fields[2];
            if (!int.TryParse(fields[3], out int size) || size > 8 * 1024 * 1024 ||
                (total += size) > 80 * 1024 * 1024 || result.Count + pending.Count >= 12000)
                throw new InvalidDataException("Source snapshot exceeds 8 MiB per file, 80 MiB or 12000 files.");
            if (previous.TryGetValue(path, out var old) && old.Id == id) { result.Add(path, old); continue; }
            if (bytes + size > 10 * 1024 * 1024) Fetch();
            pending.Add((path, id, size));
            bytes += size;
        }
        Fetch();
        previous = result;
        return result;

        void Fetch()
        {
            if (pending.Count == 0) return;
            var data = git.Run(["cat-file", "--batch", "--buffer", "-Z"],
                input: string.Concat(pending.Select(e => e.Id + "\0")));
            int at = 0;
            foreach (var (path, id, size) in pending)
            {
                token.ThrowIfCancellationRequested();
                int header = data.IndexOf('\0', at);
                if (header < 0 || data[at..header] != $"{id} blob {size}")
                    throw new InvalidDataException("Missing source blob for " + path);
                at = header + 1;
                int end = data.IndexOf('\0', at);
                if (end < 0 || Encoding.UTF8.GetByteCount(data.AsSpan(at, end - at)) != size)
                    throw new InvalidDataException("Expected UTF-8 source without embedded NULs in " + path);
                result.Add(path, new(path, id, data[at..end].TrimStart('\ufeff')));
                at = end + 1;
            }
            pending.Clear();
            bytes = 0;
        }
    }
}
