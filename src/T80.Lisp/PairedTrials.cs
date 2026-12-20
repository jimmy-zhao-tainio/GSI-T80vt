using System.Text;
using T80.Analysis;

namespace T80.Lisp;

// Literal TSV, as in SC-003. Freeze the original physical line for Vi's
// source check even when families are interleaved or fields are empty.
internal static class PairedTrials
{
    internal static FieldReport Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var file = File.OpenRead(path);
        if (file.Length > 2 * 1024 * 1024) throw new IOException("PAIR input exceeds 2 MiB");
        using var reader = new StreamReader(file, new UTF8Encoding(false, true));
        if (reader.ReadLine() != "family\tinput\tA\tB") throw new IOException("Expected family, input, A, B columns");
        var lines = new List<FieldLine>();
        var rows = new List<Observation>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } text)
        {
            int line = lines.Count + 2;
            if (text.Split('\t') is not [var family, var input, var a, var b])
                throw new IOException($"Expected four fields at {path}:{line}");
            if (counts.GetValueOrDefault(family) >= 512) throw new IOException($"More than 512 trials in {family}");
            if (lines.Count >= 8192) throw new IOException("PAIR input exceeds 8192 trials");
            counts[family] = counts.GetValueOrDefault(family) + 1;
            lines.Add(new(path, line, text, []));
            rows.Add(new(input, [new("present", [new(path, line, input)], a), new("present", [], b)], family));
        }
        if (rows.Count == 0) throw new IOException("No trials");
        var grouped = rows.GroupBy(r => r.Detail, StringComparer.Ordinal).SelectMany(g => g).ToArray();
        return new(new("pair", ["A", "B"], grouped, [], rows.Count), [.. lines]);
    }
}
