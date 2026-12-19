using System.Text.Json;
using T80.Analysis;
using T80.Lisp;

namespace T80.Vi;

internal sealed record HistoricalSite(string Revision, SourceLocation Use);

internal sealed partial class BoundaryView
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };
    private readonly string identity = Guid.NewGuid().ToString("N");
    private string Reference => $"{identity}/{column}";
    internal BoundaryMap? Map { get; private set; }

    // Keep the frame's original indices, including index zero. A site shared by
    // adjacent comparisons still has to be addressed on the requested side.
    private (HashSet<int> Before, HashSet<int> After) Members()
    {
        HashSet<int> old = [], current = [];
        foreach (var consumer in report.Rows)
            foreach (var delta in consumer.Cells[column].Changes)
            {
                if (delta.Before is int b) old.Add(b);
                if (delta.After is int a) current.Add(a);
            }
        return (old, current);
    }

    internal string Borrow(bool cursorOnly)
    {
        if (Rows == 0 || !Commit.Available) throw new IOException("No comparison at this position");
        object? reading = null;
        if (!cursorOnly)
        {
            var (old, current) = Members();
            old.UnionWith(current);
            reading = new
            {
                report.Selector, report.Configuration, Revision = Commit.Id, Timeline = new[] { Commit },
                Rows = report.Rows.Select(r => r with { Cells = [r.Cells[column]] }),
                Sites = report.Sites.Select((s, i) => old.Contains(i) ? s : null)
            };
        }
        return JsonSerializer.Serialize(new
        {
            @ref = Reference, column, Consumer.Path, Consumer.Project, Before = Change?.Before,
            After = Map?.Site ?? Change?.After, Selected = Map?.Site ?? (earlier ? Change?.Before : Change?.After),
            Prior = Map?.Prior, Peer = Map?.Peer, Selection = Map?.Selection, Reading = reading
        }, Wire);
    }

    internal (HistoricalSite X, HistoricalSite Y)? Apply(BoundaryAction action)
    {
        if (Rows == 0 || Reference != action.Reading) throw new IOException("Boundary reading has changed");
        var (old, current) = Members();
        HistoricalSite Resolve(BoundaryRef site)
        {
            if (!(site.Before ? old : current).Contains(site.Id))
                throw new IOException("Site is outside this comparison");
            return new(site.Before ? Commit.Parent : Commit.Id, report.Sites[site.Id].Use);
        }
        if (action.Rows is not { } rows)
            return (Resolve(action.X), Resolve(action.Y ?? throw new IOException("Missing second site")));
        if (rows.Length == 0) throw new IOException("No sites selected");
        var seen = new HashSet<int>();
        foreach (var entry in rows)
            if (!current.Contains(entry.Site) || !seen.Add(entry.Site) ||
                !entry.Prior.All(old.Contains) || !entry.Peers.All(current.Contains))
                throw new IOException("Invalid boundary links");
        Map = new(report.Sites, Commit, rows, action.X.Id, Map);
        drag = null;
        fade.Reset();
        return null;
    }

    internal void ReturnToHistory()
    {
        if (Map == null) return;
        int site = Map.Site;
        Map = null;
        fade.Reset();
        for (int r = 0; r < Rows; r++)
        {
            int i = Array.FindIndex(report.Rows[r].Cells[column].Changes, c => c.After == site);
            if (i >= 0) { Select(r, column, i); return; }
        }
    }

    internal HistoricalSite Primary => Map?.X ?? new(Revision, Use ?? throw new IOException("No historical source at this position"));
    internal HistoricalSite? Secondary => Map != null ? Map.Y : Target is { } y ? new(Revision, y) : null;
}
