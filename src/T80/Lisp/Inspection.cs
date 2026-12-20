using System.Globalization;

namespace T80.Lisp;

// A row number always refers to the original capture. Views, group headers,
// filters and the generated Lisp all use that same identity.
internal sealed partial class Inspection
{
    internal sealed record Entry(int Index, int Count, decimal Weight, string Label);
    internal InspectionData Data { get; }
    internal InspectionPlan Plan { get; private set; }
    internal Entry[] Entries { get; private set; } = [];
    internal int Selected { get; private set; }
    internal int[] Widths { get; }
    internal bool[] Numeric { get; }
    internal bool Grouped => Plan.Group != null && Plan.Inside == 0;
    internal int Column => Index(Plan.Column, 0);
    internal int Group => Index(Plan.Group);
    internal int Sum => Index(Plan.Sum);
    internal string?[] Row => Data.Rows[Plan.Row - 1];
    internal int Count { get; private set; }
    internal decimal Total { get; private set; }
    internal string? Notice { get; set; }
    internal bool Negative { get; private set; }
    internal int[] Order { get; private set; } = [];
    internal decimal[] Weights { get; private set; } = [];
    internal string[] Labels { get; private set; } = [];
    private int[] ranks = [];
    internal int Rank => Entries.Length == 0 ? -1 : ranks[Selected];
    internal string[] Fields => Data.Columns;

    internal Inspection(InspectionData data, InspectionPlan plan)
    {
        Data = data;
        Plan = plan with { Data = null };
        if (Fields.Length == 0) throw new InvalidDataException("Table has no fields");
        Widths = Fields.Select(name => Math.Max(5, name.Length)).ToArray();
        Numeric = new bool[Fields.Length];
        var other = new bool[Fields.Length];
        foreach (var row in Data.Rows)
        {
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] is not { } value) continue;
                if (value[0] == 'n') Numeric[i] = true;
                else other[i] = true;
                Widths[i] = Math.Max(Widths[i], value.Length - 1 + (value[0] == 'n' ? value.Length / 3 : 0));
            }
        }
        for (int i = 0; i < other.Length; i++) Numeric[i] &= !other[i];
        if (Sum >= 0 && !Numeric[Sum]) throw new InvalidDataException("Not a numeric field: " + plan.Sum);
        if (plan.Inside < 0 || plan.Inside > Data.Rows.Length || plan.Inside > 0 && Group < 0)
            throw new InvalidDataException("Invalid group member");
        _ = Column;
        Rebuild();
    }

    private int Index(string? name, int missing = -1)
    {
        if (name == null) return missing;
        int i = Array.FindIndex(Fields, field => string.Equals(field, name, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? throw new InvalidDataException("Unknown field: " + name) : i;
    }

    internal static string Display(string? value) => value switch
    {
        null => "<null>", "s" => "\"\"",
        _ => value[1..].Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ')
    };

    private static decimal Number(string? value) => value == null ? 0 :
        decimal.Parse(value.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static int Compare(string? a, string? b)
    {
        if (a == b) return 0;
        if (a == null || b == null) return a == null ? -1 : 1;
        if (a[0] == 'n' && b[0] == 'n') return Number(a).CompareTo(Number(b));
        return StringComparer.OrdinalIgnoreCase.Compare(a, b);
    }

    // Keep '1', 1 and missing values distinct, while comparing 1 and 1.00
    // as the same number regardless of the producer's decimal formatting.
    private static string Key(string? cell) => cell is ['n', ..] ?
        "n" + Number(cell).ToString("G29", CultureInfo.InvariantCulture) : cell ?? "";

    internal string? GroupKey => Plan.Inside == 0 ? null : Display(Data.Rows[Plan.Inside - 1][Group]);

    private void Rebuild()
    {
        int group = Group, sum = Sum, label = IndexOfLabel();
        int sort = Grouped && Plan.Sort is "@count" or "@sum" ? -1 : Index(Plan.Sort);
        if (Grouped && sort >= 0 && sort != group)
            throw new InvalidDataException("Sort grouped rows by the group field, @count or @sum");
        string? within = Plan.Inside == 0 ? null : Key(Data.Rows[Plan.Inside - 1][group]);
        int count = 0;
        decimal total = 0;
        List<Entry> list = [];
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        int anchor = -1;
        for (int i = 0; i < Data.Rows.Length; i++)
        {
            var row = Data.Rows[i];
            if (within != null && Key(row[group]) != within) continue;
            if (Plan.Filter.Length != 0 && !row.Any(cell => cell != null &&
                cell.AsSpan(1).Contains(Plan.Filter, StringComparison.OrdinalIgnoreCase))) continue;
            decimal amount = sum < 0 ? 1 : Number(row[sum]);
            count++;
            total += amount;
            int item = list.Count;
            if (Grouped)
            {
                // All present values have a type prefix, even an empty string.
                string key = Key(row[group]);
                if (groups.TryGetValue(key, out item))
                {
                    var current = list[item];
                    list[item] = current with { Count = current.Count + 1, Weight = current.Weight + amount };
                }
                else
                {
                    groups.Add(key, item = list.Count);
                    list.Add(new(i, 1, amount, Display(row[group])));
                }
            }
            else list.Add(new(i, 1, amount, Display(row[label])));
            if (i == Plan.Row - 1) anchor = list[item].Index;
        }

        if (Grouped || sort >= 0)
        {
            list.Sort((a, b) =>
            {
                int cmp = Grouped && Plan.Sort == "@count" ? a.Count.CompareTo(b.Count) :
                    sort < 0 ? a.Weight.CompareTo(b.Weight) : Compare(Data.Rows[a.Index][sort], Data.Rows[b.Index][sort]);
                return cmp == 0 ? a.Index.CompareTo(b.Index) : Plan.Descending ? -cmp : cmp;
            });
        }
        else if (!Plan.Descending) list.Reverse();

        int target = list.FindIndex(e => e.Index == anchor);
        Negative = list.Any(e => e.Weight < 0);
        Count = count;
        Total = total;
        Entries = list.ToArray();
        Selected = Math.Max(0, target);
        if (target < 0)
            Plan = Plan with { Row = list.Count == 0 ? 1 : list[0].Index + 1, Detail = false };
        if (Grouped) Plan = Plan with { Detail = false };

        // Keep the table's sort independent of the area order in the map.
        Order = [];
        Weights = [];
        Labels = [];
        ranks = [];
        if (Plan.Map) PrepareMap();
    }

    private int IndexOfLabel()
    {
        int name = Array.FindIndex(Fields, field => field.Equals("Name", StringComparison.OrdinalIgnoreCase));
        if (name >= 0 && name != Group) return name;
        for (int i = 0; i < Fields.Length; i++)
            if (!Numeric[i] && i != Group) return i;
        return 0;
    }

    private void PrepareMap()
    {
        if (Order.Length == Entries.Length && Order.Length != 0) return;
        Order = Enumerable.Range(0, Entries.Length).OrderByDescending(i => Entries[i].Weight).ToArray();
        ranks = new int[Order.Length];
        Weights = new decimal[Order.Length];
        Labels = new string[Order.Length];
        for (int i = 0; i < Order.Length; i++)
        {
            ranks[Order[i]] = i;
            Weights[i] = Math.Max(0, Entries[Order[i]].Weight);
            Labels[i] = Entries[Order[i]].Label;
        }
    }

    private void Change(InspectionPlan next)
    {
        var old = Plan;
        Plan = next;
        try { Rebuild(); }
        catch (OverflowException)
        {
            Plan = old;
            Notice = "Total outside decimal range";
        }
    }

    internal void Select(int index)
    {
        if ((uint)index >= Entries.Length || index == Selected) return;
        Selected = index;
        Plan = Plan with { Row = Entries[index].Index + 1 };
    }

    internal void SelectField(int column)
    {
        if ((uint)column < Fields.Length) Plan = Plan with { Column = Fields[column] };
    }

    internal void Filter(string text, int? row = null) => Change(Plan with { Filter = text, Row = row ?? Plan.Row });

    internal void Sort()
    {
        string? field = Grouped ? (Plan.Sum == null ? "@count" : "@sum") : Fields[Column];
        bool descending = Grouped || Numeric[Column];
        if (Plan.Sort == field || Grouped && Plan.Sort == null) descending = !Plan.Descending;
        Change(Plan with { Sort = field, Descending = descending });
    }

    internal void ToggleGroup()
    {
        if (Plan.Inside > 0) { Back(); return; }
        Change(Plan with { Group = Grouped ? null : Fields[Column], Sort = null, Descending = true });
    }

    internal void Measure()
    {
        int i = Sum;
        if (!Grouped && Numeric[Column] && Column != i) i = Column;
        else i = Array.FindIndex(Numeric, i + 1, b => b);
        if (i < 0 && Sum < 0) { Notice = "No numeric field"; return; }
        string? field = i < 0 ? null : Fields[i];
        Change(Plan with { Sum = field, Sort = Grouped ? null : field, Descending = true });
    }

    internal void ToggleMap()
    {
        Plan = Plan with { Map = !Plan.Map };
        if (Plan.Map) PrepareMap();
    }

    internal void Enter()
    {
        if (Entries.Length == 0 || Plan.Detail) return;
        if (Grouped)
            Change(Plan with { Inside = Plan.Row, Sort = Plan.Sum, Descending = true, Row = 0 });
        else Plan = Plan with { Detail = true };
    }

    internal void Back()
    {
        if (Plan.Detail) Plan = Plan with { Detail = false };
        else if (Plan.Inside > 0) Change(Plan with { Inside = 0, Sort = null, Descending = true });
        else if (Grouped) ToggleGroup();
        else if (Plan.Filter.Length > 0) Filter("");
    }
}
