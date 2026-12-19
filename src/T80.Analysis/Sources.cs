using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace T80.Analysis;

// Parse individual files without loading projects, running builds or invoking
// analyzers. Physical locations survive #line directives and editor lookups.
public static class Sources
{
    public static FieldReport Capture(Report report)
    {
        var lines = new List<FieldLine>();
        int remaining = 2 * MiB;
        foreach (var site in report.Rows.SelectMany(row => row.Cells).SelectMany(cell => cell.Sites)
                     .Where(s => s.Original != null).DistinctBy(s => (s.Path, s.Line)))
        {
            string text = site.Original!;
            if ((remaining -= text.Length) < 0) break;
            var names = SyntaxFactory.ParseTokens(text).Where(t => t.IsKind(SyntaxKind.IdentifierToken))
                .Select(t => t.ValueText).Where(s => s.Length is >= 2 and <= 80).Distinct().Take(32).ToArray();
            lines.Add(new(site.Path, site.Line, text, names));
        }
        return new(report, [.. lines]);
    }

    private const int MiB = 1024 * 1024;
    private static readonly HashSet<string> Exclude = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", "node_modules", "vendor", "target",
        "packages", "bin", "obj", "out", "build", "dist", "artifacts"
    };

    public static SyntaxTree Parse(string path)
    {
        var file = new FileInfo(path);
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = stream.Length;
        if (size > 8 * MiB) throw new InvalidDataException($"Source exceeds 8 MiB: {file.FullName}");
        var bytes = GC.AllocateUninitializedArray<byte>((int)size);
        stream.ReadExactly(bytes);
        var encoding = Encodings.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble));
        string text = (encoding ?? Utf8).GetString(bytes.AsSpan(encoding?.Preamble.Length ?? 0));
        if (text.Contains('\0')) throw new InvalidDataException($"Binary source: {file.FullName}");
        // This Roslyn release gates the C# 13 escape used by Vi behind Preview.
        return CSharpSyntaxTree.ParseText(text, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview),
            path: file.FullName);
    }

    private static readonly Encoding Utf8 = new UTF8Encoding(true, true);
    private static readonly Encoding[] Encodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), Utf8
    ];

    public static IEnumerable<SyntaxTree> Read(string path, List<string> notes)
    {
        int skipped = 0, files = 0;
        long remaining = 128 * MiB;
        void Skip(string name, string reason)
        {
            if (++skipped <= 8) notes.Add($"Skipped {name} ({reason})");
        }
        static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException or
            InvalidDataException or DecoderFallbackException;
        IEnumerable<FileInfo> Walk(DirectoryInfo dir, int depth)
        {
            if (depth > 64) { Skip(dir.FullName, "depth limit"); yield break; }
            FileSystemInfo[] files;
            try
            {
                files = dir.EnumerateFileSystemInfos()
                    .Where(e => !e.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                        (e is DirectoryInfo ? !Exclude.Contains(e.Name) :
                            e.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
            }
            catch (Exception ex) when (Unreadable(ex)) { Skip(dir.FullName, ex.Message); yield break; }
            foreach (var item in files)
                if (item is FileInfo file) yield return file;
                else foreach (var child in Walk((DirectoryInfo)item, depth + 1)) yield return child;
        }

        IEnumerable<FileInfo> inputs = Directory.Exists(path) ? Walk(new DirectoryInfo(path), 0) : [new FileInfo(path)];
        foreach (var file in inputs)
        {
            if (++files > 32768 || remaining <= 0) { notes.Add($"Index limit reached for {path}"); break; }
            SyntaxTree tree;
            try
            {
                long length = file.Length;
                if (length > remaining) { Skip(file.FullName, "byte budget"); continue; }
                tree = Parse(file.FullName);
                remaining -= length;
            }
            catch (Exception ex) when (Unreadable(ex)) { Skip(file.FullName, ex.Message); continue; }
            yield return tree;
        }
        if (skipped > 8) notes.Add($"Skipped {skipped - 8} further inputs in {path}");
    }
}
