namespace T80.Analysis;

public static partial class History
{
    private readonly record struct Consumer(string Path, string Project);

    public static BoundaryFrame Boundary(string repository, string selection, string revision = "HEAD",
        int commits = 12, bool capture = false, CancellationToken token = default)
    {
        if (commits is < 1 or > 128) throw new ArgumentException("Expected 1..128 non-merge commits.");
        var parts = selection.Split('#', 2);
        var anchor = Relative(parts[0], false);
        string selector = parts.Length == 1 ? "" : parts[1];
        if (!anchor.EndsWith(".cs", StringComparison.Ordinal) || parts.Length > 1 && string.IsNullOrWhiteSpace(selector))
            throw new ArgumentException("Expected path.cs, path.cs#Type or path.cs#Type.Member.");
        var (git, shallow, pin) = HistoryGit.Open(repository, revision, token);
        if (pin == null) throw new IOException("Commit unavailable in the local repository.");
        var window = ReadWindow(git, pin, commits, skipRoots: true, token);
        var sources = new BoundarySources(git, token);
        var timeline = new List<BoundaryColumn>();
        var rows = new Dictionary<Consumer, Dictionary<int, BoundaryCell>>();
        var sites = new List<BoundarySite>();
        var indices = new Dictionary<(BoundarySite, string), int>();
        var diagnostics = new HashSet<string>(StringComparer.Ordinal);
        string? lastId = null;
        BoundaryBinding? last = null;
        int changes = 0;
        BoundaryBinding Bind(string id)
        {
            if (id == lastId) return last!;
            var snapshot = new BoundaryBinding(sources.Read(id), anchor, selector, token);
            snapshot.Read(last);
            foreach (var issue in snapshot.Issues)
                if (diagnostics.Count < 512) diagnostics.Add(issue);
            if (capture)
                foreach (var use in snapshot.Uses)
                {
                    sources.Keep(use.Site.Use.Path);
                    foreach (var declaration in use.Site.Declarations) sources.Keep(declaration.Path);
                }
            lastId = id;
            return last = snapshot;
        }

        int? Intern(BoundaryBinding.Use? use)
        {
            if (use == null) return null;
            var site = use.Site;
            var key = (site with { Declarations = Array.Empty<SourceLocation>() },
                string.Join('\0', site.Declarations.Select(l => $"{l.Path}\0{l.Blob}:{l.Line}:{l.Column}")));
            if (indices.TryGetValue(key, out int index)) return index;
            if (sites.Count >= 40000) throw new InvalidDataException("Too many historical sites. Narrow the selector or history.");
            indices.Add(key, sites.Count);
            sites.Add(site);
            return sites.Count - 1;
        }

        foreach (var commit in window.Commits.Reverse())
        {
            token.ThrowIfCancellationRequested();
            var before = Bind(commit.Parent);
            var after = Bind(commit.Id);
            int column = timeline.Count;
            bool available = before.Available && after.Available;
            bool touched = commit.Paths.Contains(anchor) ||
                before.Targets.Values.Concat(after.Targets.Values).Any(t => t.Locations.Any(l => commit.Paths.Contains(l.Path)));
            timeline.Add(new(commit.Id, commit.Parent, commit.Date, commit.Subject, touched, available,
                before.Issues.Union(after.Issues).Count()));
            static Consumer Key(BoundaryBinding.Use use) => new(use.Site.Use.Path, use.Project);
            var oldGroups = before.Uses.ToLookup(Key);
            var newGroups = after.Uses.ToLookup(Key);
            foreach (var key in oldGroups.Select(g => g.Key).Union(newGroups.Select(g => g.Key)))
            {
                token.ThrowIfCancellationRequested();
                if (!rows.TryGetValue(key, out var cells)) rows.Add(key, cells = []);
                var evidence = new List<BoundaryChange>();
                var old = oldGroups[key].ToList();
                var next = newGroups[key].ToList();

                void Add(BoundaryBinding.Use? a, BoundaryBinding.Use? b, string state)
                {
                    var site = (a ?? b)!.Site;
                    var target = (site.Project, site.Symbol);
                    bool changed = before.Targets.TryGetValue(target, out var x) &&
                        after.Targets.TryGetValue(target, out var y) && x.Body != y.Body;
                    if (!available || a?.Site.Diagnostic != null || b?.Site.Diagnostic != null) state = "unknown";
                    evidence.Add(new(state, Intern(a), Intern(b), changed));
                    if (++changes > 100000) throw new InvalidDataException("Over 100000 witnesses. Narrow the selector or history.");
                }

                // A caller can gain a parameter without changing a single
                // invocation. Conversely identical tokens can switch overloads.
                // After matching exact multisets, only align unique witnesses.
                void Pair<T>(Func<BoundaryBinding.Use, T> group, string state, bool unique = true) where T : notnull
                {
                    var left = old.ToLookup(group);
                    var right = next.ToLookup(group);
                    var seen = new HashSet<BoundaryBinding.Use>();
                    foreach (var a in left)
                    {
                        var b = right[a.Key];
                        if (unique && (a.Count() != 1 || b.Count() != 1)) continue;
                        foreach (var (x, y) in a.Zip(b))
                        {
                            Add(x, y, state);
                            seen.Add(x);
                            seen.Add(y);
                        }
                    }
                    old.RemoveAll(seen.Contains);
                    next.RemoveAll(seen.Contains);
                }
                static (string, string) Target(BoundaryBinding.Use u) => (u.Site.Project, u.Site.Symbol);
                Pair(u => (u.Site.Caller, Target(u), u.Tokens), "retained", unique: false);
                Pair(u => (u.Site.Caller.Split('(')[0], Target(u), u.Tokens), "retained");
                Pair(u => (u.Site.Caller, u.Tokens), "rebound");
                Pair(u => (u.Site.Caller, Target(u)), "changed");
                bool edited = commit.Paths.Contains(key.Path);
                bool unresolvedAfter = !edited || next.Any(n => n.Site.Diagnostic != null);
                bool unresolvedBefore = !edited || old.Any(n => n.Site.Diagnostic != null);
                foreach (var use in old) Add(use, null, unresolvedAfter ? "unknown" : "removed");
                foreach (var use in next) Add(null, use, unresolvedBefore ? "unknown" : "added");
                cells.Add(column, new(commit.Paths.Contains(key.Path), [.. evidence.OrderBy(c => c.State switch
                {
                    "rebound" => -1, "added" => 0, "changed" => 1, "removed" => 2, "unknown" => 3, _ => c.DeclarationChanged ? 4 : 5
                })]));
            }
        }
        token.ThrowIfCancellationRequested();
        var ordered = rows.OrderBy(x => x.Key.Path, StringComparer.Ordinal).ThenBy(x => x.Key.Project, StringComparer.Ordinal)
            .Select(x => new BoundaryRow(x.Key.Path, x.Key.Project,
                [.. Enumerable.Range(0, timeline.Count).Select(i => x.Value.GetValueOrDefault(i) ??
                    new BoundaryCell(window.Commits[^(i + 1)].Paths.Contains(x.Key.Path), []))])).ToArray();
        if (timeline.Count == 0) diagnostics.Add("No eligible commits in this history window.");
        return new(new("boundary", pin, selection,
            "Static C# projection / runtime " + Environment.Version + " / default symbols / no packages or generators",
            commits, window.Scanned, window.Roots, window.Broad, shallow, window.More,
            [.. timeline], ordered, [.. sites], [.. diagnostics.Order(StringComparer.Ordinal)]), sources.Archive);
    }
}
