using DotCL;
using T80.Dml;

namespace T80.Lisp;

// A study is an immutable observation. Do not retain open SQLite readers
// or let a later read silently advance to the latest batch.
internal sealed class Signals
{
    private readonly string file, identity;
    private readonly Fleet fleet;
    private readonly Definition program;
    public string Pin => $"{fleet.Branch}@{fleet.Revision}";

    private Signals(string path, string reference)
    {
        file = Path.GetFullPath(path);
        using var db = Workspace.Open(file);
        identity = db.Id;
        fleet = db.ReadFleet(reference);
        program = db.GetBranch(fleet.Branch).Definition;
    }

    private Watch Rule(string name) =>
        program.Watches.FirstOrDefault(w => w.Name == name) ?? throw new ArgumentException($"No watch {name} in {Pin}");

    private object Steps(string name, bool onset)
    {
        int i = fleet.Watches.ToList().IndexOf(name);
        int lag = onset ? Rule(name).Consecutive - 1 : 0;
        if (i < 0) throw new ArgumentException($"No watch {name} in {Pin}");
        return DotclHost.ToLispVector(fleet.Members.Select(m => (object?)(m.First[i] - lag)).ToArray());
    }

    private object Readings(string subject, string signal, long start, int count)
    {
        if (start < 0 || count is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(count));
        using var db = Workspace.Open(file);
        if (db.Id != identity) throw new InvalidDataException("Workspace replaced.");
        int i = program.Signals.ToList().FindIndex(s => s.Name == signal);
        if (i < 0) throw new ArgumentException($"No signal {signal} in {Pin}");
        if (!fleet.Members.Any(m => m.Subject == subject)) throw new ArgumentException($"No subject {subject} in {Pin}");
        var result = new object?[count];
        foreach (var row in db.Trace(Pin, subject, start, count))
        {
            long at = row.Step - start;
            if (at >= count) break;
            result[at] = row.Values[i];
        }
        return DotclHost.ToLispVector(result);
    }

    public static void Register()
    {
        static Signals Of(object?[] a) => a[0] as Signals ?? throw new ArgumentException("Expected a study.");
        DotclHost.Register("%study", a => new Signals((string)a[0]!, (string)a[1]!));
        DotclHost.Register("%pin", a => Of(a).Pin);
        DotclHost.Register("%subjects", a => DotclHost.ToLispVector(Of(a).fleet.Members.Select(m => m.Subject).ToArray()));
        DotclHost.Register("%steps", a => Of(a).Steps((string)a[1]!, a[2] != null));
        DotclHost.Register("%rule", a =>
        {
            var r = Of(a).Rule((string)a[1]!);
            return DotclHost.ToLispList(new object?[] { r.Left, r.Op, r.Right, r.Factor, r.Offset, r.Consecutive });
        });
        DotclHost.Register("%readings", a => Of(a).Readings((string)a[1]!, (string)a[2]!,
            Convert.ToInt64(a[3]), Convert.ToInt32(a[4])));
    }
}
