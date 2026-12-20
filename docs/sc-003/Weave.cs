using Meta.Operations.Domain;
using MetaWeave;
using MetaWeaveScript.Execution;
using MetaWeaveScript.Sql;

// Execute the same bounded input domain through the public services. No storage provider or SQL Server.
var engine = new MetaWeaveScriptExecutionService();
var parser = new MetaWeaveScriptSqlService();
var source = Empty("SourceModel", "Source");
var watch = System.Diagnostics.Stopwatch.StartNew();
int runs = 0;
string[] domain = ["NULL", "0", "1", "'1'", "'a'", "'A'", "''"];
Console.WriteLine("family\tinput\tA\tB");
foreach (string family in new[] {"inner","left","reversed","parenthesis","exists","control"})
foreach (var x in domain)
foreach (var y in domain)
{
    string eq = family == "reversed" ? "b.Id = a.Id" : "a.Id = b.Id";
    string second = family == "parenthesis" ? "(" + eq + ")" : eq + " AND 1 = 1";
    var a = $"(VALUES ({x})) AS a(Id)";
    var b = $"(VALUES ({y})) AS b(Id)";
    string Query(string test) => family == "exists"
        ? $"SELECT a.Id AS L FROM {a} WHERE EXISTS (SELECT 1 AS K FROM {b} WHERE {test});"
        : $"SELECT a.Id AS L, b.Id AS R FROM {a} {(family=="left"?"LEFT":"INNER")} JOIN {b} ON {test};";
    Pair(family, $"{x} / {y}", Query(eq), Query(family=="control" ? eq : second));
}
foreach (var (name, a, b) in new[] {
    ("duplicate", "(1),(1)", "(1),(1)"),
    ("order", "('A'),('a')", "('a'),('A')"),
    ("empty right", "(1)", "('1')"),
    ("mixed right", "(1)", "(1),('1')"),
    ("mixed left", "('1'),(1)", "(1)"),
    ("different text", "(1)", "('xyz')"),
    ("null mix", "(1),(NULL)", "(NULL),(1)"),
    ("only null", "(NULL)", "(1),('1')")
})
{
    string right = name == "empty right" ? $"(SELECT v.Id AS Id FROM (VALUES {b}) AS v(Id) WHERE 1 = 0) AS b" : $"(VALUES {b}) AS b(Id)";
    string sql = $"SELECT a.Id AS L, b.Id AS R FROM (VALUES {a}) AS a(Id) JOIN {right} ON a.Id = b.Id";
    Pair("sets", name, sql + ";", sql + " AND 1 = 1;");
}
foreach (string right in new[] {"'1'", "0", "1", "NULL"})
{
    string sql = $"SELECT a.Id AS Id FROM (VALUES (1)) AS a(Id) JOIN (VALUES ({right})) AS b(Id) ON a.Id = b.Id";
    string reference = Pair("direction", "1 / " + right, sql + ";", sql + " AND 1 = 1;");
    string grouped = RunDirection(sql.Replace("ON a.Id = b.Id", "ON (a.Id = b.Id)") + ";");
    Console.Error.WriteLine($"parenthesized requirement 1 / {right}  {grouped}");
    if (grouped != reference) throw new Exception("Grouped and conjunctive requirements diverged");
}
Console.Error.WriteLine($"{runs} paired service calls plus 4 grouped requirements in {watch.Elapsed.TotalMilliseconds:F1} ms");
#if TRACE_JOINS
Console.Error.WriteLine($"gate entries {Gate.Entries}, accepted {Gate.Accepted}, disabled {Gate.Disabled}");
#endif

string Pair(string family, string input, string first, string second)
{
    string Probe(string sql)
    {
        runs++;
        if (family == "direction") return RunDirection(sql);
        var result = engine.ExecuteQuery(parser.ImportFromSqlCode(sql), source);
        if (!result.IsSuccess) return "issue " + string.Join(",", result.Issues.Select(i => i.Code));
        var output = result.Output!;
        string Cell(MetaWeaveScriptValue v) => v.Kind switch
        {
            MetaWeaveScriptValueKind.Null => "N",
            MetaWeaveScriptValueKind.Integer => "I" + v.ToInvariantString(),
            MetaWeaveScriptValueKind.String => "S'" + v.StringValue!.Replace("'","''") + "'",
            _ => throw new InvalidOperationException()
        };
        return "ok " + string.Join(",",output.Columns.Select(c => c.Name)) + " [" +
            string.Join(";",output.Rows.Select(row => string.Join(",",row.Values.Select(Cell)))) + "]";
    }
    var a = Probe(first);
    var b = Probe(second);
    Console.WriteLine($"{family}\t{input}\t{a}\t{b}");
    return b;
}

string RunDirection(string sql)
{
    var model = MetaWeaveModel.CreateEmpty();
    var transform = parser.ImportIntoModel(model,"SELECT 'proof' AS Id FROM (VALUES (1)) AS t(k);");
    var check = parser.ImportIntoModel(model, sql);
    var direction = new MetaWeaveScriptDirection("test",[new("source", source.Model.Name)],"TargetModel",[],model,
        [new("emit","Target",transform)],[new("check","Violation","found",check)],[]);
    var target = Empty("TargetModel","Target");
    var progress = new List<string>();
    var result = engine.ExecuteDirection(direction,source,target,
        p => { if(p.CompletedTaskKind != null) progress.Add(p.CompletedTaskKind.ToString()!); });
    if (target.Instance.RecordsByEntity.Values.Any(rows => rows.Count > 0))
        throw new Exception("Template mutated");
    var state = result.OutputWorkspace == null ? "no workspace" :
        "Target=" + string.Join(",",result.OutputWorkspace.Instance.RecordsByEntity["Target"].Select(r=>r.Id));
    return (result.IsSuccess ? "ok" : "issue " + string.Join(",",result.Issues.Select(i => i.Code))) +
        " " + state + " [" + string.Join(",",progress) + "]";
}

static InMemoryWorkspace Empty(string name, string entity)
{
    var model = new GenericModel {Name=name};
    model.Entities.Add(new GenericEntity {Name=entity});
    return new InMemoryWorkspace(model, new GenericInstance {ModelName=name});
}
#if TRACE_JOINS
internal static class Gate
{
    internal static int Entries, Accepted;
    internal static readonly bool Disabled = Environment.GetCommandLineArgs().Contains("--disable");
    internal static bool Allow() { Entries++; return !Disabled; }
}
#endif
