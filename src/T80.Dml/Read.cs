namespace T80.Dml;

public sealed record Evidence(string Pin, Definition Program, Watch Rule, string Subject,
    Finding? First, long LastStep, long Gaps, long Unknown, IReadOnlyList<Observation> Rows)
{
    public bool HasPredecessor => First != null && Rows.Count != 0 && Rows[0].Step == First.Onset - 1;
    public bool Truncated => First != null && Rows.Count != 0 && Rows[^1].Step < First.Confirmed;
}

public sealed partial class Workspace
{
    // Resolve the input revision once. All subsequent reads use that same cut,
    // even if another producer commits while we are assembling the result.
    public Fleet ReadFleet(string reference)
    {
        var (branch, revision) = Resolve(reference);
        long rows = (long)Scalar("SELECT coalesce(sum(n),0) FROM batch WHERE rev<=$0", revision)!;
        var watches = branch.Definition.Watches.Select(w => w.Name).ToArray();
        var roster = Roster(revision);
        var hits = new Dictionary<string, long?[]>(StringComparer.Ordinal);
        using var cmd = Command("SELECT subject,rule,confirmed FROM hit WHERE branch=$0 AND rev<=$1", branch.Name, revision);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string key = reader.GetString(0);
            if (!hits.TryGetValue(key, out var first))
                hits.Add(key, first = new long?[watches.Length]);
            first[Array.IndexOf(watches, reader.GetString(1))] = reader.GetInt64(2);
        }
        var members = roster.Select(kv =>
            new Member(kv.Key, kv.Value.Last, kv.Value.Gaps, hits.GetValueOrDefault(kv.Key) ?? new long?[watches.Length])
            { Unknown = kv.Value.Unknown }).ToArray();
        return new(branch.Definition.Name, branch.Name, revision, rows, watches, members);
    }

    private void CheckTarget(Branch branch, long revision, string watch, string subject)
    {
        if (!branch.Definition.Watches.Any(w => w.Name == watch))
            throw new InvalidDataException($"No watch '{watch}' in {branch.Name}.");
        if (Scalar("SELECT 1 FROM roster WHERE subject=$0 AND rev<=$1 LIMIT 1", subject, revision) == null)
            throw new InvalidDataException($"Subject '{subject}' was never observed through revision {revision}.");
    }

    public Finding? Find(string reference, string watch, string subject)
    {
        var (branch, revision) = Resolve(reference);
        CheckTarget(branch, revision, watch, subject);
        using var cmd = Command("""
            SELECT onset,confirmed,rev FROM hit
            WHERE branch=$0 AND subject=$1 AND rule=$2 AND rev<=$3
            """, branch.Name, subject, watch, revision);
        using var r = cmd.ExecuteReader();
        return r.Read() ? new(subject, watch, r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)) : null;
    }

    public Finding[] Changes(string reference, long after, int limit, Finding? cursor = null, string? watch = null)
    {
        var (branch, revision) = Resolve(reference);
        if (after < 0 || after > revision || limit is < 1 or > 10000)
            throw new InvalidDataException("Expected a revision up to the requested cut and a limit in 1..10000.");
        if (watch != null && !branch.Definition.Watches.Any(w => w.Name == watch))
            throw new InvalidDataException($"No watch '{watch}' in {branch.Name}.");
        using var cmd = Command("""
            SELECT subject,rule,onset,confirmed,rev FROM hit WHERE branch=$0 AND rev>$1 AND rev<=$2
            AND (rev,subject,rule)>($4,$5,$6) AND ($7 IS NULL OR rule=$7)
            ORDER BY rev,subject,rule LIMIT $3
            """, branch.Name, after, revision, limit, cursor?.Revision ?? after,
                cursor?.Subject ?? "", cursor?.Watch ?? "", watch);
        using var r = cmd.ExecuteReader();
        var result = new List<Finding>();
        while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4)));
        return result.ToArray();
    }

    public Observation[] Trace(string reference, string subject, long start, int limit)
    {
        var (branch, revision) = Resolve(reference);
        if (start < 0 || limit is < 1 or > 10000)
            throw new InvalidDataException("Expected a nonnegative start and a limit in 1..10000.");
        using var cmd = Command("""
            SELECT * FROM sample WHERE subject=$0 AND rev<=$1 AND step>=$2 ORDER BY step LIMIT $3
            """, subject, revision, start, limit);
        using var r = cmd.ExecuteReader();
        var rows = new List<Observation>();
        while (r.Read())
        {
            var values = new double?[branch.Definition.Signals.Count];
            for (int i = 0; i < values.Length; i++)
                if (!r.IsDBNull(i + 3)) values[i] = r.GetDouble(i + 3);
            rows.Add(new(r.GetInt64(1), r.GetInt64(2), values));
        }
        return rows.ToArray();
    }

    public Evidence Explain(string reference, string watch, string subject)
    {
        var (branch, revision) = Resolve(reference);
        string pin = $"{branch.Name}@{revision}";
        var hit = Find(pin, watch, subject);
        var rule = branch.Definition.Watches.Single(w => w.Name == watch);
        long last, gaps, unknown;
        using (var cmd = Command("""
            SELECT last,gaps,unknowns FROM roster WHERE subject=$0 AND rev<=$1 ORDER BY rev DESC LIMIT 1
            """, subject, revision))
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) throw new InvalidDataException("Missing subject history.");
            last = row.GetInt64(0);
            gaps = row.GetInt64(1);
            unknown = row.GetInt64(2);
        }
        // A still-open question needs evidence too. Include its recent inputs.
        // Use the step immediately before onset, never bridge a gap silently.
        int limit = Math.Min(25, rule.Consecutive + 1);
        long start = Math.Max(0, hit == null ? last - limit + 1 : hit.Onset - 1);
        var samples = Trace(pin, subject, start, limit);
        if (hit != null) samples = samples.Where(r => r.Step <= hit.Confirmed).ToArray();
        return new(pin, branch.Definition, rule, subject, hit, last, gaps, unknown, samples);
    }

    public Note Point(string reference, string watch, string subject, string text, long? replyTo = null) =>
        Write(() =>
        {
            var (branch, revision) = Resolve(reference);
            CheckTarget(branch, revision, watch, subject);
            if (string.IsNullOrWhiteSpace(text) || text.Length > 1024 || text.Any(char.IsControl))
                throw new InvalidDataException("Use one line of up to 1024 characters.");
            if (replyTo.HasValue && Scalar("SELECT 1 FROM note WHERE id=$0 AND rule=$1 AND subject=$2",
                replyTo.Value, watch, subject) == null)
                throw new InvalidDataException("A reply must refer to the same watch and subject as its parent.");
            string pin = $"{branch.Name}@{revision}";
            Exec("INSERT INTO note(pin,rule,subject,body,parent) VALUES($0,$1,$2,$3,$4)", pin, watch, subject, text, replyTo);
            return new Note((long)Scalar("SELECT last_insert_rowid()")!, pin, watch, subject, text, replyTo);
        });

    public Note[] Notes(long after = 0, int limit = int.MaxValue)
    {
        using var cmd = Command("SELECT id,pin,rule,subject,body,parent FROM note WHERE id>$0 ORDER BY id LIMIT $1", after, limit);
        using var r = cmd.ExecuteReader();
        var notes = new List<Note>();
        while (r.Read()) notes.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.IsDBNull(5) ? null : r.GetInt64(5)));
        return notes.ToArray();
    }
}
