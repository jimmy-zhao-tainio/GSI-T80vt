using System.Globalization;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Lisp supplies identities in every snapshot. Only the links are indexed,
// so the operator can reorder rows without changing node identity.
internal static class Networks
{
    private const int MaxNodes = 4096, MaxLinks = 32768;

    internal sealed class Budget
    {
        private int nodes, links;

        internal int Measure(NetworkScene scene)
        {
            if ((nodes += scene.Nodes.Length) > MaxNodes || (links += scene.Links.Length) > MaxLinks)
                throw new InvalidOperationException("Network frame limit exceeded.");
            int bytes = scene.Links.Length * (2 * sizeof(int) + sizeof(float));
            foreach (var node in scene.Nodes)
                bytes += sizeof(float) + sizeof(char) * (node.Id.Length + node.Label.Length + node.Group.Length);
            return bytes;
        }
    }

    internal static Panel Create(object? nodes, object? links, object? name, object? layout, object? curved)
    {
        string part = Text(name, "name", 128, required: true);
        if (layout is not string style || style is not ("force" or "fan" or "bundle" or "hops"))
            throw new ArgumentException("Expected network layout :force, :fan, :bundle or :hops.");
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var points = new List<NetworkNode>();
        foreach (var row in Rows(nodes, MaxNodes, "nodes"))
        {
            var node = Node(row);
            if (!index.TryAdd(node.Id, points.Count))
                throw new ArgumentException($"Duplicate network id '{node.Id}'.");
            points.Add(node);
        }

        int Endpoint(LispObject value)
        {
            string id = Id(value);
            return index.TryGetValue(id, out int i) ? i :
                throw new ArgumentException($"Unknown network id '{id}'.");
        }

        var edges = new List<NetworkLink>();
        foreach (var row in Rows(links, MaxLinks, "links"))
        {
            if (row is not Cons { Cdr: Cons tail } pair || tail.Cdr is not (Nil or Cons { Cdr: Nil }))
                throw new ArgumentException("Expected a network link (from-id to-id [weight]).");
            int from = Endpoint(pair.Car), to = Endpoint(tail.Car);
            if (from == to) throw new ArgumentException($"Network self-link at '{points[from].Id}'.");
            edges.Add(new(from, to, tail.Cdr is Cons third ? Weight(third.Car) : 1));
        }
        return new Panel("network", Name: part, Network: new(points.ToArray(), edges.ToArray(), style,
            curved switch
            {
                Symbol { HomePackage.Name: "KEYWORD", Name: "AUTO" } => null,
                null or Nil or false => false,
                _ => true
            }));
    }

    // Walk the original conses once. The limit also bounds circular lists.
    private static IEnumerable<LispObject> Rows(object? rows, int limit, string field)
    {
        int count = 0;
        while (rows is Cons cell)
        {
            if (++count > limit) throw new ArgumentException($"Network exceeds {limit} {field}.");
            yield return cell.Car;
            rows = cell.Cdr;
        }
        if (rows is not (null or Nil)) throw new ArgumentException($"Expected a list of network {field}.");
    }

    private static NetworkNode Node(LispObject row)
    {
        string? id = null, label = null, group = null;
        float? weight = null;
        // Each successful pass sets one of four distinct fields. A cycle
        // necessarily reaches the repeated-key error by the fifth pair.
        while (row is Cons { Car: Symbol { HomePackage.Name: "KEYWORD" } key, Cdr: Cons field })
        {
            switch (key.Name)
            {
                case "ID" when id == null: id = Id(field.Car); break;
                case "LABEL" when label == null: label = Text(ToClr(field.Car), "label", 256); break;
                case "GROUP" when group == null: group = Text(ToClr(field.Car), "group", 128); break;
                case "WEIGHT" when weight == null: weight = Weight(field.Car); break;
                default: throw new ArgumentException($"Unknown or repeated network property :{key.Name}.");
            }
            row = field.Cdr;
        }
        if (row is not Nil || id == null) throw new ArgumentException("Expected a network node plist with :id.");
        return new(id, label ?? id, group ?? "", weight ?? 1);
    }

    private static string Text(object? value, string field, int limit, bool required = false) =>
        value is string s && s.Length <= limit && (!required || s.Length > 0) && !s.Any(char.IsControl) ? s :
            throw new ArgumentException($"Invalid network {field}. Expected a string up to {limit} characters.");

    private static string Id(LispObject value)
    {
        // Decimal integer 7 and string "7" denote one node.
        if (value is Bignum big)
        {
            // 128 decimal digits fit in at most 426 bits.
            if (big.Value.GetBitLength() > 426) throw new ArgumentException("Network id too long.");
            return Text(big.Value.ToString(CultureInfo.InvariantCulture), "id", 128, required: true);
        }
        return ToClr(value) switch
        {
            int n => n.ToString(CultureInfo.InvariantCulture),
            long n => n.ToString(CultureInfo.InvariantCulture),
            string s => Text(s, "id", 128, required: true),
            _ => throw new ArgumentException("Expected an integer or string network id.")
        };
    }

    private static float Weight(LispObject value)
    {
        var number = ToClr(value);
        if (number is int or long or float or double)
        {
            float weight = Convert.ToSingle(number);
            if (weight is > 0 and <= 1_000_000) return weight;
        }
        throw new ArgumentException("Expected a positive network weight up to 1000000.");
    }
}
