using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace T80.Dml;

public sealed partial class Workspace
{
    private sealed class Progress
    {
        public long Last = -1, Gaps, Unknown;
        public bool Changed;
    }

    private sealed class ProgramState
    {
        private readonly (Watch Rule, int Left, int Right)[] rules;
        private readonly Dictionary<string, int[]> counts = new(StringComparer.Ordinal);
        public readonly string Name;
        public readonly List<Finding> Found = [];

        public ProgramState(Branch branch)
        {
            Name = branch.Name;
            var index = branch.Definition.Signals.Select((signal, i) => (signal.Name, i))
                .ToDictionary(p => p.Name, p => p.i, StringComparer.OrdinalIgnoreCase);
            rules = branch.Definition.Watches.Select(w =>
                (w, index[w.Left], w.Right == null ? -1 : index[w.Right])).ToArray();
        }

        private int[] For(string subject)
        {
            if (!counts.TryGetValue(subject, out var state))
                counts.Add(subject, state = new int[rules.Length]);
            return state;
        }

        public void Restore(string subject, string rule, int count) =>
            For(subject)[Array.FindIndex(rules, r => r.Rule.Name == rule)] = count;

        public void Observe(string subject, long step, long revision, bool gap, double[] values)
        {
            var state = For(subject);
            for (int i = 0; i < rules.Length; i++)
            {
                if (state[i] < 0) continue; // already confirmed on this branch
                var (rule, lhs, rhs) = rules[i];
                double left = values[lhs], right = rhs == -1 ? 0 : values[rhs];
                if (gap) state[i] = 0;
                if (double.IsNaN(left) || double.IsNaN(right) || !rule.Test(left, right))
                    state[i] = 0;
                else if (++state[i] == rule.Consecutive)
                {
                    Found.Add(new(subject, rule.Name, step - rule.Consecutive + 1, step, revision));
                    state[i] = -1;
                }
            }
        }

        public void Commit(Workspace db)
        {
            foreach (var hit in Found)
                db.Exec("INSERT INTO hit VALUES($0,$1,$2,$3,$4,$5)", Name, hit.Subject, hit.Watch,
                    hit.Onset, hit.Confirmed, hit.Revision);
            db.Exec("DELETE FROM tail WHERE branch=$0", Name);
            foreach (var (subject, state) in counts)
                for (int i = 0; i < rules.Length; i++)
                    if (state[i] > 0) db.Exec("INSERT INTO tail VALUES($0,$1,$2,$3)", Name, subject,
                        rules[i].Rule.Name, state[i]);
        }
    }

    private ProgramState Restore(Branch branch)
    {
        var program = new ProgramState(branch);
        using var cmd = Command("""
            SELECT subject,rule,streak FROM tail WHERE branch=$0
            UNION ALL SELECT subject,rule,-1 FROM hit WHERE branch=$0
            """, branch.Name);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) program.Restore(reader.GetString(0), reader.GetString(1), reader.GetInt32(2));
        return program;
    }

    private Dictionary<string, Progress> Roster(long revision)
    {
        using var cmd = Command("""
            WITH active AS (SELECT subject,max(rev) AS rev FROM roster WHERE rev<=$0 GROUP BY subject)
            SELECT r.subject,r.last,r.gaps,r.unknowns FROM active JOIN roster r USING(subject,rev)
            ORDER BY r.subject
            """, revision);
        using var reader = cmd.ExecuteReader();
        var result = new Dictionary<string, Progress>(StringComparer.Ordinal);
        while (reader.Read()) result.Add(reader.GetString(0), new()
        {
            Last = reader.GetInt64(1), Gaps = reader.GetInt64(2), Unknown = reader.GetInt64(3)
        });
        return result;
    }

    private static bool ValidKey(string key) => key.Length is > 0 and <= 128 &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/');

    // Publish the samples, first confirmations and any unfinished streaks as one cut.
    public Receipt Append(string label, TextReader input, long? expectedHead = null,
        long? expectedRows = null, string? expectedDigest = null) => Write(() =>
    {
        long head = Head, rev = head + 1;
        if (expectedHead.HasValue && expectedHead.Value != head)
            throw new InvalidDataException($"Stale write. Expected revision {expectedHead}, found {head}.");
        if (!ValidKey(label) || Scalar("SELECT 1 FROM batch WHERE label=$0", label) != null)
            throw new InvalidDataException($"Batch '{label}' is invalid or already committed.");
        var branches = Branches();
        var signals = branches[0].Definition.Signals;
        string header = "subject\tstep\t" + string.Join('\t', signals.Select(s => s.Name));
        if (input.ReadLine() != header)
            throw new InvalidDataException("Expected TSV header " + header);
        var roster = Roster(head);
        var programs = branches.Where(b => b.FrozenAt == null).Select(Restore).ToArray();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void HashLine(string text)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(text));
            hash.AppendData("\n"u8);
        }
        HashLine(header);
        var values = new double[signals.Count];
        var args = new object?[values.Length + 3];
        using var cmd = Command("INSERT INTO sample VALUES(" +
            string.Join(',', Enumerable.Range(0, args.Length).Select(i => "$" + i)) + ")", args);
        var p = cmd.Parameters;
        p[2].Value = rev;
        cmd.Prepare();
        long n = 0;
        while (input.ReadLine() is { } line)
        {
            if (line.Length > 8192) throw new InvalidDataException($"Oversized TSV record at line {n + 2}.");
            var fields = line.Split('\t');
            var subject = fields[0];
            if (fields.Length != values.Length + 2 || !ValidKey(subject) ||
                !long.TryParse(fields[1], NumberStyles.None, Inv, out long step))
                throw new InvalidDataException($"Bad TSV record at line {n + 2}.");
            if (!roster.TryGetValue(subject, out var state))
                roster.Add(subject, state = new Progress());
            if (step <= state.Last)
                throw new InvalidDataException($"Non-increasing step {step} for {subject} at line {n + 2}.");
            long skipped = state.Last < 0 ? 0 : step - state.Last - 1;
            state.Last = step;
            state.Gaps += skipped;
            state.Changed = true;
            bool incomplete = false;
            p[0].Value = subject;
            p[1].Value = step;
            for (int i = 0; i < values.Length; i++)
            {
                string word = fields[i + 2];
                if (word == "?")
                {
                    values[i] = double.NaN;
                    incomplete = true;
                    p[i + 3].Value = DBNull.Value;
                }
                else
                {
                    if (!double.TryParse(word, NumberStyles.Float, Inv, out values[i]) || !double.IsFinite(values[i]))
                        throw new InvalidDataException($"Bad {signals[i].Name} at line {n + 2}.");
                    p[i + 3].Value = values[i];
                }
            }
            if (incomplete) state.Unknown++;
            foreach (var program in programs) program.Observe(subject, step, rev, skipped != 0, values);
            cmd.ExecuteNonQuery();
            HashLine(line);
            n++;
        }
        if (n == 0) throw new InvalidDataException("No observations in this batch.");
        string digest = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (expectedRows != null && expectedRows != n)
            throw new InvalidDataException($"Expected {expectedRows} rows, received {n}.");
        if (expectedDigest != null && !string.Equals(expectedDigest, digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Input SHA-256 mismatch.");
        foreach (var (subject, state) in roster)
            if (state.Changed)
                Exec("INSERT INTO roster VALUES($0,$1,$2,$3,$4)", subject, rev, state.Last, state.Gaps, state.Unknown);
        foreach (var program in programs) program.Commit(this);
        Exec("INSERT INTO batch VALUES($0,$1,$2,$3)", rev, label, n, digest);
        return new Receipt(rev, label, n, digest);
    });

    // A fork can change any rules. It replays the original observations, never
    // a summary of the parent. Thereafter it subscribes to the same inputs.
    public Branch Fork(string parent, string name, Definition definition) => Write(() =>
    {
        definition.Validate();
        var original = GetBranch(parent);
        if (!definition.Signals.SequenceEqual(original.Definition.Signals))
            throw new InvalidDataException("A branch must keep the original ordered signal names and units.");
        if (Scalar("SELECT 1 FROM branch WHERE name=$0", name) != null)
            throw new InvalidDataException($"Branch '{name}' already exists.");
        long head = Head;
        Register(name, parent, head, definition);
        var branch = new Branch(name, parent, head, definition);
        var program = new ProgramState(branch);
        using (var cmd = Command("SELECT * FROM sample ORDER BY subject,step"))
        using (var reader = cmd.ExecuteReader())
        {
            var values = new double[definition.Signals.Count];
            string? last = null;
            long previous = -1;
            while (reader.Read())
            {
                string subject = reader.GetString(0);
                long step = reader.GetInt64(1);
                for (int i = 0; i < values.Length; i++)
                    values[i] = reader.IsDBNull(i + 3) ? double.NaN : reader.GetDouble(i + 3);
                program.Observe(subject, step, reader.GetInt64(2), last == subject && step - previous > 1, values);
                previous = step;
                last = subject;
            }
        }
        program.Commit(this);
        return branch;
    });
}
