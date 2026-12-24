using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Device Console single-preset exports. ROOM only edits the two independent
// sub banks, never the active processor. A re-export is the readback.
internal sealed class RoomFlex
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private readonly XElement root;
    private readonly Dictionary<string, XElement> fields = new(StringComparer.Ordinal);
    private readonly string xml;
    private readonly bool bom;
    private readonly record struct PathInfo(int Main, int Sub, string High, int HzHigh, string Low, int HzLow);

    internal static void Install()
    {
        Register("%room-flex-info", a => a is [string path] ? new RoomFlex(path).Info()
            : throw new ArgumentException("Expected a Flex HT preset path."));
        Register("%room-flex-banks", a => a is [string path] ? new RoomFlex(path).Banks()
            : throw new ArgumentException("Expected a ROOM output preset path."));
        Register("%room-flex-copy", a => a is [string path, string destination]
            ? new RoomFlex(path).Copy(destination)
            : throw new ArgumentException("Expected a Flex HT source and destination."));
        Register("%room-flex-write", a => a is [string path, string destination, LispVector first, LispVector second]
            ? new RoomFlex(path).Write(destination, first, second)
            : throw new ArgumentException("Expected source, destination and two Flex HT filter banks."));
        Register("%room-flex-verify", a => a is [string path, string actual]
            ? new RoomFlex(path).Verify(new RoomFlex(actual))
            : throw new ArgumentException("Expected two Flex HT preset paths."));
        Register("%room-flex-identity", a => a is [string path]
            ? Convert.ToHexString(SHA256.HashData(Read(path)))
            : throw new ArgumentException("Expected a file path."));
    }

    private static byte[] Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 1 or > 4194304) throw new InvalidDataException("Expected a single Flex HT preset.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private RoomFlex(string path)
    {
        byte[] bytes = Read(path);
        bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        xml = Utf8.GetString(bytes.AsSpan(bom ? Encoding.UTF8.Preamble.Length : 0));
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        root = XElement.Load(reader, LoadOptions.SetLineInfo);
        if (root.Name != "setting" || (string?)root.Attribute("defn") != "2.0" ||
            (string?)root.Element("dspversion") != "115")
            throw new InvalidDataException("Expected a Flex HT preset (definition 2.0, DSP 115).");
        foreach (var e in root.Elements())
        {
            if (e.Name == "timestamp" || e.Name == "lastsaved") continue;
            var key = (string?)e.Attribute("name") ?? e.Name.ToString();
            if (!fields.TryAdd(key, e) || e.Elements().GroupBy(v => v.Name).Any(g => g.Count() > 1))
                throw new InvalidDataException($"Ambiguous Flex HT field {key}.");
        }
    }

    private XElement Field(string key, string kind, int? address = null)
    {
        if (!fields.TryGetValue(key, out var e) || e.Name != kind ||
            (address != null && (string?)e.Attribute("addr") != address.Value.ToString(Culture)))
            throw new InvalidDataException($"Missing or unexpected Flex HT field {key}.");
        return e;
    }

    private static string Text(XElement field, string name) =>
        (string?)field.Element(name) ?? throw new InvalidDataException($"Missing {name} in {field.Attribute("name")}.");

    private static double Number(string s) =>
        double.TryParse(s, NumberStyles.Float, Culture, out double v) && double.IsFinite(v)
            ? v : throw new InvalidDataException("Invalid Flex HT numeric value.");

    private static string Hex(double value) => BitConverter.SingleToUInt32Bits((float)value).ToString("x8", Culture);

    private int Status(string key, int addr)
    {
        var item = Field(key + "_status", "item", addr);
        if (!int.TryParse(Text(item, "dec"), out int v) || v is < 1 or > 3 ||
            !string.Equals(Text(item, "hex"), v.ToString("x8", Culture), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid status of {key}.");
        return v;
    }

    private double Gain(string key, int addr)
    {
        var item = Field(key, "item", addr);
        double value = Number(Text(item, "dec"));
        if (!string.Equals(Text(item, "hex"), Hex(value), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Gain mismatch in {key}.");
        return value;
    }

    private static bool Active(XElement filter) => Text(filter, "bypass") switch
    {
        "0" => true,
        "1" => false,
        _ => throw new InvalidDataException($"Invalid bypass flag in {filter.Attribute("name")}.")
    };

    // The bass management mixer is 1-based. The output mixer is 0-based.
    // The Flex's output processing records start at channel 9.
    private PathInfo[] Paths()
    {
        const string direct = "ROOM requires stereo, direct routing and one independent sub per main.";
        if (!fields.TryGetValue("link", out var link) || link.HasElements || link.HasAttributes || link.Value.Length != 0)
            throw new InvalidDataException("Unlink Flex HT channels first.");
        if (fields.Any(p => p.Key.StartsWith("BM_BPF_", StringComparison.Ordinal) && Active(p.Value)))
            throw new InvalidDataException("Use output crossovers with bass management bypassed.");
        for (int i = 1; i <= 8; i++)
            if (Status($"BM_DGain_{i}", 39 + i) != (i <= 2 ? 2 : 1)) throw new InvalidDataException(direct);
        for (int i = 1; i <= 9; i++)
            for (int j = 1; j <= 8; j++)
                if (Status($"BM_Mixer_{i}_{j}", 56 + 8 * (i - 1) + j - 1) != (i == j && i <= 2 ? 2 : 1))
                    throw new InvalidDataException(direct);

        var paths = new PathInfo[2];
        var used = new HashSet<int>();
        for (int i = 0; i < 8; i++)
        {
            int main = 0, sub = 0, high = 0, low = 0;
            string hp = "", lp = "";
            for (int j = 0; j < 8; j++)
            {
                int status = Status($"Out_Mixer_{i}_{j}", 592 + i * 8 + j);
                if (status == 1) continue;
                if (i > 1 || status != 2 || !used.Add(j)) throw new InvalidDataException(direct);
                int start = 824 + 104 * j;
                if (Status($"DGain_{9 + j}_0", start) != 2 || Status($"COMP_{9 + j}_0", start + 1) != 3)
                    throw new InvalidDataException($"Unmute output {j + 1} and bypass its compressor.");
                var lo = Field($"BPF_{9 + j}_1", "filter", start + 64);
                var hi = Field($"BPF_{9 + j}_5", "filter", start + 84);
                if (Active(hi) && !Active(lo) && main == 0)
                {
                    (hp, high) = Crossover(hi, true);
                    main = j + 1;
                }
                else if (Active(lo) && !Active(hi) && sub == 0)
                {
                    (lp, low) = Crossover(lo, false);
                    sub = j + 1;
                }
                else throw new InvalidDataException(direct);
            }
            if (i < 2)
            {
                if (main == 0 || sub == 0) throw new InvalidDataException(direct);
                paths[i] = new(main, sub, hp, high, lp, low);
            }
        }
        return paths;
    }

    private static (string Type, int Hz) Crossover(XElement e, bool high)
    {
        string type = Text(e, "type");
        if (!(high ? type is "BWHPF_4" or "LRHPF_4" : type is "BWLPF_4" or "LRLPF_4") ||
            !int.TryParse(Text(e, "freq"), out var hz) || hz < (high ? 80 : 20) || hz > 160)
            throw new InvalidDataException("Expected BW24 or LR24 output crossovers with main high-pass at 80 to 160 Hz.");

        // Check the actual stages too. The frequency label alone cannot
        // establish that the main is protected if the coefficient bank is flat.
        double w = 2 * Math.PI * hz / 48000, cos = Math.Cos(w);
        var coefficients = Text(e, "dec").Split(',').Select(Number).ToArray();
        if (coefficients.Length != 20 || !string.Equals(Text(e, "hex"), string.Join(",", coefficients.Select(Hex)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid Flex HT crossover coefficients.");
        for (int i = 0; i < 4; i++)
        {
            double b = (1 + (high ? cos : -cos)) / 2;
            double alpha = Math.Sin(w) * Math.Cos(type.StartsWith("LR", StringComparison.Ordinal) ? Math.PI / 4 : (2 * i + 1) * Math.PI / 8);
            double[] expected = i >= 2 ? [1, 0, 0, 0, 0]
                : [b, high ? -2 * b : 2 * b, b, 2 * cos, alpha - 1];
            for (int k = 0; k < expected.Length; k++)
                if (Math.Abs(expected[k] / (i >= 2 ? 1 : 1 + alpha) - coefficients[5 * i + k]) > 1e-10)
                    throw new InvalidDataException($"Check the {type} crossover coefficients.");
        }
        return (type, hz);
    }

    private LispVector Info()
    {
        LispString Label(int n) => new((string?)Field($"Output{n}", "label").Attribute("text") ?? $"Output {n}");
        DoubleFloat Trim(int n) => new(Gain($"DGain_{8 + n}_0", 826 + 104 * (n - 1)));
        return new LispVector(Paths().Select(p => (LispObject)new LispVector([
            Fixnum.Make(p.Main), Fixnum.Make(p.Sub), Label(p.Main), Label(p.Sub), Trim(p.Main), Trim(p.Sub),
            new LispString(p.High), Fixnum.Make(p.HzHigh), new LispString(p.Low), Fixnum.Make(p.HzLow)])).ToArray());
    }

    private sealed record Section(string Type, int Frequency, double GainDb, double Q)
    {
        internal static Section Create(string type, double hz, double gain, double q)
        {
            if (type is not ("PK" or "APF") || hz is < 20 or > 160 || hz != Math.Round(hz) ||
                gain is < -16 or > 6 || Math.Abs(gain - Math.Round(gain, 1)) > 1e-6 ||
                q is < .5 or > 50 || Math.Abs(q - Math.Round(q, 3)) > 2e-6 || (type == "APF" && gain != 0))
                throw new ArgumentException("Expected PK/APF, 20..160 Hz, -16..6 dB in tenths (0 for APF), Q 0.5..50.");
            return new(type, (int)hz, Math.Round(gain, 1), Math.Round(q, 3));
        }

        internal double[] Coefficients()
        {
            double w = 2 * Math.PI * Frequency / 48000, c = 2 * Math.Cos(w), alpha = Math.Sin(w) / (2 * Q);
            double a = Math.Pow(10, GainDb / 40);
            double d = 1 + alpha / a;
            return Type == "APF"
                ? [(1 - alpha) / d, -c / d, 1, c / d, (alpha - 1) / d]
                : [(1 + alpha * a) / d, -c / d, (1 - alpha * a) / d, c / d, (alpha / a - 1) / d];
        }
    }

    private static Section?[] Bank(LispVector bank)
    {
        if (bank.Rank != 1 || bank.Length > 10) throw new ArgumentException("Expected up to ten Flex HT sections.");
        var stages = new Section?[10];
        int peaks = 0;
        for (int i = 0; i < bank.Length; i++)
        {
            if (bank[i] is not LispVector { Rank: 1, Length: 4 } v || v[0] is not LispString { Value: "APF" or "PK" } kind)
                throw new ArgumentException("Expected a Flex HT vector of type, frequency, gain and Q.");
            int slot = kind.Value == "APF" ? 9 : peaks++;
            if (stages[slot] != null) throw new ArgumentException("Only one all-pass section per output.");
            stages[slot] = Section.Create(kind.Value, Numerics.Real(v[1]), Numerics.Real(v[2]), Numerics.Real(v[3]));
        }
        return stages;
    }

    private XElement Slot(int output, int index) =>
        Field($"PEQ_{output + 8}_{index + 1}", "filter", 838 + 104 * (output - 1) + 5 * index);

    private LispVector Banks()
    {
        LispObject ReadBank(PathInfo path)
        {
            var bank = new List<LispObject>();
            for (int i = 0; i < 10; i++)
            {
                var e = Slot(path.Sub, i);
                if (!Active(e)) continue;
                string kind = Text(e, "type");
                var s = Section.Create(kind, Number(Text(e, "freq")),
                    kind == "APF" ? 0 : Number(Text(e, "boost")), Number(Text(e, "q")));
                var c = s.Coefficients();
                if ((kind == "APF" && i != 9) ||
                    !string.Equals(Text(e, "hex"), string.Join(",", c.Select(Hex)), StringComparison.OrdinalIgnoreCase) ||
                    !SameNumbers(Text(e, "dec"), string.Join(",", c.Select(x => x.ToString("R", Culture)))))
                    throw new InvalidDataException($"Invalid ROOM filter on output {path.Sub}, slot {i + 1}.");
                bank.Add(new LispVector([new LispString(kind), Fixnum.Make(s.Frequency),
                    new DoubleFloat(s.GainDb), new DoubleFloat(s.Q)]));
            }
            return new LispVector(bank.ToArray());
        }
        return new LispVector(Paths().Select(ReadBank).ToArray());
    }

    private string Write(string destination, LispVector first, LispVector second)
    {
        var channels = Paths();
        // Locate just the affected numeric/text nodes in the original UTF-8
        // document. Re-serializing the whole tree would alter unrelated bytes.
        var starts = new List<int> { 0 };
        for (int i = 0; i < xml.Length; i++)
            if (xml[i] == '\n') starts.Add(i + 1);
        var edits = new List<(int Offset, int Size, string Value)>();
        void Set(XElement parent, string tag, string value)
        {
            var node = parent.Element(tag);
            if (node?.FirstNode is not XText text || text.NextNode != null || text is XCData)
                throw new InvalidDataException($"Invalid Flex HT filter field {tag}.");
            if (text.Value == value) return;
            var loc = (IXmlLineInfo)text;
            var offset = starts[loc.LineNumber - 1] + loc.LinePosition - 1;
            if (!xml.AsSpan(offset).StartsWith(text.Value, StringComparison.Ordinal))
                throw new InvalidDataException($"Unsupported Flex HT field encoding for {tag}.");
            edits.Add((offset, text.Value.Length, value));
        }
        void Apply(int output, Section?[] bank)
        {
            for (int i = 0; i < bank.Length; i++)
            {
                var field = Slot(output, i);
                Set(field, "bypass", bank[i] == null ? "1" : "0");
                if (bank[i] is not { } s) continue;
                var coefficients = s.Coefficients();
                Set(field, "type", s.Type);
                Set(field, "freq", s.Frequency.ToString(Culture));
                Set(field, "q", s.Q.ToString(Culture));
                // APF has no gain. Device Console stores -16 in the unused field.
                Set(field, "boost", s.Type == "APF" ? "-16" : s.GainDb.ToString(Culture));
                Set(field, "dec", string.Join(",", coefficients.Select(c => c.ToString("R", Culture))));
                Set(field, "hex", string.Join(",", coefficients.Select(Hex)));
            }
        }
        Apply(channels[0].Sub, Bank(first));
        Apply(channels[1].Sub, Bank(second));
        var result = new StringBuilder(xml);
        foreach (var (offset, size, value) in edits.OrderByDescending(x => x.Offset))
            result.Remove(offset, size).Insert(offset, value);
        return SaveOrMatch(destination, result.ToString());
    }

    private string Copy(string destination)
    {
        Info();
        return SaveOrMatch(destination, xml);
    }

    private string SaveOrMatch(string destination, string expected)
    {
        if (File.Exists(destination))
        {
            var saved = new RoomFlex(destination);
            if (saved.bom == bom && saved.xml == expected) return destination;
            throw new IOException("The saved Flex HT preset differs. Use a new measurement folder.");
        }
        return Save(destination, expected);
    }

    private string Save(string destination, string value)
    {
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (bom) file.Write(Encoding.UTF8.Preamble);
        file.Write(Utf8.GetBytes(value));
        return destination;
    }

    private static bool SameNumbers(string a, string b)
    {
        var x = a.Split(',');
        var y = b.Split(',');
        return x.Length == y.Length && x.Zip(y).All(item => Math.Abs(Number(item.First) - Number(item.Second)) <= 1e-13);
    }

    private int Verify(RoomFlex actual)
    {
        // Device Console can change the decimal spelling of the same value.
        // Parameter names, addresses, labels and DSP hex words are exact.
        static bool Equal(XElement a, XElement b)
        {
            if (a.Name != b.Name || !a.Attributes().OrderBy(x => x.Name.ToString()).Select(x => (x.Name, x.Value))
                .SequenceEqual(b.Attributes().OrderBy(x => x.Name.ToString()).Select(x => (x.Name, x.Value))))
                return false;
            if (a.HasElements || b.HasElements)
                return a.Elements().Count() == b.Elements().Count() &&
                    a.Elements().All(e => b.Element(e.Name) is { } match && Equal(e, match));
            if (a.Value == b.Value) return true;
            if (a.Name.LocalName is not ("dec" or "freq" or "boost" or "q")) return false;
            return SameNumbers(a.Value, b.Value);
        }
        if (!Equal(new XElement(root.Name, root.Attributes()), new XElement(actual.root.Name, actual.root.Attributes())))
            throw new InvalidDataException("Flex HT export version changed.");
        foreach (var (key, expected) in fields)
            if (!actual.fields.TryGetValue(key, out var found) || !Equal(expected, found))
                throw new InvalidDataException($"Flex HT readback mismatch at {key}.");
        if (fields.Count != actual.fields.Count) throw new InvalidDataException("Unexpected fields in Flex HT readback.");
        return fields.Count;
    }
}
