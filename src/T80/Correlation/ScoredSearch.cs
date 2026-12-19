using System.Numerics;
using System.Runtime.InteropServices;
using Sample = T80.Correlation.CorrelationRenderer.Sample;

namespace T80.Correlation;

internal readonly record struct SearchPair(int X, int Y, float Score, int Back = 0, int Forward = 0);
internal sealed record SearchFamily(SearchPair[] Members, int Streaks = 1);

internal static class ScoredSearch
{
    // Keep every qualifying pair in the visited region. A dense search
    // reports a shorter scan rather than silently discarding witnesses.
    internal const int MaxMembers = 1_048_576;
    internal static long Total(int nx, int ny, bool self) =>
        self ? (long)nx * (nx - 1) / 2 : (long)nx * ny;
    internal static long Budget(long total) => Math.Min(total, 256_000_000L);

    internal static double[] Channels(Fingerprint a, Fingerprint b)
    {
        static double Dice(ulong x, ulong y)
        {
            int count = BitOperations.PopCount(x) + BitOperations.PopCount(y);
            return count == 0 ? 1 : 2d * BitOperations.PopCount(x & y) / count;
        }
        return [Dice(a.Tokens, b.Tokens), Dice(a.Shape, b.Shape), Dice(a.Context, b.Context), Dice(a.Names, b.Names)];
    }

    internal static SearchFamily[] Run(SourceIndex x, SourceIndex y, Weights compare,
        double minimum, Action<long> progress, CancellationToken token, Action<int>? grouping = null)
    {
        token.ThrowIfCancellationRequested();
        if (minimum is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(minimum));
        if (compare.Table is { Length: not 6561 }) throw new ArgumentException("Invalid comparison table.", nameof(compare));
        long budget = Budget(Total(x.Points.Length, y.Points.Length, x == y));
        if (budget == 0) { progress(0); return []; }

        var hits = Scan(x, y, compare, minimum, budget, progress, token);
        token.ThrowIfCancellationRequested();
        grouping?.Invoke(hits.Count);
        if (hits.Count == 0) return [];
        var pairs = CollectionsMarshal.AsSpan(hits);
        var roots = new int[hits.Count];
        int runs = MarkStreaks(x, y, pairs, roots, token);
        Join(x, y, pairs, roots, runs, Match.FixedX, token);
        if (x != y) Join(x, y, pairs, roots, runs, Match.FixedY, token);
        Join(x, y, pairs, roots, runs, Match.Context, token);
        return Rank(pairs, roots, token);
    }

    // Visit entire diagonals so a sampled passage retains its neighbors.
    // Start at equal coordinates (offset one for self), then step around
    // the offset range by a coprime stride. Every diagonal occurs once.
    private static List<SearchPair> Scan(SourceIndex x, SourceIndex y, Weights compare,
        double minimum, long budget, Action<long> progress, CancellationToken token)
    {
        Sample[] Prepare(SourceIndex index)
        {
            var samples = new Sample[index.Points.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                samples[i] = new(index.Points[i].Print);
            }
            return samples;
        }
        var a = Prepare(x);
        var b = x == y ? a : Prepare(y);
        int diagonals = x == y ? a.Length - 1 : a.Length + b.Length - 1;
        int stride = Math.Max(1, (int)(diagonals * .61803398875));
        while (Gcd(stride, diagonals) != 1) stride++;
        int offset = x == y ? 1 : 0;
        var hits = new List<SearchPair>();
        long visited = 0;
        while (visited < budget && hits.Count < MaxMembers)
        {
            int start = Math.Max(0, -offset);
            int end = (int)Math.Min(Math.Min(a.Length, b.Length - offset), start + budget - visited);
            for (int i = start; i < end; i++)
            {
                float score = CorrelationRenderer.Compare(a[i], b[i + offset], compare);
                visited++;
                if (score >= minimum)
                {
                    hits.Add(new(i, i + offset, score));
                    if (hits.Count == MaxMembers) break;
                }
                if ((visited & 65535) == 0 && visited < budget)
                {
                    progress(visited);
                    token.ThrowIfCancellationRequested();
                }
            }
            offset += stride;
            if (offset >= b.Length) offset -= diagonals;
        }
        progress(visited);
        return hits;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    // Only the first pair of each streak participates in the disjoint set.
    // Negative roots store the total number of member pairs in that family.
    private static int MarkStreaks(SourceIndex x, SourceIndex y, Span<SearchPair> pairs,
        int[] roots, CancellationToken token)
    {
        int count = 0;
        for (int start = 0; start < pairs.Length;)
        {
            token.ThrowIfCancellationRequested();
            var first = pairs[start];
            int end = start + 1;
            while (end < pairs.Length && pairs[end].X == first.X + end - start &&
                pairs[end].Y == first.Y + end - start &&
                x.Points[first.X].Path == x.Points[pairs[end].X].Path &&
                y.Points[first.Y].Path == y.Points[pairs[end].Y].Path)
                end++;
            for (int i = start; i < end; i++)
                pairs[i] = pairs[i] with { Back = i - start, Forward = end - 1 - i };
            roots[start] = start - end;
            count++;
            start = end;
        }
        return count;
    }

    private enum Match { FixedX, FixedY, Context }
    private readonly record struct Streak(int X, int Y, int Length);

    // Hashes only locate candidates. Compare the full ordered signatures
    // on each varying side, including both flanks for independent copies.
    private sealed class Witnesses(SourceIndex x, SourceIndex y, Match match) : IEqualityComparer<Streak>
    {
        private static ulong? Neighbor(SourceIndex axis, int start, int at) =>
            (uint)at < axis.Points.Length && axis.Points[start].Path == axis.Points[at].Path
                ? axis.Signatures[at] : null;

        private bool Same(SourceIndex axis, int a, int b, int length) =>
            axis.Signatures.Slice(a, length).SequenceEqual(axis.Signatures.Slice(b, length)) &&
            (match != Match.Context ||
                Neighbor(axis, a, a - 1) == Neighbor(axis, b, b - 1) &&
                Neighbor(axis, a, a + length) == Neighbor(axis, b, b + length));

        public bool Equals(Streak a, Streak b) =>
            a.Length == b.Length &&
            (match == Match.FixedX ? a.X == b.X : Same(x, a.X, b.X, a.Length)) &&
            (match == Match.FixedY ? a.Y == b.Y : Same(y, a.Y, b.Y, a.Length));

        public int GetHashCode(Streak s)
        {
            var hash = new HashCode();
            void Add(SourceIndex axis, int start)
            {
                hash.AddBytes(MemoryMarshal.AsBytes(axis.Signatures.Slice(start, s.Length)));
                if (match != Match.Context) return;
                hash.Add(Neighbor(axis, start, start - 1));
                hash.Add(Neighbor(axis, start, start + s.Length));
            }
            if (match == Match.FixedX) hash.Add(s.X); else Add(x, s.X);
            if (match == Match.FixedY) hash.Add(s.Y); else Add(y, s.Y);
            return hash.ToHashCode();
        }
    }

    private static int Root(int[] roots, int i)
    {
        while (roots[i] >= 0)
        {
            if (roots[roots[i]] >= 0) roots[i] = roots[roots[i]];
            i = roots[i];
        }
        return i;
    }

    private static void Join(SourceIndex x, SourceIndex y, ReadOnlySpan<SearchPair> pairs,
        int[] roots, int runs, Match match, CancellationToken token)
    {
        var seen = new Dictionary<Streak, int>(x == y ? 2 * runs : runs, new Witnesses(x, y, match));
        void Remember(Streak streak, int start)
        {
            if (seen.TryAdd(streak, start)) return;
            int a = Root(roots, seen[streak]), b = Root(roots, start);
            if (a == b) return;
            if (roots[a] > roots[b]) (a, b) = (b, a);
            roots[a] += roots[b];
            roots[b] = a;
        }
        for (int i = 0; i < pairs.Length;)
        {
            token.ThrowIfCancellationRequested();
            var pair = pairs[i];
            int length = pair.Forward + 1;
            Remember(new(pair.X, pair.Y, length), i);
            // The exceptional occurrence can be before or after its witnesses.
            if (x == y) Remember(new(pair.Y, pair.X, length), i);
            i += length;
        }
    }

    private static int Compare(SearchPair a, SearchPair b)
    {
        int order = b.Score.CompareTo(a.Score);
        if (order == 0) order = a.X.CompareTo(b.X);
        return order != 0 ? order : a.Y.CompareTo(b.Y);
    }

    private static SearchFamily[] Rank(ReadOnlySpan<SearchPair> pairs, int[] roots, CancellationToken token)
    {
        var byRoot = new SearchFamily?[pairs.Length];
        var used = new int[pairs.Length];
        int count = 0;
        for (int i = 0; i < pairs.Length;)
        {
            token.ThrowIfCancellationRequested();
            int root = Root(roots, i), length = pairs[i].Forward + 1;
            if (byRoot[root] == null)
            {
                int size = -roots[root];
                byRoot[root] = new(new SearchPair[size], size / length);
                count++;
            }
            pairs.Slice(i, length).CopyTo(byRoot[root]!.Members.AsSpan(used[root]));
            used[root] += length;
            i += length;
        }
        var result = new SearchFamily[count];
        int index = 0;
        foreach (var family in byRoot)
        {
            if (family == null) continue;
            token.ThrowIfCancellationRequested();
            if (family.Members.Length > 1) Array.Sort(family.Members, Compare);
            result[index++] = family;
        }
        Array.Sort(result, (a, b) => Compare(a.Members[0], b.Members[0]));
        token.ThrowIfCancellationRequested();
        return result;
    }
}
