using System.Globalization;
using System.Text;

namespace T80.Lisp;

internal sealed partial class LispSession
{
    // Do not copy every incoming pipeline to the Lisp worker. A capture
    // stays available while a result refers to it, and while it is recent.
    private readonly Dictionary<string, WeakReference<InspectionData>> captures = [];
    private readonly Queue<InspectionData> recent = [];

    internal Result Inspect(InspectionData data)
    {
        var panel = new Panel("inspection", Inspection: new("", data));
        return new Result(this, Generation, new Reply(View: panel), "");
    }

    private InspectionData Capture(string id) =>
        captures.TryGetValue(id, out var weak) && weak.TryGetTarget(out var table) ? table :
            throw new InvalidDataException("Capture unavailable in this window");

    internal Inspection OpenInspection(InspectionPlan plan)
    {
        if (plan.Data == null) return new Inspection(Capture(plan.Capture), plan);
        string id = Guid.NewGuid().ToString("N")[..12];
        foreach (var old in captures.Keys.Where(k => !captures[k].TryGetTarget(out _)).ToArray()) captures.Remove(old);
        captures.Add(id, new(plan.Data));
        recent.Enqueue(plan.Data);
        if (recent.Count > 4) recent.Dequeue();
        return new Inspection(plan.Data, plan with { Capture = id });
    }
}

internal sealed partial class Inspection
{
    // Never splice a cell into Lisp source as a form. Only decimal digits
    // and fixed keywords are emitted bare. Quoted tables are portable.
    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Literal(string value) => value.Any(char.IsControl) ||
        value.Contains('\u2028') || value.Contains('\u2029')
        ? "(:utf8 " + Quote(Convert.ToBase64String(Encoding.UTF8.GetBytes(value))) + ")" : Quote(value);

    private static string Cell(string? value) => value switch
    {
        null => "nil",
        "btrue" => ":true",
        "bfalse" => ":false",
        _ when value[0] == 's' => Literal(value[1..]),
        _ when long.TryParse(value.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long i) =>
            i.ToString(CultureInfo.InvariantCulture),
        _ => "(:number " + Quote(value[1..]) + ")"
    };

    internal string Recipe(bool portable)
    {
        var text = new StringBuilder("(inspect-data\n  ");
        if (!portable) text.Append("(capture ").Append(Quote(Plan.Capture)).Append(')');
        else
        {
            text.Append("(data-table\n    '(").AppendJoin(' ', Fields.Select(Literal)).Append(")\n    '(");
            foreach (var row in Data.Rows)
            {
                text.Append("\n      (").AppendJoin(' ', row.Select(Cell)).Append(')');
                if (text.Length > MarkdownPage.MaxLength - 1024)
                    throw new InvalidDataException("Table exceeds the Markdown page limit");
            }
            text.Append("))");
        }

        void Option(string key, string? value)
        {
            if (value == null) return;
            if (value.Any(char.IsControl)) throw new InvalidDataException("Control character in option " + key);
            text.Append("\n  :").Append(key).Append(' ').Append(Quote(value));
        }
        Option("group", Plan.Group);
        Option("sum", Plan.Sum);
        Option("column", Plan.Column);
        Option("sort", Plan.Sort);
        if (!Plan.Descending) text.Append("\n  :descending nil");
        if (Plan.Filter.Length != 0) Option("filter", Plan.Filter);
        if (Plan.Inside != 0) text.Append("\n  :inside ").Append(Plan.Inside);
        if (Plan.Row != 1) text.Append("\n  :row ").Append(Plan.Row);
        if (Plan.Detail) text.Append("\n  :detail t");
        text.Append("\n  :view ").Append(Plan.Map ? ":treemap)" : ":table)");
        if (!portable) return text.ToString();
        if (text.Length > MarkdownPage.MaxLength - 32) throw new InvalidDataException("Document too large");
        return "```lisp\n" + text + "\n```\n";
    }
}
