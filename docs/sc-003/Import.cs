using MetaTransformScript;
using MetaTransformScript.Sql;
using System.Diagnostics;

// Eager and deferred versions yield the same immutable requests in the same order.
// The other service always imports into a separate model on this thread.
var watch = Stopwatch.StartNew();
Console.WriteLine("family\tinput\tA\tB");
int runs = 0;
foreach (int split in new[] {0, 1, 2})
foreach (string nested in new[] {"none","short","distinct","same","isolated"})
{
    int count = split == 0 ? 1 : 2;
    if (nested == "short" && split != 1) continue; // Only distinct between two requests.
    var eager = Run("eager", count, split, nested);
    var single = Run("sequential", count, split, nested);
    var lazy = Run("deferred", count, split, nested);
    var label = $"n={count} / after {split} / {nested}";
    Show("sequential",label,eager,single);
    Show("deferred",label,eager,lazy);
}
var bad = new SqlCodeImportRequest("CREATE VIEW dbo.bad AS SELECT 1 + FROM dbo.v1;");
var first = Outer(1);
var retry = Outer(2);
var expected = MetaTransformScriptModel.CreateEmpty();
var recovered = MetaTransformScriptModel.CreateEmpty();
var service = new MetaTransformScriptSqlService();
service.ImportSqlCodeBatch(expected,[first]);
try
{
    service.ImportSqlCodeBatch(recovered,[first,bad]);
    throw new Exception("Invalid second item was accepted");
}
catch (MetaTransformScriptSqlImportException e) { Console.Error.WriteLine("Expected rejection: " + e.GetType().Name); }
CheckRecovery("after rejection");
service.ImportSqlCodeBatch(expected,[retry]);
service.ImportSqlCodeBatch(recovered,[retry]);
CheckRecovery("after retry");
Console.Error.WriteLine($"{runs} import scenarios plus rollback and retry in {watch.Elapsed.TotalMilliseconds:F1} ms");

void CheckRecovery(string name)
{
    var a = service.ExportModuleDefinitions(expected);
    var b = service.ExportModuleDefinitions(recovered);
    if (!a.SequenceEqual(b)) throw new Exception("Different exported modules after recovery");
    Console.WriteLine($"recovery\t{name}\t{Names(a)}\t{Names(b)}");
}

static SqlCodeImportRequest Outer(int i) => new($"CREATE VIEW dbo.v{i} AS SELECT {i} AS Val;");
static string Names(IEnumerable<MetaTransformScriptSqlModuleDefinition> modules)
    => string.Join(",",modules.Select(m => m.SchemaName + "." + m.ObjectName));

Reading Run(string route, int count, int split, string nested)
{
    runs++;
    var outer = MetaTransformScriptModel.CreateEmpty();
    var inner = MetaTransformScriptModel.CreateEmpty();
    var importer = new MetaTransformScriptSqlService();
    void Interleave()
    {
        if (nested == "none") return;
        var other = new MetaTransformScriptSqlService();
        var decoys = Enumerable.Range(1, nested == "short" ? 1 : count)
            .Select(i => new SqlCodeImportRequest($"CREATE VIEW dbo.{(nested == "same" ? 'v' : 'd')}{i} AS SELECT 9{i} AS Val;")).ToArray();
        void ImportOther() => other.ImportSqlCodeBatch(inner,decoys);
        if (nested == "isolated") Task.Run(ImportOther).GetAwaiter().GetResult();
        else ImportOther();
    }
    IEnumerable<SqlCodeImportRequest> Items()
    {
        for (int i=0; i<=count; i++)
        {
            if (i == split) Interleave();
            if (i < count) yield return Outer(i+1);
        }
    }

    string status = "ok";
    try
    {
        if (route == "sequential")
        {
            foreach (var item in Items()) importer.ImportSqlCode(outer,item.SqlCode,null);
        }
        else if (route == "eager") importer.ImportSqlCodeBatch(outer,Items().ToArray());
        else importer.ImportSqlCodeBatch(outer,Items());
    }
    catch (InvalidOperationException e)
    {
        status = e.GetType().Name + " " + e.Message;
    }
    var exported = importer.ExportModuleDefinitions(outer);
    var links = outer.TransformScriptObjectIdentifierLinkList;
    string owners = string.Join(",",links.Select(l =>
        outer.IdentifierList.Any(i => ReferenceEquals(l.Identifier,i)) ? "local" :
        inner.IdentifierList.Any(i => ReferenceEquals(l.Identifier,i)) ? "foreign" : "unknown"));
    string ids = string.Join(",",links.Select(l => l.Identifier.Id));
    // A data-dependence test independent of textual comparison or equality overrides.
    foreach (var link in inner.TransformScriptObjectIdentifierLinkList)
        link.Identifier.Value = "renamed_" + link.Identifier.Value;
    var later = importer.ExportModuleDefinitions(outer);
    return new(status,exported.ToArray(),owners,ids,later.ToArray());
}

static void Show(string family, string input, Reading a, Reading b)
{
    if (family == "deferred" && input is "n=1 / after 0 / distinct" or "n=1 / after 0 / same")
    {
        static string Sql(MetaTransformScriptSqlModuleDefinition[] modules) => modules.Single().DefinitionSql
            .Replace("\r","\\r").Replace("\n","\\n");
        Console.Error.WriteLine($"{input}  eager {Sql(a.Modules)}  lazy {Sql(b.Modules)}  later {Sql(b.After)}");
    }
    // Compare complete public module records as well as the compact readings below.
    bool sameModules = a.Modules.SequenceEqual(b.Modules);
    bool sameAfter = a.After.SequenceEqual(b.After);
    Console.WriteLine($"{family}\t{input}\t{Display(a)}\t{Display(b)}");
    if (sameModules != (Names(a.Modules) == Names(b.Modules)) || sameAfter != (Names(a.After) == Names(b.After)))
        throw new Exception("Name summary hides an additional module discrepancy");
    if (family == "sequential" && (!sameModules || !sameAfter || Display(a)!=Display(b)))
        throw new Exception("Sequential control disagrees");
    static string Display(Reading r) =>
        $"{r.Status} {Names(r.Modules)} {r.Owners} {r.Ids} -> {Names(r.After)}";
}

record Reading(string Status, MetaTransformScriptSqlModuleDefinition[] Modules, string Owners,
               string Ids, MetaTransformScriptSqlModuleDefinition[] After);
