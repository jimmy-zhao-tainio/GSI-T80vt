using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace T80.Dml;

public sealed record Signal(string Name, string Unit);

public sealed record Watch(string Name, string Left, string Op, string? Right,
    double Factor, double Offset, int Consecutive)
{
    public bool Test(double left, double right)
    {
        double threshold = Right is null ? Offset : Factor * right + Offset;
        if (!double.IsFinite(left) || !double.IsFinite(right) || !double.IsFinite(threshold))
            throw new InvalidDataException($"Watch '{Name}' encountered a non-finite value or arithmetic overflow.");
        return Op switch
        {
            "gt" => left > threshold,
            "ge" => left >= threshold,
            "lt" => left < threshold,
            "le" => left <= threshold,
            "eq" => left == threshold,
            "ne" => left != threshold,
            _ => throw new InvalidDataException($"Watch '{Name}' has unknown operator '{Op}'.")
        };
    }
}

public sealed record Definition(string Name, IReadOnlyList<Signal> Signals, IReadOnlyList<Watch> Watches)
{
    private const int MaxBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public string Id => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(ToXml())));

    public static Definition Load(string path)
    {
        using var file = File.OpenRead(path);
        var bytes = new byte[MaxBytes + 1];
        int length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaxBytes) throw new InvalidDataException("DML exceeds 64 KiB.");
        try { return Parse(Utf8.GetString(bytes, 0, length)); }
        catch (DecoderFallbackException e) { throw new InvalidDataException("DML must be UTF-8.", e); }
    }

    public static Definition Parse(string xml)
    {
        if (xml is null || xml.Length > MaxBytes || Encoding.UTF8.GetByteCount(xml) > MaxBytes)
            throw new InvalidDataException("Expected a UTF-8 DML document of at most 64 KiB.");

        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.StartsWith('\uFEFF') ? xml[1..] : xml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    IgnoreComments = true, IgnoreWhitespace = true });
            doc = XDocument.Load(reader);
        }
        catch (XmlException e) { throw new InvalidDataException($"Malformed DML: {e.Message}", e); }

        if (doc.Declaration?.Encoding is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("DML must be UTF-8.");
        if (doc.Root is not { } root || root.Name != "dml" || doc.Nodes().Any(n => n != root))
            throw new InvalidDataException("Expected a single <dml> root.");
        Attributes(root, "version", "name");
        if (Required(root, "version") != "1") throw new InvalidDataException("Expected DML version 1.");

        var signals = new List<Signal>();
        var watches = new List<Watch>();
        foreach (var node in root.Nodes())
        {
            if (node is not XElement item || item.FirstNode != null)
                throw new InvalidDataException("Expected empty <signal> and <watch> elements.");
            if (item.Name == "signal")
            {
                if (watches.Count != 0) throw new InvalidDataException("All signals must precede watches.");
                Attributes(item, "name", "unit");
                signals.Add(new Signal(Required(item, "name"), Required(item, "unit")));
            }
            else if (item.Name == "watch")
            {
                Attributes(item, "name", "left", "op", "right", "factor", "offset", "consecutive");
                string? right = (string?)item.Attribute("right");
                if (right == null && (item.Attribute("offset") == null || item.Attribute("factor") != null))
                    throw new InvalidDataException("A watch without 'right' requires 'offset' and forbids 'factor'.");
                if (!int.TryParse((string?)item.Attribute("consecutive") ?? "1", NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int consecutive))
                    throw new InvalidDataException("Expected an integer for 'consecutive'.");
                watches.Add(new Watch(Required(item, "name"), Required(item, "left"), Required(item, "op"),
                    right, Number(item, "factor", 1), Number(item, "offset", 0), consecutive));
            }
            else throw new InvalidDataException($"Unknown DML element <{item.Name}>.");
        }

        var definition = new Definition(Required(root, "name"), signals.AsReadOnly(), watches.AsReadOnly());
        definition.Validate();
        return definition;
    }

    private static void Attributes(XElement element, params string[] allowed)
    {
        foreach (var attribute in element.Attributes())
            if (!allowed.Contains(attribute.Name.ToString()))
                throw new InvalidDataException($"Unknown attribute '{attribute.Name}' on <{element.Name}>.");
    }

    private static string Required(XElement item, string key) =>
        (string?)item.Attribute(key) ?? throw new InvalidDataException($"Missing '{key}' on <{item.Name}>.");

    private static double Number(XElement item, string key, double fallback)
    {
        if (item.Attribute(key) is not { } attribute) return fallback;
        if (!double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new InvalidDataException($"Expected a number for '{key}'.");
        return value;
    }

    public void Validate()
    {
        static void Identifier(string name)
        {
            if (name is not { Length: >= 1 and <= 48 } || !char.IsAsciiLetter(name[0]) ||
                name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                throw new InvalidDataException($"Invalid DML identifier '{name}'.");
        }

        Identifier(Name);
        if (Signals is not { Count: >= 1 and <= 16 } || Watches is not { Count: >= 1 and <= 16 })
            throw new InvalidDataException("Expected 1 to 16 signals and 1 to 16 watches.");
        var units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var signal in Signals)
        {
            if (signal == null) throw new InvalidDataException("Missing signal.");
            Identifier(signal.Name);
            if (signal.Unit is not { Length: >= 1 and <= 24 } || signal.Unit.Any(c => c < '!' || c > '~'))
                throw new InvalidDataException($"Invalid unit for signal '{signal.Name}'.");
            if (!units.TryAdd(signal.Name, signal.Unit))
                throw new InvalidDataException($"Duplicate signal '{signal.Name}'.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var watch in Watches)
        {
            if (watch == null) throw new InvalidDataException("Missing watch.");
            Identifier(watch.Name);
            if (!names.Add(watch.Name)) throw new InvalidDataException($"Duplicate watch '{watch.Name}'.");
            Identifier(watch.Left);
            if (!units.TryGetValue(watch.Left, out var unit))
                throw new InvalidDataException($"Unknown signal '{watch.Left}'.");
            if (watch.Right is { } right)
            {
                Identifier(right);
                if (!units.TryGetValue(right, out var other)) throw new InvalidDataException($"Unknown signal '{right}'.");
                if (unit != other) throw new InvalidDataException($"Watch '{watch.Name}' compares different units.");
            }
            else if (watch.Factor != 1) throw new InvalidDataException($"Watch '{watch.Name}' needs 'right' for 'factor'.");
            if (watch.Consecutive is < 1 or > 1_000_000)
                throw new InvalidDataException($"Watch '{watch.Name}' needs 'consecutive' in 1..1000000.");
            if (!double.IsFinite(watch.Factor) || !double.IsFinite(watch.Offset))
                throw new InvalidDataException($"Watch '{watch.Name}' needs finite 'factor' and 'offset'.");
            if (watch.Op is not ("gt" or "ge" or "lt" or "le" or "eq" or "ne"))
                throw new InvalidDataException($"Watch '{watch.Name}' has unknown operator '{watch.Op}'.");
        }
    }

    public string ToXml()
    {
        Validate();
        var root = new XElement("dml", new XAttribute("version", "1"), new XAttribute("name", Name));
        foreach (var s in Signals)
            root.Add(new XElement("signal", new XAttribute("name", s.Name), new XAttribute("unit", s.Unit)));
        foreach (var w in Watches)
            root.Add(new XElement("watch", new XAttribute("name", w.Name), new XAttribute("left", w.Left),
                new XAttribute("op", w.Op), w.Right is null ? null : new XAttribute("right", w.Right),
                w.Factor == 1 ? null : new XAttribute("factor", w.Factor), new XAttribute("offset", w.Offset),
                w.Consecutive == 1 ? null : new XAttribute("consecutive", w.Consecutive)));
        return root.ToString().ReplaceLineEndings("\n") + "\n";
    }
}
