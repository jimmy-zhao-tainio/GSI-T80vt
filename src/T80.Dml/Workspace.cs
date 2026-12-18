using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.RegularExpressions;

namespace T80.Dml;

public sealed record Fleet(string Name, string Branch, long Revision, long Rows,
    IReadOnlyList<string> Watches, IReadOnlyList<Member> Members);

public sealed record Member(string Subject, long LastStep, long Gaps, IReadOnlyList<long?> First)
{
    public long Unknown { get; init; }
}

public sealed record Branch(string Name, string? Parent, long CreatedAt, Definition Definition, long? FrozenAt = null);
public sealed record Receipt(long Revision, string Label, long Rows, string Digest);
public sealed record Finding(string Subject, string Watch, long Onset, long Confirmed, long Revision);
public sealed record Observation(long Step, long Revision, IReadOnlyList<double?> Values);
public sealed record Note(long Number, string Reference, string Watch, string Subject, string Text, long? ReplyTo);

// A workspace is one append-only observation stream. Branches are named,
// immutable programs over that same stream. A cut pins an input revision.
public sealed partial class Workspace : IDisposable
{
    private readonly SqliteConnection db;
    private SqliteTransaction? tx;
    public string Id { get; }
    public long Head => (long)Scalar("SELECT coalesce(max(rev),0) FROM batch")!;
    private const int AppId = 0x47534931; // GSI1
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private Workspace(string path, SqliteOpenMode mode, Definition? create = null)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path), Mode = mode, Pooling = false,
            DefaultTimeout = 20, ForeignKeys = true
        }.ToString());
        try
        {
            db.Open();
            Exec("PRAGMA trusted_schema=OFF");
            if (create != null) Initialize(create);
            if ((long)Scalar("PRAGMA application_id")! != AppId || (long)Scalar("PRAGMA user_version")! != 1)
                throw new InvalidDataException("Expected a Type 80 workspace, version 1.");
            Id = (string)Scalar("SELECT id FROM workspace")!;
        }
        catch { db.Dispose(); throw; }
    }

    public static Workspace Open(string path, bool write = false) =>
        new(path, write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly);

    public static Workspace Create(string path, Definition definition)
    {
        definition.Validate();
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        return new(path, SqliteOpenMode.ReadWrite, definition);
    }

    private void Initialize(Definition definition)
    {
        string columns = string.Join(",", definition.Signals.Select((_, i) => $"v{i} REAL"));
        Exec("PRAGMA journal_mode=WAL");
        Write(() =>
        {
            Exec($"""
                PRAGMA application_id={AppId};
                PRAGMA user_version=1;
                CREATE TABLE workspace(id TEXT PRIMARY KEY);
                CREATE TABLE branch(name TEXT PRIMARY KEY,parent TEXT REFERENCES branch,created INTEGER,xml TEXT,digest TEXT,frozen INTEGER);
                CREATE TABLE batch(rev INTEGER PRIMARY KEY,label TEXT UNIQUE,n INTEGER,digest TEXT);
                CREATE TABLE sample(subject TEXT,step INTEGER,rev INTEGER,{columns},PRIMARY KEY(subject,step)) WITHOUT ROWID;
                CREATE TABLE roster(subject TEXT,rev INTEGER,last INTEGER,gaps INTEGER,unknowns INTEGER,
                    PRIMARY KEY(subject,rev)) WITHOUT ROWID;
                CREATE TABLE hit(branch TEXT,subject TEXT,rule TEXT,onset INTEGER,confirmed INTEGER,rev INTEGER,
                    PRIMARY KEY(branch,subject,rule)) WITHOUT ROWID;
                CREATE INDEX changes ON hit(branch,rev);
                CREATE TABLE tail(branch TEXT,subject TEXT,rule TEXT,streak INTEGER,
                    PRIMARY KEY(branch,subject,rule)) WITHOUT ROWID;
                CREATE TABLE note(id INTEGER PRIMARY KEY,pin TEXT,rule TEXT,subject TEXT,body TEXT,parent INTEGER REFERENCES note);
                """);
            Exec("INSERT INTO workspace VALUES($0)", Guid.NewGuid().ToString("N"));
            Register("main", null, 0, definition);
            return 0;
        });
    }

    private T Write<T>(Func<T> body)
    {
        using var transaction = db.BeginTransaction(deferred: false);
        tx = transaction;
        try
        {
            T result = body();
            transaction.Commit();
            return result;
        }
        finally { tx = null; }
    }

    private SqliteCommand Command(string sql, params object?[] values)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++)
            cmd.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql, params object?[] values)
    {
        using var cmd = Command(sql, values);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params object?[] values)
    {
        using var cmd = Command(sql, values);
        return cmd.ExecuteScalar();
    }

    private void Register(string name, string? parent, long created, Definition definition)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_-]{0,47}\z"))
            throw new InvalidDataException("Expected a simple branch name.");
        Exec("INSERT INTO branch VALUES($0,$1,$2,$3,$4,NULL)", name, parent, created, definition.ToXml(), definition.Id);
    }

    public long Freeze(string name, long expectedHead) => Write(() =>
    {
        var b = GetBranch(name);
        if (name == "main" || b.FrozenAt != null || expectedHead != Head)
            throw new InvalidDataException("Freeze requires a live alternative and the current revision.");
        Exec("UPDATE branch SET frozen=$0 WHERE name=$1", expectedHead, name);
        return expectedHead;
    });

    public Branch[] Branches()
    {
        using var cmd = Command("SELECT name,parent,created,xml,digest,frozen FROM branch ORDER BY rowid");
        using var read = cmd.ExecuteReader();
        var result = new List<Branch>();
        while (read.Read())
        {
            var def = Definition.Parse(read.GetString(3));
            if (def.Id != read.GetString(4)) throw new InvalidDataException("Branch definition does not match its stored ID.");
            result.Add(new(read.GetString(0), read.IsDBNull(1) ? null : read.GetString(1), read.GetInt64(2), def,
                read.IsDBNull(5) ? null : read.GetInt64(5)));
        }
        return result.ToArray();
    }

    public Branch GetBranch(string name) => Branches().FirstOrDefault(b => b.Name == name)
        ?? throw new InvalidDataException($"No such branch '{name}'.");

    public (Branch Branch, long Revision) Resolve(string reference)
    {
        var parts = reference.Split('@', 2);
        long head = Head;
        var branch = GetBranch(parts[0]);
        head = branch.FrozenAt ?? head;
        long rev = head;
        if (parts.Length == 2 && (!long.TryParse(parts[1], NumberStyles.None, Inv, out rev) || rev > head))
            throw new InvalidDataException($"Invalid cut '{reference}'. Current input revision is {head}.");
        return (branch, rev);
    }

    public Receipt[] Batches(long after = 0)
    {
        using var cmd = Command("SELECT rev,label,n,digest FROM batch WHERE rev>$0 ORDER BY rev", after);
        using var read = cmd.ExecuteReader();
        var result = new List<Receipt>();
        while (read.Read()) result.Add(new(read.GetInt64(0), read.GetString(1), read.GetInt64(2), read.GetString(3)));
        return result.ToArray();
    }

    public void Dispose() => db.Dispose();
}
