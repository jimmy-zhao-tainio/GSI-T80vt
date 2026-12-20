using Meta.Operations;
using Meta.Operations.Domain;

var timer = System.Diagnostics.Stopwatch.StartNew();
Console.WriteLine("family\tinput\tA\tB");
var schema = new GenericModel { Name = "Probe" };
var entity = new GenericEntity { Name = "Item" };
entity.Properties.Add(new GenericProperty { Name = "Title" });
schema.Entities.Add(entity);
var source = new InMemoryWorkspace(schema, new GenericInstance { ModelName = schema.Name });

foreach (string value in new[] {"", " ", " \u00e5 ", "\u00c5", "a\u030a"})
{
    Operation[] prefix = [Insert("a", "initial"), Insert("b", "second")];
    Compare("rename", value, [..prefix, new Operation.RenameRecord("Item","a","c"),
        new Operation.SetProperty("Item","c","Title",value)]);
    Compare("reuse", value, [..prefix, new Operation.DeleteRecord("Item","a"), Insert("a",value)]);
    Compare("entity", value, [..prefix, new Operation.RenameEntity("Item","Replacement"),
        new Operation.SetProperty("Replacement","a","Title",value)]);
}

Operation[] transient = [new Operation.InsertRecord("Item","a"), new Operation.SetProperty("Item","a","Title","complete")];
string immediate;
try { immediate = State(InMemoryOperations.Apply(source,transient)); }
catch(MetaOperationException ex) { immediate = $"rejected step {ex.OperationIndex+1}"; }
var deferred = State(InMemoryOperations.ApplyBatch(source,transient));
Console.WriteLine($"validation\tmissing required value then set\t{immediate}\t{deferred}");
if (source.Instance.RecordsByEntity.Values.Any(v => v.Count > 0)) throw new Exception("Source changed");
Console.Error.WriteLine($"16 cases in {timer.Elapsed.TotalMilliseconds:F1} ms");

void Compare(string label,string value,Operation[] steps)
{
    // One target keeps the indexes alive. Each separate Apply builds a new target.
    var fresh = source;
    foreach (var step in steps) fresh = InMemoryOperations.Apply(fresh,step);
    var shared = InMemoryOperations.Apply(source,steps);
    Console.WriteLine($"index\t{label} {Hex(value)}\t{State(fresh)}\t{State(shared)}");
}
static Operation Insert(string id, string value) =>
    new Operation.InsertRecord("Item",id,new Dictionary<string,string> {["Title"] = value});
static string Hex(string value) => "0x" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(value));
static string State(InMemoryWorkspace data)
{
    string name = data.Model.Entities.Single().Name;
    return name + " " + string.Join(",",data.Instance.RecordsByEntity[name].Select(r => r.Id+"="+Hex(r.Values["Title"]!)));
}
