using System.Text.Json;
using T80.Analysis;

namespace T80.Lisp;

// The native bridge takes flat scalar arguments. Neither source text nor
// source names go through the Lisp reader on the return trip.
internal static class Surveys
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

    internal static object? Invoke(object?[] args, bool batch, Action<string>? emit, ViInvocation? editor,
        CancellationToken token)
    {
        if (args is not [string op, string directory, var count, .. var rest]) throw Invalid();
        int limit = Positive(count);
        if (limit > 200) throw new ArgumentException("Expected 1 to 200 rows.");
        string Resolve(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.GetFullPath(path, batch ? Environment.CurrentDirectory : directory);
        }

        if (editor != null)
        {
            editor.History = null;
            editor.Coupling = null;
        }
        Report report;
        switch (rest)
        {
            case [string path, string selection, string revision] when op is "boundary" or "boundary-view":
                var frame = History.Boundary(Resolve(path), selection, revision, limit, editor != null, token);
                var reading = frame.Reading;
                if (editor != null)
                {
                    editor.Latest = null;
                    editor.History = frame;
                }
                token.ThrowIfCancellationRequested();
                if (emit != null) emit(JsonSerializer.Serialize(reading, Wire));
                if (op == "boundary-view")
                    return $"{reading.Rows.Length} consumers   {reading.Timeline.Length} commits   {reading.Revision}";
                return ViSearch.Value(JsonSerializer.SerializeToElement(reading, Wire));
            case [string x, string method, string y, string other, .. var steps] when op == "procedures":
                report = Procedures.Compare(Resolve(x), method, Resolve(y), other, Rules(steps), limit);
                break;
            case [string file, string method, .. var steps] when op == "failures":
                report = Procedures.Failures(Resolve(file), method, Rules(steps), limit);
                break;
            case [string path, var minimum, .. var concepts] when op == "duplicates":
                report = Consumers.Duplicates(Resolve(path), Positive(minimum), limit, Rules(concepts));
                break;
            case [string path, var minimum, var depth] when op is "fork" or "carry":
                report = Consumers.Flow(Resolve(path), op, Positive(minimum), Nonnegative(depth), limit, token);
                break;
            case [var length, .. var values] when op is "contracts" or "boundaries":
                int n = Positive(length);
                if (n > values.Length) throw Invalid();
                var scopes = values[..n].Select(Name).Select(Resolve).ToArray();
                report = op == "contracts"
                    ? Consumers.Contracts(scopes, values[n..].Select(Name).ToArray(), limit)
                    : Consumers.Boundaries(scopes, Rules(values[n..]), limit);
                break;
            case [string path, var commits, var support, .. var changed] when op == "changes":
                report = History.Changes(Resolve(path), changed.Select(Name).ToArray(),
                    Positive(commits), Positive(support), limit, token);
                break;
            case [string path, string anchor, string scope, string revision, var depth, var support,
                var offset, var family, var directories, .. var filters] when op == "coupling":
                int split = Nonnegative(directories);
                if (split > filters.Length) throw Invalid();
                var query = new CouplingQuery(anchor, scope, revision, Positive(depth), Positive(support),
                    limit, Nonnegative(offset), family != null, [.. filters[..split].Select(Name)],
                    [.. filters[split..].Select(Name)]);
                var data = History.Coupling(Resolve(path), query, token);
                if (editor != null) editor.Latest = null;
                var table = CouplingTable.Create(data, Wire, editor);
                token.ThrowIfCancellationRequested();
                emit?.Invoke(table.GetRawText());
                return ViSearch.Value(table);
            default: throw Invalid();
        }
        if (editor != null) editor.Latest = report;
        var result = JsonSerializer.SerializeToElement(report, Wire);
        emit?.Invoke(result.GetRawText());
        return ViSearch.Value(result);
    }

    private static ArgumentException Invalid() => new("Invalid observation arguments.");
    private static int Nonnegative(object? value) => value is 0 or 0L ? 0 : Positive(value);
    private static string Name(object? value) => value as string ?? throw new ArgumentException("Expected a string.");
    private static int Positive(object? value) => value switch
    {
        int i when i > 0 => i,
        long n when n is > 0 and <= int.MaxValue => (int)n,
        _ => throw new ArgumentException("Expected a positive integer.")
    };

    private static Rule[] Rules(object?[] terms)
    {
        if (terms.Length % 2 != 0) throw Invalid();
        var result = new Rule[terms.Length / 2];
        for (int i = 0; i < result.Length; i++)
            result[i] = new Rule(Name(terms[2 * i]), Name(terms[2 * i + 1]));
        return result;
    }
}
