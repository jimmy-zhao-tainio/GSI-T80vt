namespace T80.Analysis;

public static class History
{
    private const int MaxPaths = 50;
    private sealed record Commit(string Id, string Subject, bool Root, string[] Paths);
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

    public static Report Changes(string repository, string[] changed, int commits, int support, int limit)
    {
        if (!Path.IsPathFullyQualified(repository) || !Directory.Exists(repository))
            throw new ArgumentException("Expected an absolute working tree directory.");
        if (commits is < 1 or > 5000 || support < 1 || limit < 1)
            throw new ArgumentException("Expected 1 to 5000 commits and positive support and limit.");

        var git = new HistoryGit(repository);
        var info = git.Run(["rev-parse", "--is-inside-work-tree", "--is-shallow-repository", "--verify", "--quiet", "HEAD"], true)
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (info is not ["true", _, ..]) throw new IOException("Expected a Git working tree.");
        bool shallow = info[1] == "true", working = changed.Length == 0;
        var anchors = (working ? git.WorkingChanges() : changed.Select(GitPath)).ToHashSet(StringComparer.Ordinal);
        string[] columns = ["Changed", "Companion", "Together"];
        var notes = new List<string>
        {
            working ? $"{anchors.Count} staged, unstaged or untracked paths. Ignored untracked files excluded. Git filters disabled." :
                $"{anchors.Count} supplied paths relative to the repository root."
        };
        if (anchors.Count == 0 || info.Length < 3)
        {
            notes.Add(info.Length < 3 ? "No commits at HEAD." : "No working changes.");
            return new("change-propagation", columns, [], [.. notes], 0);
        }

        string history = git.Run(["log", $"--max-count={commits + 1}", "--no-merges", "--root", "--no-relative",
            "--no-ext-diff", "--no-textconv", "--no-renames", "--no-color", "--no-decorate", "--no-notes",
            "--no-show-signature", "--encoding=UTF-8", "--name-only", "-z", "--format=%x00%H%x00%P%x00%s", info[2], "--"]);
        int scanned = 0, broad = 0, boundary = 0;
        bool more = false;
        var touches = new Dictionary<string, List<Commit>>(StringComparer.Ordinal);
        foreach (var commit in Read(history))
        {
            if (scanned == commits) { more = true; break; }
            scanned++;
            if (shallow && commit.Root) { boundary++; continue; }
            if (commit.Paths.Length > MaxPaths) { broad++; continue; }
            foreach (string path in commit.Paths)
                if (anchors.Contains(path))
                {
                    if (!touches.TryGetValue(path, out var hits)) touches[path] = hits = [];
                    hits.Add(commit);
                }
        }
        notes.Add($"{scanned} non-merge commits at {info[2]} ({(more ? "window limited" : "available history")}). " +
            $"Excluded {broad} with over {MaxPaths} paths.");
        if (shallow) notes.Add($"Shallow history. Excluded {boundary} apparent roots.");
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
            bool root = Field().Length == 0;
            string subject = Field();
            if (at < log.Length && log[at] == '\n') at++;
            var names = new List<string>();
            while (at < log.Length && log[at] != '\0')
            {
                string path = Field();
                if (names.Count <= MaxPaths) names.Add(path);
            }
            if (subject.Length > 160) subject = subject[..(char.IsHighSurrogate(subject[159]) ? 159 : 160)] + "...";
            yield return new(id, subject, root, [.. names]);
        }
    }
}
