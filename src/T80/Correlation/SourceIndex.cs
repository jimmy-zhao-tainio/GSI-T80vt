using System.Text;

namespace T80.Correlation;

// One axis. The painter sees small binary sketches, but the omission search
// keeps ordered sequence hashes so unrelated lines sharing a few bits do
// not supply evidence for a missing step.
internal sealed class SourceIndex
{
    internal SourcePoint[] Points { get; }
    internal int Skipped { get; }
    internal readonly record struct SkippedInput(string Path, string Reason);
    internal SkippedInput[] SkippedInputs { get; }
    private readonly ulong[] signatures;
    internal ReadOnlySpan<ulong> Signatures => signatures;

    private SourceIndex(SourcePoint[] points, ulong[] signatures, int skipped, SkippedInput[] skippedInputs)
    {
        Points = points;
        this.signatures = signatures;
        Skipped = skipped;
        SkippedInputs = skippedInputs;
    }

    private const int MiB = 1024 * 1024, MaxPoints = 1_000_000;
    private static readonly HashSet<string> Exclude = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", ".venv", "__pycache__", "node_modules",
        "target", "packages", "vendor", "bin", "obj", "out", "dist", "build", "artifacts"
    };
    private static readonly HashSet<string> SourceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csx", ".fs", ".fsi", ".fsx", ".vb", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp",
        ".hxx", ".m", ".mm", ".java", ".kt", ".kts", ".swift", ".go", ".rs", ".zig", ".scala",
        ".py", ".pyi", ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".vue", ".lua", ".rb",
        ".pl", ".php", ".r", ".jl", ".sql", ".sh", ".bash", ".ps1", ".psm1", ".psd1", ".bat",
        ".cmd", ".lisp", ".lsp", ".cl", ".el", ".asd", ".clj", ".cljs", ".scm", ".rkt",
        ".asm", ".s", ".log", ".trace", ".txt"
    };

    internal static SourceIndex Read(string path, Normalization normalize, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var points = new List<SourcePoint>();
        var keys = new List<ulong>();
        int skipped = 0, files = 0;
        var skippedInputs = new List<SkippedInput>();
        void Skip(FileSystemInfo input, string reason)
        {
            skipped++;
            if (skippedInputs.Count < 8) skippedInputs.Add(new(input.FullName, reason));
        }
        long remaining = 128 * MiB;
        string root = Path.GetFullPath(path);
        if (!Directory.Exists(root)) Append(new FileInfo(root), true);
        else Walk(new DirectoryInfo(root), 0);
        token.ThrowIfCancellationRequested();
        return new(points.ToArray(), keys.ToArray(), skipped, skippedInputs.ToArray());

        void Walk(DirectoryInfo directory, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 64 || files >= 32768 || points.Count >= MaxPoints || remaining <= 0)
            {
                Skip(directory, "Index limit");
                return;
            }
            var entries = new List<FileSystemInfo>();
            try
            {
                foreach (var item in directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (item is DirectoryInfo ? !Exclude.Contains(item.Name) : SourceTypes.Contains(item.Extension))
                        entries.Add(item);
                }
            }
            catch (Exception ex) when (depth != 0 && ex is IOException or UnauthorizedAccessException)
            {
                Skip(directory, "Unreadable directory");
                return;
            }
            entries.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo sub) Walk(sub, depth + 1);
                else
                {
                    try { Append((FileInfo)entry, false); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Skip(entry, ex is InvalidDataException ? ex.Message : "Unreadable file");
                    }
                }
            }
        }

        void Append(FileInfo file, bool single)
        {
            if (++files > 32768 || points.Count >= MaxPoints || remaining <= 0) { Skip(file, "Index limit"); return; }
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length > (single ? 32 : 8) * MiB || length > remaining)
            {
                if (single) throw new InvalidDataException("Source file exceeds 32 MiB");
                Skip(file, "Input size limit");
                return;
            }
            remaining -= length;
            // Do not chase an actively growing trace past its opening size.
            var bytes = GC.AllocateUninitializedArray<byte>((int)length);
            stream.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            var text = Decode(bytes);
            if (text.Contains('\0')) throw new InvalidDataException("Binary source");
            var lexer = new SourceLexer(file.Extension, normalize);
            var lines = new List<(int Number, string Original, LineFeatures Code)>();
            int number = 0;
            // Vi counts only CR, LF and CRLF as physical line boundaries.
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } raw)
            {
                token.ThrowIfCancellationRequested();
                number++;
                if (lexer.Line(raw, token) is not { } code) continue;
                if (points.Count + lines.Count >= MaxPoints)
                {
                    if (single) throw new InvalidDataException("Source exceeds 1000000 points");
                    Skip(file, "Line limit");
                    return;
                }
                lines.Add((number, raw, code));
            }

            // Restrict both sides of the context window to this one file.
            for (int i = 0; i < lines.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (line, original, code) = lines[i];
                ulong context = 0;
                for (int offset = -2; offset <= 2; offset++)
                {
                    if (offset == 0 || (uint)(i + offset) >= lines.Count) continue;
                    var neighbor = lines[i + offset].Code;
                    context |= SourceLexer.Bit(neighbor.Ordered, offset + 2);
                    context |= SourceLexer.Bit(neighbor.Structure, offset + 7);
                }
                points.Add(new(file.FullName, line, original, new(code.Tokens, code.Shape, context, code.Names)));
                keys.Add(code.Ordered);
            }
        }
    }

    private static readonly Encoding[] SignedText =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
    ];

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            foreach (var encoding in SignedText)
                if (bytes.StartsWith(encoding.Preamble)) return encoding.GetString(bytes[encoding.Preamble.Length..]);
            return new UTF8Encoding(false, true).GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[3..] : bytes);
        }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid source encoding", ex); }
    }

    private readonly record struct Neighbors(ulong Left, ulong Right);
    private sealed class Pattern
    {
        internal int Candidate, Last, Vote, Support, Total;
    }

    // For L .. R, count which step M normally appears in L M R. A majority
    // vote plus a verifying pass needs no list of every possible pairing.
    // Count L R as contrary evidence in the reference too. Never join files.
    internal Gap[] FindGaps(SourceIndex other, int minSupport, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(minSupport, 1);
        var patterns = new Dictionary<Neighbors, Pattern>();
        for (int i = 1; i < Points.Length - 1; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Points[i - 1].Path != Points[i + 1].Path) continue;
            var pair = new Neighbors(signatures[i - 1], signatures[i + 1]);
            if (!patterns.TryGetValue(pair, out var item))
                patterns.Add(pair, item = new Pattern());
            item.Total++;
            if (item.Vote == 0) item.Candidate = i;
            item.Vote += signatures[i] == signatures[item.Candidate] ? 1 : -1;
        }
        // Link matching witnesses in source order. The first possible
        // witness is index 1, so a zero next index is unambiguous.
        var next = new int[Points.Length];
        for (int i = 1; i < Points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Points[i - 1].Path != Points[i].Path) continue;
            if (patterns.TryGetValue(new(signatures[i - 1], signatures[i]), out var direct)) direct.Total++;
            if (i + 1 == Points.Length || Points[i].Path != Points[i + 1].Path) continue;
            var item = patterns[new(signatures[i - 1], signatures[i + 1])];
            if (signatures[item.Candidate] != signatures[i]) continue;
            if (item.Support++ == 0) item.Candidate = i;
            else next[item.Last] = i;
            item.Last = i;
        }
        var result = new List<Gap>();
        for (int y = 1; y < other.Points.Length; y++)
        {
            token.ThrowIfCancellationRequested();
            if (other.Points[y - 1].Path != other.Points[y].Path) continue;
            var pair = new Neighbors(other.signatures[y - 1], other.signatures[y]);
            if (patterns.TryGetValue(pair, out var pattern) && pattern.Support >= minSupport &&
                pattern.Support * 2 > pattern.Total)
            {
                result.Add(new(pattern.Candidate, y, pattern.Support));
                if (next[pattern.Candidate] != 0) pattern.Candidate = next[pattern.Candidate];
            }
        }
        return result.ToArray();
    }
}
