using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using T80.Lisp;

namespace T80.Correlation;

// A Vi session or batch invocation owns investigations. Neither a bridge turn, a Lisp variable
// nor the most recently displayed map owns the evidence or its dismissals.
internal sealed class SearchBook : IDisposable
{
    private readonly Dictionary<string, Job> jobs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };
    private bool closed;
    internal string References => string.Join(' ', jobs.Keys);

    private sealed class Job(string id, Recipe recipe, int count, double minimum, int workers)
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long visited, total;
        private int columns, rows, skipped, gaps;
        private SourceIndex.SkippedInput[] skippedInputs = [];
        private int? matched;
        private string state = "running";
        private string? error;
        private Findings? findings;
        private bool indexed;

        internal void Start() => _ = Task.Run(Run);

        private void Run()
        {
            var token = stop.Token;
            try
            {
                var snapshot = CorrelationSnapshot.Read(recipe, token);
                lock (this)
                {
                    token.ThrowIfCancellationRequested();
                    columns = snapshot.X.Points.Length;
                    rows = snapshot.Y.Points.Length;
                    skipped = snapshot.X.Skipped + (snapshot.X == snapshot.Y ? 0 : snapshot.Y.Skipped);
                    skippedInputs = snapshot.X == snapshot.Y ? snapshot.X.SkippedInputs :
                        [.. snapshot.X.SkippedInputs, .. snapshot.Y.SkippedInputs];
                    gaps = snapshot.Gaps.Length;
                    total = ScoredSearch.Total(columns, rows, snapshot.X == snapshot.Y);
                    indexed = true;
                }
                var families = ScoredSearch.Run(snapshot.X, snapshot.Y, recipe.Compare, minimum,
                    done => Interlocked.Exchange(ref visited, done), token, hits => { lock (this) matched = hits; }, workers);
                token.ThrowIfCancellationRequested();
                var result = new Findings(id, snapshot, families);
                lock (this)
                {
                    token.ThrowIfCancellationRequested();
                    findings = result;
                    clock.Stop();
                    state = "complete";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                lock (this)
                {
                    if (state != "running") return;
                    clock.Stop();
                    state = "failed";
                    error = ex.Message;
                }
            }
            finally { lock (this) stop.Dispose(); }
        }

        internal void Cancel()
        {
            lock (this)
            {
                if (state != "running") return;
                state = "cancelled";
                clock.Stop();
                stop.Cancel();
            }
        }

        private object Summary(bool page, int offset, int limit)
        {
            long done = Interlocked.Read(ref visited), budget = ScoredSearch.Budget(total, workers);
            string coverage = !indexed ? "pending" : state != "complete" ? "partial" :
                done == total ? "exact" : "sample";
            string? omission = coverage != "sample" ? null :
                (done < budget ? "Match limit. " : "Pair budget. ") +
                "Unvisited pairs can change rank, extend a streak or add witnesses.";
            return new
            {
                @ref = id, state, error, coverage, provisional = state == "running",
                phase = state != "running" ? state : !indexed ? "indexing" : matched == null ? "scoring" : "grouping",
                columns, rows, self = recipe.SameSource,
                visited = done, total, budget, workers, exhaustive = workers > 0, matchLimit = ScoredSearch.MaxMembers, omission,
                skipped, skippedInputs, gaps, minimum, count, elapsedMs = clock.ElapsedMilliseconds,
                matched = indexed && total == 0 ? 0 : matched,
                found = findings?.Count ?? 0, remaining = findings?.Remaining ?? 0,
                offset, families = page && findings != null ? findings.Page(offset, limit) : []
            };
        }

        internal object Read(SearchCall call, Address address)
        {
            lock (this)
            {
                int limit = call.Count == 0 ? count : call.Count;
                if (call.Op == "cancel") Cancel();
                if (call.Op is "status" or "page" or "cancel" || findings == null)
                    return Summary(call.Op == "page", call.Offset, limit);
                return call.Op switch
                {
                    "inspect" => findings.Inspect(address),
                    "members" => findings.Members(address, call.Offset, limit),
                    "dismiss" or "undo" => findings.Decide(address, call.Op == "dismiss"),
                    _ => throw new IOException("Unknown search operation")
                };
            }
        }

        internal (CorrelationSnapshot Snapshot, int X, int Y) Locate(Address address)
        {
            lock (this)
                return findings?.Locate(address) ?? throw new IOException("Search " + state);
        }
    }

    internal string Call(SearchCall call, string folder)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (call.Offset < 0 || call.Count < 0) throw new IOException("Invalid search page");
        if (call.Count > 256) throw new IOException("Use pages of up to 256 entries");
        if (call.Op == "start")
        {
            if (call.Minimum is not (>= 0 and <= 1) || call.Count == 0 || call.Recipe is not { } recipe)
                throw new IOException("Expected a comparison, a minimum from 0 to 1 and a positive count");
            if (call.Workers is < 0 or > ScoredSearch.MaxWorkers)
                throw new IOException($"Use zero for sampling or 1 to {ScoredSearch.MaxWorkers} workers for exhaustive search");
            string Resolve(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, folder));
            var weights = recipe.Compare;
            recipe = recipe with
            {
                X = Resolve(recipe.X), Y = Resolve(recipe.Y),
                Compare = weights with { Table = weights.Table?.ToArray() }
            };
            string id = "S" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            var job = new Job(id, recipe, call.Count, call.Minimum, call.Workers);
            jobs.Add(id, job);
            job.Start();
            return JsonSerializer.Serialize(new { @ref = id });
        }
        var address = Address.Parse(call.Ref);
        if (!jobs.TryGetValue(address.Search, out var search))
            return JsonSerializer.Serialize(new { @ref = address.Search, state = "expired" });
        if (call.Op is "release" or "cancel" && address.Family >= 0)
            throw new IOException("Expected a search reference");
        if (call.Op == "release")
        {
            jobs.Remove(address.Search);
            search.Cancel();
            return JsonSerializer.Serialize(new { @ref = address.Search, state = "expired" });
        }
        return JsonSerializer.Serialize(search.Read(call, address), Wire);
    }

    internal (CorrelationSnapshot Snapshot, int X, int Y) Locate(string reference)
    {
        var address = Address.Parse(reference);
        if (!jobs.TryGetValue(address.Search, out var job)) throw new IOException("Search expired");
        return job.Locate(address);
    }

    // Identities are assigned once in the frozen, unsuppressed order.
    // Paging positions and the strongest visible member can then change.
    internal readonly record struct Address(string Search, int Family, int Member)
    {
        internal static Address Parse(string text)
        {
            string[] parts = text.Trim().ToUpperInvariant().Split('.');
            if (parts.Length is < 1 or > 3 || parts[0].Length < 2 || parts[0][0] != 'S' ||
                !parts[0].All(char.IsAsciiLetterOrDigit)) throw new IOException("Invalid search reference");
            int Index(int i, char prefix)
            {
                if (i >= parts.Length) return -1;
                if (parts[i].StartsWith(prefix) && int.TryParse(parts[i].AsSpan(1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number) && number > 0) return number - 1;
                throw new IOException("Invalid search reference");
            }
            return new(parts[0], Index(1, 'F'), Index(2, 'M'));
        }
    }

    public void Dispose()
    {
        closed = true;
        foreach (var job in jobs.Values) job.Cancel();
        jobs.Clear();
    }
}
