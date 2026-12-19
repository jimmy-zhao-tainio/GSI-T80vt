using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace T80.Analysis;

public sealed record CouplingQuery(string Anchor, string Scope, string Revision = "HEAD",
    int Commits = 500, int Support = 3, int Limit = 64, int Offset = 0, bool Family = false,
    ImmutableArray<string> ExcludeDirectories = default, ImmutableArray<string> ExcludeSuffixes = default);

public sealed record CouplingCoverage(int Scanned, int Roots, int Oversized, int OutsideScope, int UnknownParents,
    int Candidates, int BelowSupport, int MaxPaths, bool WindowLimited, bool Shallow);

public sealed record CouplingColumn(string Id, string Date, string Parent, bool Anchor, bool? AnchorPresent);

// Each position corresponds to the same chronological column in both masks.
// Opportunity 0 means at least one path was absent, ? means unknown parent data.
public sealed record CouplingRow(string Path, string Eligible, string Touched,
    int Joint, int WithAnchor, int Other, int WithoutAnchor)
{
    internal long Numerator => (long)Joint * WithoutAnchor - (long)Other * WithAnchor;
    internal long Denominator => (long)WithAnchor * WithoutAnchor;
    public double? DifferencePp => Denominator == 0 ? null : 100d * Numerator / Denominator;

    public static CouplingRow Measure(string path, string anchor, string eligible, string touched)
    {
        if (eligible.Length != anchor.Length || touched.Length != anchor.Length)
            throw new ArgumentException("Column lengths differ.");
        int joint = 0, with = 0, other = 0, without = 0;
        for (int i = 0; i < anchor.Length; i++)
        {
            if (anchor[i] is not ('0' or '1') || touched[i] is not ('0' or '1') || eligible[i] is not ('0' or '1' or '?'))
                throw new ArgumentException("Invalid column mark.");
            if (eligible[i] != '1') continue;
            if (anchor[i] == '1') { with++; if (touched[i] == '1') joint++; }
            else { without++; if (touched[i] == '1') other++; }
        }
        return new(path, eligible, touched, joint, with, other, without);
    }

    // Exact cross-products fit in Int64 at 5,000 columns. Unavailable ranks last.
    internal static int Compare(CouplingRow a, CouplingRow b)
    {
        int order = (a.Denominator == 0).CompareTo(b.Denominator == 0);
        if (order == 0) order = (b.Numerator * a.Denominator).CompareTo(a.Numerator * b.Denominator);
        if (order == 0) order = b.Joint.CompareTo(a.Joint);
        return order == 0 ? string.CompareOrdinal(a.Path, b.Path) : order;
    }
}

public sealed record CouplingCost(int GitProcesses, int ParentProcesses, TimeSpan ParentTime);

public sealed record CouplingResult(CouplingQuery Query, CouplingCoverage Coverage,
    ImmutableArray<CouplingColumn> Timeline, ImmutableArray<CouplingRow> Field,
    [property: JsonIgnore] CouplingCost Cost)
{
    // Path order is independent of evidence ranking and of the requested page.
    public IEnumerable<CouplingRow> Page() => Field.Order(Comparer<CouplingRow>.Create(CouplingRow.Compare))
        .Skip(Query.Offset).Take(Query.Limit);
}

public static partial class History
{
    private static string Relative(string input, bool folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        string path = input.Replace('\\', '/');
        if (folder && path.EndsWith('/')) path = path[..^1];
        if (path.Contains(':') || path.Any(char.IsControl) ||
            path.Split('/').Any(s => s is "" or "." or ".."))
            throw new ArgumentException("Expected a repository-relative path without traversal.");
        return folder ? path + "/" : path;
    }

    public static CouplingResult Coupling(string repository, CouplingQuery request, CancellationToken token = default)
    {
        if (request.Commits is < 1 or > 5000 || request.Support < 1 || request.Limit is < 1 or > 200 || request.Offset < 0)
            throw new ArgumentException("Expected 1..5000 commits, positive support, 1..200 rows and a nonnegative offset.");
        string scope = Relative(request.Scope, true), anchor = Relative(request.Anchor, false);
        var excluded = request.ExcludeDirectories.IsDefault ? ImmutableArray<string>.Empty :
            request.ExcludeDirectories.Select(p => Relative(p, true)).ToImmutableArray();
        var suffixes = request.ExcludeSuffixes.IsDefault ? ImmutableArray<string>.Empty : request.ExcludeSuffixes;
        if (suffixes.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Expected nonempty suffixes.");
        bool Qualifies(string p) => p.EndsWith(".cs", StringComparison.Ordinal) &&
            !excluded.Any(dir => p.StartsWith(dir, StringComparison.Ordinal)) &&
            !suffixes.Any(s => p.EndsWith(s, StringComparison.Ordinal));
        bool Inside(string p) => p.StartsWith(scope, StringComparison.Ordinal);
        if (!Inside(anchor) || !Qualifies(anchor)) throw new ArgumentException("Expected an included C# anchor inside the scope.");
        string stem = anchor[..^2];
        bool Matches(string p) => p == anchor || (request.Family && p.StartsWith(stem, StringComparison.Ordinal)
            && !p.AsSpan(stem.Length).Contains('/'));

        var (git, shallow, revision) = HistoryGit.Open(repository, request.Revision, token);
        if (revision == null) throw new IOException("Commit unavailable in the local repository.");
        var query = request with { Revision = revision, Scope = scope, Anchor = anchor,
            ExcludeDirectories = excluded, ExcludeSuffixes = suffixes };
        var window = ReadWindow(git, revision, request.Commits, skipRoots: true, token);
        var columns = new List<CouplingColumn>();
        var candidates = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        // Reverse the bounded log, not the dates. Parent membership below uses
        // the actual parent of each commit, including on interleaved branches.
        foreach (var commit in window.Commits.Reverse())
        {
            token.ThrowIfCancellationRequested();
            var files = commit.Paths.Where(Qualifies).ToArray();
            if (!files.Any(Inside)) continue;
            int index = columns.Count;
            columns.Add(new(commit.Id, commit.Date, commit.Parent, files.Any(Matches), null));
            foreach (var path in files)
            {
                if (Inside(path)) continue;
                if (!candidates.TryGetValue(path, out var hits)) candidates[path] = hits = [];
                hits.Add(index);
            }
        }

        // Raw touches are only an upper bound. The actual support test follows
        // the parent checks, so creation and re-creation cannot qualify a row.
        string[] paths = candidates.Where(p => p.Value.Count >= query.Support).Select(p => p.Key)
            .Order(StringComparer.Ordinal).ToArray();
        int before = git.Processes;
        var watch = Stopwatch.StartNew();
        IEnumerable<string> Parents()
        {
            foreach (var col in columns)
            {
                yield return col.Parent + "^{tree}";
                yield return col.Parent + ":" + anchor;
            }
        }
        using (var types = git.Types(Parents()).GetEnumerator())
        {
            for (int i = 0; i < columns.Count; i++)
            {
                if (!types.MoveNext()) throw new InvalidDataException("Missing parent response.");
                bool known = types.Current == "tree";
                if (!types.MoveNext()) throw new InvalidDataException("Missing anchor response.");
                columns[i] = columns[i] with { AnchorPresent = known ? types.Current == "blob" : null };
            }
        }
        IEnumerable<string> Objects()
        {
            foreach (string path in paths)
                foreach (var col in columns)
                    if (col.AnchorPresent == true) yield return col.Parent + ":" + path;
        }

        using var objects = git.Types(Objects()).GetEnumerator();
        string anchors = new(columns.Select(c => c.Anchor ? '1' : '0').ToArray());
        var rows = ImmutableArray.CreateBuilder<CouplingRow>();
        char[] touched = new char[columns.Count], eligible = new char[columns.Count];
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            Array.Fill(touched, '0');
            foreach (int i in candidates[path]) touched[i] = '1';
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i].AnchorPresent != true) eligible[i] = columns[i].AnchorPresent == null ? '?' : '0';
                else
                {
                    if (!objects.MoveNext()) throw new InvalidDataException("Missing candidate response.");
                    eligible[i] = objects.Current == "blob" ? '1' : '0';
                }
            }
            var row = CouplingRow.Measure(path, anchors, new string(eligible), new string(touched));
            if (row.Joint + row.Other >= query.Support) rows.Add(row);
        }
        watch.Stop();
        var coverage = new CouplingCoverage(window.Scanned, window.Roots, window.Broad,
            window.Commits.Length - columns.Count, columns.Count(c => c.AnchorPresent == null), candidates.Count,
            candidates.Count - rows.Count, MaxPaths, window.More, shallow);
        return new(query, coverage, [.. columns], rows.ToImmutable(),
            new(git.Processes, git.Processes - before, watch.Elapsed));
    }
}
