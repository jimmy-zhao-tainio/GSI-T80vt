using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class Inspections
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Replaying the view needs only the id. Transfer a capture into Lisp
    // on the first request for its fields, rows or columns.
    private sealed class Capture(string id)
    {
        internal readonly string Id = id;
        private InspectionData? data;

        internal InspectionData Fetch(Func<SearchCall, string>? query)
        {
            if (query == null) throw new IOException("Captures require a T80 window.");
            return data ??= JsonSerializer.Deserialize<InspectionData>(query(new("inspect-capture", Id)))
                ?? throw new IOException("Capture unavailable.");
        }
    }

    internal static void Install(Func<SearchCall, string>? query)
    {
        var yes = Call("cl:intern", "TRUE", "KEYWORD");
        var no = Call("cl:intern", "FALSE", "KEYWORD");

        InspectionData Resolve(object? source) => source switch
        {
            InspectionData data => data,
            Capture capture => capture.Fetch(query),
            _ => throw new ArgumentException("Expected a data-table or capture.")
        };

        // Decode tags directly. Nothing supplied by a pipeline goes through
        // the Lisp reader, including strings beginning with reader macros.
        object? Value(string? cell) => cell switch
        {
            null => null,
            "btrue" => yes,
            "bfalse" => no,
            ['s', ..] => cell[1..],
            ['n', ..] => Exact(decimal.Parse(cell.AsSpan(1), NumberStyles.Float, Culture)),
            _ => throw new InvalidDataException("Invalid capture cell.")
        };

        Register("%capture", a => a is [string { Length: > 0 and <= 128 } id] &&
            !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) ? new Capture(id) :
            throw new ArgumentException("Expected a capture id."));
        Register("%data-table", a => Table(a[0], a[1]));
        Register("%data-fields", a => ToLispList(Resolve(a[0]).Columns));
        Register("%data-rows", a => ToLispList(Resolve(a[0]).Rows.Select(row => ToLispList(row.Select(Value)))));
        Register("%data-column", a =>
        {
            var data = Resolve(a[0]);
            int index = Array.FindIndex(data.Columns, c => c.Equals(a[1] as string, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new ArgumentException("Unknown column.");
            return ToLispList(data.Rows.Select(row => Value(row[index])));
        });
        Register("%inspect-data", View);
    }

    private static Panel View(object?[] a)
    {
        static string? Field(object? value) => value switch
        {
            null or Nil => null,
            string { Length: > 0 } name => name,
            _ => throw new ArgumentException("Expected a field name.")
        };

        if (a[0] is not (InspectionData or Capture)) throw new ArgumentException("Expected a data-table or capture.");
        if (a[6] is not string filter) throw new ArgumentException("Expected a text filter.");
        int row = ViSearch.Index(a[8]), inside = ViSearch.Index(a[9]);
        if (row < 1) throw new ArgumentException("Row numbers start at one.");
        var plan = new InspectionPlan((a[0] as Capture)?.Id ?? "", a[0] as InspectionData,
            Field(a[1]), Field(a[2]), Field(a[3]), Field(a[4]), Convert.ToInt32(a[5]) == 1, filter,
            Convert.ToInt32(a[7]) == 1, row, inside, Convert.ToInt32(a[10]) == 1);
        return new Panel("inspection", Inspection: plan);
    }

    // Walk the original conses once, bounding improper and cyclic input too.
    private static IEnumerable<LispObject> Items(object? list, int limit)
    {
        while (list is Cons pair)
        {
            if (--limit < 0) throw new ArgumentException("Table exceeds its size or row width limit.");
            yield return pair.Car;
            list = pair.Cdr;
        }
        if (list is not (Nil or null)) throw new ArgumentException("Expected a proper list.");
    }

    private static InspectionData Table(object? fields, object? rows)
    {
        int remaining = 2 * 1024 * 1024;
        void Charge(int characters)
        {
            if ((remaining -= characters) < 0) throw new ArgumentException("Table exceeds its text limit.");
        }

        string[] columns = Items(fields, 128).Select(field =>
        {
            var name = Cell(field);
            if (name is not ['s', _, ..]) throw new ArgumentException("Expected a non-empty field name.");
            Charge(name.Length - 1);
            return name[1..];
        }).ToArray();
        if (columns.Length == 0 || columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
            throw new ArgumentException("Expected distinct field names.");

        var data = new List<string?[]>();
        foreach (var row in Items(rows, Math.Min(100_000, 2_000_000 / columns.Length)))
        {
            var cells = new string?[columns.Length];
            int i = 0;
            foreach (var item in Items(row, columns.Length))
            {
                string? cell = Cell(item);
                Charge(cell?.Length ?? 0);
                cells[i++] = cell;
            }
            if (i != columns.Length) throw new ArgumentException("Wrong number of fields in a row.");
            data.Add(cells);
        }
        return new(columns, data.ToArray());
    }

    private static string? Cell(LispObject value) => value switch
    {
        Nil => null,
        LispString text => "s" + text.Value,
        Symbol { HomePackage.Name: "KEYWORD", Name: "TRUE" } => "btrue",
        Symbol { HomePackage.Name: "KEYWORD", Name: "FALSE" } => "bfalse",
        Fixnum n => "n" + n.Value.ToString(Culture),
        Bignum n when n.Value.GetBitLength() <= 96 => "n" + ((decimal)n.Value).ToString(Culture),
        DoubleFloat n => Numeric(n.Value.ToString("R", Culture)),
        SingleFloat n => Numeric(n.Value.ToString("R", Culture)),
        Ratio r => Fraction(r),
        Cons { Car: Symbol { HomePackage.Name: "KEYWORD" } tag,
               Cdr: Cons { Car: LispString argument, Cdr: Nil } } => tag.Name switch
        {
            "NUMBER" => Numeric(argument.Value),
            "UTF8" when argument.Length <= 2_800_000 => "s" + Utf8.GetString(Convert.FromBase64String(argument.Value)),
            _ => throw new ArgumentException("Invalid table cell tag.")
        },
        _ => throw new ArgumentException("Expected text, decimal number, :true, :false or nil.")
    };

    // Preserve decimal values across DATA-ROWS -> DATA-TABLE. A finite
    // decimal is an exact rational in Lisp, including numbers beyond 2^53.
    private static Number Exact(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var coefficient = (BigInteger)(uint)bits[2] << 64 | (BigInteger)(uint)bits[1] << 32 | (uint)bits[0];
        return Ratio.Make(value < 0 ? -coefficient : coefficient, BigInteger.Pow(10, value.Scale));
    }

    private static string Fraction(Ratio ratio)
    {
        decimal value = (decimal)ratio.Numerator / (decimal)ratio.Denominator;
        if (Exact(value) is not Ratio r || r.Numerator != ratio.Numerator || r.Denominator != ratio.Denominator)
            throw new ArgumentException("Expected an exact decimal fraction.");
        return "n" + value.ToString(Culture);
    }

    private static string Numeric(string text)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (text.Length > 128 || text.Contains('\0') || !decimal.TryParse(text, style, Culture, out var value))
            throw new ArgumentException("Invalid decimal number.");

        // TryParse can round or underflow. Check that the coefficient fits
        // with every significant digit intact before retaining the literal.
        int e = text.AsSpan().IndexOfAny('e', 'E');
        string mantissa = e < 0 ? text : text[..e];
        string digits = mantissa.Replace(".", "").TrimStart('+', '-', '0');
        if (digits.Length == 0) return "n" + text;
        int dot = mantissa.IndexOf('.');
        int exponent = e < 0 ? 0 : int.Parse(text.AsSpan(e + 1), Culture);
        string coefficient = digits.TrimEnd('0');
        long scale = (dot < 0 ? 0L : mantissa.Length - dot - 1L) - exponent - (digits.Length - coefficient.Length);
        if (value == 0 || scale > 28 || !decimal.TryParse(coefficient, NumberStyles.None, Culture, out _))
            throw new ArgumentException("Number exceeds decimal precision.");
        return "n" + text;
    }
}
