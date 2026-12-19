namespace T80.Analysis;

public static partial class History
{
    private const int MaxPaths = 50;
    private sealed record Commit(string Id, string Parent, string Date, string Subject, string[] Paths);
    private sealed record Pair(string Anchor, string Other, bool Changed, int Together, int Touches, Commit[] Examples)
    {
        internal Observation Row()
        {
            string support = FormattableString.Invariant($"{Together}/{Touches} commits ({100d * Together / Touches:0.#}%)");
            return new(Other,
            [
                new("present", [new(Anchor, 0, Anchor)]),
                new(Changed ? "present" : "absent", Changed ? [new(Other, 0, Other)] : []),
                new("present", Examples.Select(e => new Evidence(Other, 0, e.Subject, e.Id)).ToArray(),
                    support, Together, Touches)
            ], $"{Anchor} with {Other} in {support}");
        }
    }

    public static Report Changes(string repository, string[] changed, int commits, int support, int limit,
        CancellationToken token = default)
    {
        if (commits is < 1 or > 5000 || support < 1 || limit < 1)
            throw new ArgumentException("Expected 1 to 5000 commits and positive support and limit.");

        var (git, shallow, revision) = HistoryGit.Open(repository, "HEAD", token);
        bool working = changed.Length == 0;
        var anchors = (working ? git.WorkingChanges() : changed.Select(GitPath)).ToHashSet(StringComparer.Ordinal);
        string[] columns = ["Changed", "Companion", "Together"];
        var notes = new List<string>
        {
            working ? $"{anchors.Count} staged, unstaged or untracked paths. Ignored untracked files excluded. Git filters disabled." :
                $"{anchors.Count} supplied paths relative to the repository root."
        };
        if (anchors.Count == 0 || revision == null)
        {
            notes.Add(revision == null ? "No commits at HEAD." : "No working changes.");
            return new("change-propagation", columns, [], [.. notes], 0);
        }

        var window = ReadWindow(git, revision, commits, skipRoots: shallow, token);
        var touches = new Dictionary<string, List<Commit>>(StringComparer.Ordinal);
        foreach (var commit in window.Commits)
        {
            foreach (string path in commit.Paths)
                if (anchors.Contains(path))
                {
                    if (!touches.TryGetValue(path, out var hits)) touches[path] = hits = [];
                    hits.Add(commit);
                }
        }
        notes.Add($"{window.Scanned} non-merge commits at {revision} ({(window.More ? "window limited" : "available history")}). " +
            $"Excluded {window.Broad} with over {MaxPaths} paths.");
        if (shallow) notes.Add($"Shallow history. Excluded {window.Roots} apparent roots.");
        notes.Add($"{touches.Count}/{anchors.Count} anchors observed. Minimum {support} shared commits. " +
            "Denominator counts eligible commits touching the anchor. Renames count as delete and add.");
        notes.Add("Absent companions first, then shared count and proportion. Changed pairs appear once in path order.");

        // Count one anchor at a time. Bound the retained pairs even for a
        // supplied change set covering most of the tree.
        var best = new List<Pair>();
        int total = 0;
        IEnumerable<Pair> Ranked() => best.OrderBy(p => p.Changed).ThenByDescending(p => p.Together)
            .ThenBy(p => p.Touches).ThenBy(p => p.Other, StringComparer.Ordinal).ThenBy(p => p.Anchor, StringComparer.Ordinal)
            .Take(limit);
        foreach (var (anchor, hits) in touches)
        {
            token.ThrowIfCancellationRequested();
            if (hits.Count < support) continue;
            var groups = hits.SelectMany(c => c.Paths, (commit, path) => (commit, path))
                .Where(x => x.path != anchor).GroupBy(x => x.path, x => x.commit, StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (group.Count() < support) continue;
                bool present = anchors.Contains(group.Key);
                if (present && string.CompareOrdinal(anchor, group.Key) > 0) continue;
                total++;
                best.Add(new(anchor, group.Key, present, group.Count(), hits.Count, group.Take(3).ToArray()));
                if (best.Count >= 2L * limit) best = Ranked().ToList();
            }
        }
        return new("change-propagation", columns, Ranked().Select(p => p.Row()).ToArray(), [.. notes], total);
    }

    private static string GitPath(string value)
    {
        if (Path.IsPathRooted(value)) throw new ArgumentException("Expected a repository-relative Git path.");
        string path = value.Replace(Path.DirectorySeparatorChar, '/');
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (path.Contains('\0') || path.Split('/').Any(s => s is "" or "." or ".."))
            throw new ArgumentException("Expected a repository-relative Git path.");
        return path;
    }

    private sealed record Window(Commit[] Commits, int Scanned, int Roots, int Broad, bool More);

    private static Window ReadWindow(HistoryGit git, string revision, int commits, bool skipRoots, CancellationToken token)
    {
        string history = git.Run(["log", $"--max-count={commits + 1}", "--no-merges", "--root", "--no-relative",
            "--no-ext-diff", "--no-textconv", "--no-renames", "--no-color", "--no-decorate", "--no-notes",
            "--no-show-signature", "--encoding=UTF-8", "--name-only", "-z", "--format=%x00%H%x00%P%x00%cs%x00%s",
            revision, "--"]);
        int scanned = 0, roots = 0, broad = 0;
        var kept = new List<Commit>();
        foreach (var commit in Read(history))
        {
            token.ThrowIfCancellationRequested();
            if (scanned == commits) return new([.. kept], scanned, roots, broad, true);
            scanned++;
            if (skipRoots && commit.Parent.Length == 0) { roots++; continue; }
            if (commit.Paths.Length > MaxPaths) { broad++; continue; }
            kept.Add(commit);
        }
        return new([.. kept], scanned, roots, broad, false);
    }

    // Each header starts with an empty field. Git writes one LF between
    // the subject terminator and the first path. No other whitespace is syntax.
    private static IEnumerable<Commit> Read(string log)
    {
        int at = 0;
        string Field()
        {
            int begin = at, end = log.IndexOf('\0', at);
            if (end < 0) throw new InvalidDataException("Incomplete Git log.");
            at = end + 1;
            return log[begin..end];
        }
        while (at < log.Length)
        {
            if (Field() != "") throw new InvalidDataException("Invalid Git log header.");
            string id = Field();
            string parent = Field(), date = Field();
            string subject = Field();
            if (at < log.Length && log[at] == '\n') at++;
            var names = new List<string>();
            while (at < log.Length && log[at] != '\0')
            {
                string path = Field();
                if (names.Count <= MaxPaths && !names.Contains(path, StringComparer.Ordinal)) names.Add(path);
            }
            if (subject.Length > 160) subject = subject[..(char.IsHighSurrogate(subject[159]) ? 159 : 160)] + "...";
            yield return new(id, parent, date, subject, [.. names]);
        }
    }
}
