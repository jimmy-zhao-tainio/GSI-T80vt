using System.Text.Json;
using T80.Analysis;

namespace T80.Lisp;

// The native bridge takes flat scalar arguments. Neither source text nor
// source names go through the Lisp reader on the return trip.
internal static class Surveys
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

    internal static object? Invoke(object?[] args, bool batch, Action<string>? emit, ViInvocation? editor)
    {
        if (args is not [string op, string directory, var count, .. var rest]) throw Invalid();
        int limit = Positive(count);
        if (limit > 200) throw new ArgumentException("Expected 1 to 200 rows.");
        string Resolve(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.GetFullPath(path, batch ? Environment.CurrentDirectory : directory);
        }

        Report report;
        switch (rest)
        {
            case [string x, string method, string y, string other, .. var steps] when op == "procedures":
                report = Procedures.Compare(Resolve(x), method, Resolve(y), other, Rules(steps), limit);
                break;
            case [string file, string method, .. var steps] when op == "failures":
                report = Procedures.Failures(Resolve(file), method, Rules(steps), limit);
                break;
            case [string path, var minimum, .. var concepts] when op == "duplicates":
                report = Consumers.Duplicates(Resolve(path), Positive(minimum), limit, Rules(concepts));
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
                    Positive(commits), Positive(support), limit);
                break;
            default: throw Invalid();
        }
        if (editor != null) editor.Latest = report;
        var result = JsonSerializer.SerializeToElement(report, Wire);
        emit?.Invoke(result.GetRawText());
        return ViSearch.Value(result);
    }

    private static ArgumentException Invalid() => new("Invalid observation arguments.");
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
