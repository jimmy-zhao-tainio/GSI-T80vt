using System.Text.Json;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class ViSearch
{
    internal static string Reference(object? value) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? s :
        throw new ArgumentException("Expected a search, family or occurrence reference.");

    internal static int Index(object? value) => value switch
    {
        int i when i >= 0 => i,
        long n when n is >= 0 and <= int.MaxValue => (int)n,
        _ => throw new ArgumentException("Expected a nonnegative integer.")
    };

    internal static object? Invoke(object?[] args, Func<SearchCall, string> search)
    {
        SearchCall call;
        switch (args)
        {
            case [string op] when op is "boundary-reading" or "boundary-cursor":
                call = new(op);
                break;
            case ["start", var minimum, var count, var parallel, .. var recipe]:
                if (minimum is not (int or long or float or double) || Convert.ToDouble(minimum) is not (>= 0 and <= 1))
                    throw new ArgumentException("Expected a minimum score from 0 to 1.");
                int size = Index(count);
                if (size == 0) throw new ArgumentException("Search count must be positive.");
                int workers = parallel is -1 or -1L ? Math.Min(Environment.ProcessorCount, 8) : Index(parallel);
                call = new("start", Count: size, Minimum: Convert.ToDouble(minimum),
                    Recipe: ViCorrelation.Read(recipe), Workers: workers);
                break;
            case [string op, var id, var offset, var count] when op is "page" or "members":
                call = new(op, Reference(id), Index(offset), Index(count));
                break;
            case [string op, var id] when op is "inspect" or "dismiss" or "undo" or "status" or "cancel" or "release":
                call = new(op, Reference(id));
                break;
            default: throw new ArgumentException("Invalid search call.");
        }

        using var result = JsonDocument.Parse(search(call));
        var root = result.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a search result object.");
        return call.Op == "start" ? Reference(root.GetProperty("ref").GetString()) : Value(root);
    }

    // Only the instrument's field names become keywords. Paths and excerpts
    // are strings, never passed to the reader even if they look like code.
    internal static object? Value(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var fields = new List<object?>();
                foreach (var field in value.EnumerateObject())
                {
                    fields.Add(Call("cl:intern", field.Name.ToUpperInvariant(), "KEYWORD"));
                    fields.Add(Value(field.Value));
                }
                return ToLispList(fields);
            case JsonValueKind.Array: return ToLispList(value.EnumerateArray().Select(Value));
            case JsonValueKind.String: return value.GetString();
            case JsonValueKind.Number:
                if (value.TryGetInt64(out long n)) return n;
                return value.GetDouble();
            case JsonValueKind.True: return true;
            default: return null;
        }
    }
}
