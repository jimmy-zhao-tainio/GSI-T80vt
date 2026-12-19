using Address = T80.Correlation.SearchBook.Address;

namespace T80.Correlation;

// Canonical arrays are immutable. Only the order of the visible families
// and the sparse set of decisions change as the operator works.
internal sealed class Findings(string id, CorrelationSnapshot snapshot, SearchFamily[] families)
{
    private sealed class Decision
    {
        internal readonly HashSet<int> Hidden = [];
        internal bool Dismissed;
        internal int First;
    }

    private readonly Dictionary<int, Decision> decisions = [];
    private readonly List<int> order = Enumerable.Range(0, families.Length).ToList();
    internal int Count => families.Length;
    internal int Remaining => order.Count;

    private string Family(int f) => $"{id}.F{f + 1}";
    private string Member(int f, int m) => $"{Family(f)}.M{m + 1}";
    private int Best(int f) => decisions.GetValueOrDefault(f)?.First ?? 0;
    private SearchPair Pair(int f, int m) => families[f].Members[m];

    private (int F, int M) Resolve(Address address)
    {
        int f = address.Family, m = address.Member;
        if ((uint)f >= families.Length) throw new IOException("Unknown family");
        if (m < 0) m = Best(f);
        if ((uint)m >= families[f].Members.Length) throw new IOException("Unknown occurrence");
        return (f, m);
    }

    private int Compare(int a, int b)
    {
        var x = Pair(a, Best(a));
        var y = Pair(b, Best(b));
        int score = y.Score.CompareTo(x.Score);
        if (score != 0) return score;
        return x.X != y.X ? x.X.CompareTo(y.X) : x.Y.CompareTo(y.Y);
    }

    internal object Decide(Address address, bool dismiss)
    {
        int f = address.Family, m = address.Member;
        if ((uint)f >= families.Length || m >= families[f].Members.Length)
            throw new IOException("Unknown family or occurrence");
        if (!decisions.TryGetValue(f, out var item)) decisions[f] = item = new Decision();
        var comparer = Comparer<int>.Create(Compare);
        int size = families[f].Members.Length;
        bool Listed() => !item.Dismissed && item.First < size;
        if (Listed()) order.RemoveAt(order.BinarySearch(f, comparer));
        if (m < 0) item.Dismissed = dismiss;
        else
        {
            if (dismiss) item.Hidden.Add(m);
            else { item.Hidden.Remove(m); item.First = Math.Min(item.First, m); }
            while (item.Hidden.Contains(item.First)) item.First++;
        }
        if (Listed()) order.Insert(~order.BinarySearch(f, comparer), f);
        return new
        {
            @ref = m < 0 ? Family(f) : Member(f, m), dismissed = dismiss,
            representative = Listed() ? Member(f, item.First) : null, remaining = Remaining
        };
    }

    private static object Range(SourceIndex index, int at, SearchPair pair) => new
    {
        index.Points[at].Path, start = index.Points[at - pair.Back].Line,
        end = index.Points[at + pair.Forward].Line, line = index.Points[at].Line
    };

    internal object[] Page(int offset, int limit) => order.Skip(offset).Take(limit).Select(f =>
    {
        var group = families[f];
        int m = Best(f);
        var pair = Pair(f, m);
        int length = pair.Back + 1 + pair.Forward;
        int copies = group.Streaks;
        return new
        {
            @ref = Family(f), representative = Member(f, m), pair.Score,
            x = Range(snapshot.X, pair.X, pair), y = Range(snapshot.Y, pair.Y, pair),
            members = group.Members.Length, active = group.Members.Length - (decisions.GetValueOrDefault(f)?.Hidden.Count ?? 0),
            streaks = copies, reason = "Highest active score" +
                (copies > 1 ? $", {copies} matching passages" : "") +
                (length > 1 ? $", {length} aligned lines" : "") + ", ties by X then Y"
        };
    }).ToArray();

    internal object Members(Address address, int offset, int limit)
    {
        int f = address.Family;
        if ((uint)f >= families.Length) throw new IOException("Unknown family");
        var group = families[f];
        var decision = decisions.GetValueOrDefault(f);
        var members = group.Members.Skip(offset).Take(limit).Select((pair, i) => new
        {
            @ref = Member(f, offset + i), pair.Score, x = Range(snapshot.X, pair.X, pair),
            y = Range(snapshot.Y, pair.Y, pair), dismissed = decision?.Hidden.Contains(offset + i) == true
        }).ToArray();
        return new
        {
            @ref = Family(f), dismissed = decision?.Dismissed == true, offset, total = group.Members.Length,
            group.Streaks, grouping = group.Streaks == 1 ? "One aligned passage" :
                "Repeated normalized passages sharing a location or matching flanks", members
        };
    }

    private static object Passage(SourceIndex index, int at)
    {
        var p = index.Points[at];
        var excerpt = new List<object>(5);
        for (int i = Math.Max(0, at - 2); i <= Math.Min(index.Points.Length - 1, at + 2); i++)
        {
            var line = index.Points[i];
            if (line.Path != p.Path) continue;
            // A single minified line may occupy the entire input allowance.
            // Keep the full line in the snapshot for scoring and visiting.
            int length = line.Text.Length, end = Math.Min(1024, length);
            if (end < length && char.IsHighSurrogate(line.Text[end - 1])) end--;
            excerpt.Add(new { line.Line, text = line.Text[..end], length, truncated = end < length });
        }
        return new { p.Path, p.Line, excerpt };
    }

    internal object Inspect(Address address)
    {
        var (f, m) = Resolve(address);
        var pair = Pair(f, m);
        var channels = ScoredSearch.Channels(snapshot.X.Points[pair.X].Print, snapshot.Y.Points[pair.Y].Print);
        return new
        {
            @ref = Member(f, m), family = Family(f), pair.Score, members = families[f].Members.Length,
            channels = new { tokens = channels[0], shape = channels[1], context = channels[2], names = channels[3] },
            x = Passage(snapshot.X, pair.X), y = Passage(snapshot.Y, pair.Y)
        };
    }

    internal CorrelationView Locate(Address address)
    {
        var (f, m) = Resolve(address);
        var pair = Pair(f, m);
        var view = new CorrelationView(snapshot);
        view.Camera.Locate(pair.X, pair.Y, center: true);
        return view;
    }
}
