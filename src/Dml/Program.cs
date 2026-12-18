using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using T80.Dml;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);
try { return Run(args); }
catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
    FormatException or UnauthorizedAccessException or SqliteException or OverflowException)
{
    Console.Error.WriteLine("dml\t" + ex.Message.ReplaceLineEndings(" "));
    return 2;
}

static int Run(string[] args)
{
    if (args is [] or ["help"] or ["--help"])
    {
        Console.WriteLine("""
            dml create FILE PROGRAM.dml
            dml append FILE LABEL TSV [EXPECTED_HEAD [ROWS SHA256]]
            dml brief FILE [BRANCH[@REV]]
            dml resume FILE [REF [AFTER_REV [AFTER_NOTE]]]
            dml describe FILE [BRANCH]
            dml history FILE
            dml changes FILE REF AFTER_REV [LIMIT [REV:SUBJECT:WATCH]]
            dml wait FILE BRANCH AFTER_REV SECONDS [WATCH]
            dml why FILE REF/WATCH/SUBJECT
            dml trace FILE REF SUBJECT START_STEP [LIMIT]
            dml fork FILE PARENT NAME PROGRAM.dml
            dml tune FILE PARENT NAME WATCH factor|offset|consecutive VALUE
            dml compare FILE LEFT_REF RIGHT_REF WATCH [LIMIT]
            dml freeze FILE BRANCH EXPECTED_HEAD
            dml point FILE REF/WATCH/SUBJECT "question"
            dml reply FILE NOTE REF "answer"
            dml notes FILE [AFTER_NOTE]
            """);
        return 0;
    }
    if (args is ["create", var path, var src])
    {
        using var created = Workspace.Create(path, Definition.Load(src));
        Brief(created, "main");
        return 0;
    }
    if (args.Length < 2) throw Usage();
    bool write = args[0] is "append" or "fork" or "tune" or "freeze" or "point" or "reply";
    using var db = Workspace.Open(args[1], write);
    var a = args.Skip(2).ToArray();
    string arg = a.FirstOrDefault() ?? "main";
    switch (args[0])
    {
        case "append" when a.Length is 2 or 3 or 5:
        {
            if (a[1] == "-" && a.Length != 5)
                throw new InvalidDataException("Stdin needs EXPECTED_HEAD ROWS SHA256.");
            using var input = a[1] == "-" ? Console.In : new StreamReader(a[1], new UTF8Encoding(false, true));
            var receipt = db.Append(arg, input, a.Length > 2 ? N(a[2]) : null,
                a.Length == 5 ? N(a[3]) : null, a.Length == 5 ? a[4] : null);
            PrintReceipt(receipt);
            break;
        }
        case "brief" when a.Length <= 1: Brief(db, arg); break;
        case "resume" when a.Length <= 3:
        {
            long since = a.Length >= 2 ? N(a[1]) : 0;
            long after = a.Length == 3 ? N(a[2]) : 0;
            var (branch, rev) = db.Resolve(arg);
            string pin = $"{branch.Name}@{rev}";
            var page = db.Changes(pin, since, 4);
            Brief(db, pin);
            foreach (var hit in page.Take(3)) PrintFinding(pin, hit);
            if (page.Length > 3) Line("more", "changes", pin, since, 3, $"{page[2].Revision}:{page[2].Subject}:{page[2].Watch}");
            var notes = db.Notes(after, 4);
            foreach (var n in notes.Take(3)) PrintNote(n);
            if (notes.Length > 3) Line("more", "notes", notes[2].Number);
            break;
        }
        case "describe" when a.Length <= 1: Console.Write(db.GetBranch(arg).Definition.ToXml()); break;
        case "history" when a.Length == 0:
            Line("workspace", db.Id, "head", db.Head);
            foreach (var b in db.Branches())
                Line("branch", b.Name, b.Parent ?? "-", b.CreatedAt, b.FrozenAt?.ToString() ?? "live", b.Definition.Id);
            foreach (var r in db.Batches()) PrintReceipt(r);
            break;
        case "changes" when a.Length is >= 2 and <= 4:
        {
            int limit = a.Length >= 3 ? Count(a[2], 9999) : 10;
            var (branch, revision) = db.Resolve(arg);
            string pin = $"{branch.Name}@{revision}";
            Finding? cursor = null;
            if (a.Length == 4)
            {
                if (a[3].Split(':') is not [var rev, var subject, var rule]) throw Usage();
                cursor = new(subject, rule, 0, 0, N(rev));
            }
            var page = db.Changes(pin, N(a[1]), limit + 1, cursor);
            foreach (var hit in page.Take(limit)) PrintFinding(pin, hit);
            var last = page.Take(limit).LastOrDefault();
            Line("cut", pin, "next", page.Length <= limit ? "-" : $"{last!.Revision}:{last.Subject}:{last.Watch}");
            break;
        }
        case "wait" when a.Length is 3 or 4:
        {
            long after = N(a[1]);
            int seconds = Count(a[2], 86400);
            var timer = Stopwatch.StartNew();
            while (true)
            {
                var branch = db.GetBranch(arg);
                long rev = branch.FrozenAt ?? db.Head;
                string pin = $"{arg}@{rev}";
                var page = db.Changes(pin, after, 1, watch: a.ElementAtOrDefault(3));
                if (page.Length != 0) { PrintFinding(pin, page[0]); return 0; }
                if (branch.FrozenAt != null || timer.Elapsed.TotalSeconds >= seconds)
                {
                    Line("no-change-through", pin);
                    return 3;
                }
                Thread.Sleep(250);
            }
        }
        case "why" when a.Length == 1: Why(db, arg); break;
        case "trace" when a.Length is 3 or 4:
        {
            var (branch, rev) = db.Resolve(arg);
            var pin = $"{branch.Name}@{rev}";
            Line("trace", pin, a[1]);
            PrintRows(branch.Definition, db.Trace(pin, a[1], N(a[2]), a.Length == 4 ? Count(a[3]) : 32));
            break;
        }
        case "fork" when a.Length == 3:
        case "tune" when a.Length == 5:
        {
            var def = a.Length == 3 ? Definition.Load(a[2]) : Vary(db.GetBranch(arg).Definition, a[2], a[3], a[4]);
            var b = db.Fork(arg, a[1], def);
            Line("fork", $"{b.Name}@{b.CreatedAt}", "from", b.Parent, b.Definition.Id);
            break;
        }
        case "freeze" when a.Length == 2:
            Line("frozen", $"{arg}@{db.Freeze(arg, N(a[1]))}");
            break;
        case "compare" when a.Length is 3 or 4:
            Compare(db, arg, a[1], a[2], a.Length == 4 ? Count(a[3]) : 3);
            break;
        case "point" when a.Length == 2:
        {
            var (reference, watch, subject) = Address(arg);
            PrintNote(db.Point(reference, watch, subject, a[1]));
            break;
        }
        case "reply" when a.Length == 3:
        {
            var note = db.Notes(N(arg) - 1, 1).FirstOrDefault(n => n.Number == N(arg))
                ?? throw new InvalidDataException("Unknown note.");
            PrintNote(db.Point(a[1], note.Watch, note.Subject, a[2], note.Number));
            break;
        }
        case "notes" when a.Length <= 1:
            foreach (var n in db.Notes(a.Length == 1 ? N(arg) : 0)) PrintNote(n);
            break;
        default: throw Usage();
    }
    return 0;
}

static void Brief(Workspace db, string reference)
{
    var fleet = db.ReadFleet(reference);
    var b = db.GetBranch(fleet.Branch);
    Line("workspace", db.Id, fleet.Name, $"{fleet.Branch}@{fleet.Revision}", b.FrozenAt == null ? "live-branch" : "frozen");
    Line("observations", fleet.Rows, "subjects", fleet.Members.Count, "gaps", fleet.Members.Sum(m => m.Gaps),
        "partial-rows", fleet.Members.Sum(m => m.Unknown));
    for (int i = 0; i < fleet.Watches.Count; i++)
    {
        int count = 0, uncertain = 0;
        foreach (var m in fleet.Members)
            if (m.First[i].HasValue) count++;
            else if (m.Gaps > 0 || m.Unknown > 0) uncertain++;
        Line(fleet.Watches[i], "confirmed", count, "unconfirmed", fleet.Members.Count - count, "of-which-partial", uncertain);
    }
}

static Definition Vary(Definition def, string watch, string parameter, string value)
{
    var rules = def.Watches.ToArray();
    int index = Array.FindIndex(rules, w => w.Name == watch);
    if (index < 0) throw new InvalidDataException($"No watch '{watch}'.");
    Watch original = rules[index];
    rules[index] = parameter switch
    {
        "offset" => original with { Offset = double.Parse(value, NumberStyles.Float) },
        "factor" when original.Right != null => original with { Factor = double.Parse(value, NumberStyles.Float) },
        "consecutive" => original with { Consecutive = Count(value, 1_000_000) },
        _ => throw Usage()
    };
    return def with { Watches = rules };
}

static void Compare(Workspace db, string left, string right, string watch, int limit)
{
    var a = db.ReadFleet(left);
    var b = db.ReadFleet(right);
    if (a.Revision != b.Revision)
        throw new InvalidDataException("Compare policies over the same evidence. Pin both to the same revision.");
    int i = a.Watches.ToList().IndexOf(watch), j = b.Watches.ToList().IndexOf(watch);
    if (i < 0 || j < 0) throw new InvalidDataException($"Both branches must have watch '{watch}'.");
    string[] kinds = ["left-only", "right-only", "left-earlier", "right-earlier", "same", "neither"];
    var counts = new int[kinds.Length];
    Line("compare", $"{a.Branch}@{a.Revision}", $"{b.Branch}@{b.Revision}", watch);
    for (int n = 0; n < a.Members.Count; n++)
    {
        var m = a.Members[n];
        long? x = m.First[i], y = b.Members[n].First[j];
        int kind = x == y ? (x == null ? 5 : 4) : x == null ? 1 : y == null ? 0 : x < y ? 2 : 3;
        if (++counts[kind] <= limit && kind < 4)
            Line(kinds[kind], m.Subject, x?.ToString() ?? "-", y?.ToString() ?? "-");
    }
    for (int k = 0; k < kinds.Length; k++) Line("count", kinds[k], counts[k]);
}

static void Why(Workspace db, string address)
{
    var (reference, watch, subject) = Address(address);
    var evidence = db.Explain(reference, watch, subject);
    var rule = evidence.Rule;
    Line("evidence", $"{evidence.Pin}/{watch}/{subject}", db.Id, evidence.Program.Id);
    Line("watch", rule.Left, rule.Op, rule.Right ?? "-", "factor", rule.Factor, "offset", rule.Offset,
        "consecutive", rule.Consecutive);
    if (evidence.First is { } hit)
    {
        PrintFinding(evidence.Pin, hit);
        if (!evidence.HasPredecessor) Line("prior", "unobserved");
    }
    else Line("unconfirmed", "last", evidence.LastStep, "gaps", evidence.Gaps, "partial-rows", evidence.Unknown);
    PrintRows(evidence.Program, evidence.Rows);
    if (evidence.Truncated) Line("continue-at-step", evidence.Rows[^1].Step + 1);
}

static void PrintRows(Definition def, IEnumerable<Observation> rows)
{
    Line("step", "batch", string.Join('\t', def.Signals.Select(s => $"{s.Name}[{s.Unit}]")));
    foreach (var row in rows)
        Line(row.Step, row.Revision, string.Join('\t', row.Values.Select(v => v?.ToString("R") ?? "?")));
}

static void PrintReceipt(Receipt r) => Line("batch", r.Revision, r.Label, r.Rows, r.Digest);
static void PrintFinding(string pin, Finding f) =>
    Line("first", $"{pin}/{f.Watch}/{f.Subject}", "onset", f.Onset, "confirmed", f.Confirmed, "batch", f.Revision);
static void PrintNote(Note n) =>
    Line("note", n.Number, $"{n.Reference}/{n.Watch}/{n.Subject}", n.ReplyTo?.ToString() ?? "-", n.Text);
static void Line(params object?[] fields) => Console.WriteLine(string.Join('\t', fields));

static (string Reference, string Watch, string Subject) Address(string address) =>
    address.Split('/', 3) is [var pin, var watch, var subject] ? (pin, watch, subject) : throw Usage();
static long N(string value) => long.Parse(value, NumberStyles.None);
static int Count(string value, int max = 10000) => N(value) is long n && n >= 1 && n <= max ? (int)n : throw Usage();
static InvalidDataException Usage() => new("Invalid arguments. Run dml help for the command forms.");
