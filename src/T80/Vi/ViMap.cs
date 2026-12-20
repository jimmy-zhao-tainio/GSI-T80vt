using System.Text.RegularExpressions;
using T80.Lisp;

namespace T80.Vi;

// The cold editor reads only our embedded literal declarations. User code is
// always read and evaluated by Lisp, which sends map changes with its reply.
internal sealed class ViMap
{
    private static readonly ViBinding[] Defaults = ReadDefaults().ToArray();
    private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> commands = new(StringComparer.Ordinal);
    private readonly HashSet<string> prefixes = new(StringComparer.Ordinal);

    internal ViMap() => Reset();

    internal string? Key(string sequence) => keys.GetValueOrDefault(sequence);
    internal bool Prefix(string sequence) => prefixes.Contains(sequence);
    internal IReadOnlyDictionary<string, string> Commands => commands;
    internal string? Command(string name) => commands.GetValueOrDefault(name);
    internal string RuntimeCommands => string.Join(", ", commands
        .Where(pair => pair.Value.StartsWith("lisp:interactive:", StringComparison.Ordinal))
        .Select(pair => pair.Key).Order(StringComparer.Ordinal));

    internal string Describe()
    {
        static string Bindings(Dictionary<string, string> map) =>
            string.Join("\n", map.GroupBy(p => p.Value).Select(g =>
                $"{string.Join(", ", g.Select(p => p.Key))} => {g.Key}"));
        return "Ex commands\n" + Bindings(commands) + "\nKeys\n" + Bindings(keys);
    }

    internal void Reset()
    {
        keys.Clear();
        commands.Clear();
        Update(Defaults);
    }

    internal void Apply(Reply reply)
    {
        if (reply.Vi is { Length: > 0 } changes) Update(changes);
    }

    internal static Request Transform(string action, string source) =>
        new("vi", source, Key: action);

    private void Update(ViBinding[] changes)
    {
        foreach (var binding in changes)
        {
            var map = binding.Command ? commands : keys;
            if (binding.Action == null) map.Remove(binding.Key);
            else map[binding.Key] = binding.Action;
        }
        prefixes.Clear();
        foreach (var key in keys.Keys)
            for (int end = 1; end < key.Length; end++)
                prefixes.Add(key[..end]);
    }

    private static IEnumerable<ViBinding> ReadDefaults()
    {
        using var stream = typeof(ViMap).Assembly.GetManifestResourceStream("Vi.lisp")!;
        using var reader = new StreamReader(stream);
        var literal = new Regex("""^\(vi-(bind|command)\s+"((?:\\.|[^"\\])+)"\s+"([a-zA-Z-]+)"\)$""");
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            var match = literal.Match(line);
            if (!match.Success) throw new InvalidDataException($"Invalid binding in Vi.lisp: {line}");
            string key = Regex.Replace(match.Groups[2].Value, @"\\(.)", "$1");
            yield return new ViBinding(match.Groups[1].Value == "command", key, match.Groups[3].Value);
        }
    }
}
