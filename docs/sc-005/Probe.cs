using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MetaTransformScript;
using MetaTransformScript.Sql;

// Same one-item input for every run. Only the time of the second call varies.
var item = new SqlCodeImportRequest("CREATE VIEW dbo.v1 AS SELECT 1 AS Val;");
var reference = MetaTransformScriptModel.CreateEmpty();
var service = new MetaTransformScriptSqlService();
service.ImportSqlCodeBatch(reference, [item]);
var expected = service.ExportModuleDefinitions(reference).ToArray();
if (expected.Length != 1 || expected[0].ObjectName != "v1") throw new Exception("Invalid baseline");

Console.WriteLine("phase\taction\touter\tscripts\temptyCalls\tmessage");
foreach (string phase in new[] { "before", "enumerator", "first", "current", "last", "dispose", "after" })
foreach (string action in new[] { "construct", "empty", "isolated" })
{
    var model = MetaTransformScriptModel.CreateEmpty();
    var outer = new MetaTransformScriptSqlService();
    var other = MetaTransformScriptModel.CreateEmpty();
    int hits = 0, calls = 0;
    bool inside = false;

    void Visit(string at)
    {
        if (phase != at) return;
        if (++hits != 1) throw new Exception("Repeated hook " + at);
        inside = true;
        var inner = new MetaTransformScriptSqlService();
        void Empty()
        {
            inner.ImportSqlCodeBatch(other, Array.Empty<SqlCodeImportRequest>());
            calls++;
        }
        if (action == "empty") Empty();
        if (action == "isolated") Task.Run(Empty).GetAwaiter().GetResult();
        inside = false;
    }

    Visit("before");
    string? message = null;
    try { outer.ImportSqlCodeBatch(model, new One(item, Visit)); }
    catch (InvalidOperationException e) when (!inside) { message = e.Message; }
    Visit("after");
    if (hits != 1 || calls != (action == "construct" ? 0 : 1)) throw new Exception("Invalid schedule");
    // The exporter rejects an empty model. Record the row count after rollback.
    MetaTransformScriptSqlModuleDefinition[] modules = model.TransformScriptList.Count == 0 ? [] : outer.ExportModuleDefinitions(model).ToArray();
    if (other.TransformScriptList.Count != 0 || other.IdentifierList.Count != 0)
        throw new Exception("Nonempty second model");
    string outcome = message != null ? "exception" : expected.SequenceEqual(modules) ? "same" : "different";
    Console.WriteLine($"{phase}\t{action}\t{outcome}\t{model.TransformScriptList.Count}\t{calls}\t{message ?? "-"}");
}

sealed class One(SqlCodeImportRequest item, Action<string> visit) :
    IEnumerable<SqlCodeImportRequest>, IEnumerator<SqlCodeImportRequest>
{
    int step;
    public IEnumerator<SqlCodeImportRequest> GetEnumerator() { visit("enumerator"); return this; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool MoveNext() { visit(step == 0 ? "first" : "last"); return ++step == 1; }
    public SqlCodeImportRequest Current { get { visit("current"); return item; } }
    object IEnumerator.Current => Current;
    public void Dispose() => visit("dispose");
    public void Reset() => throw new NotSupportedException();
}
