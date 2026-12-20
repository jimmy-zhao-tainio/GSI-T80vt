using System.Globalization;

namespace T80.Lisp;

// The table, map and record are projections of the same selected source row.
internal sealed class InspectionView
{
    private readonly InspectionMap map = new();
    private readonly List<(int Start, int Width, int Index)> fields = [];
    private int top, first, rows, width, cw, ch, left, detailTop;
    private Rectangle area, mapArea;
    private string? draft;
    private int draftRow;
    internal bool Filtering => draft != null;
    internal Inspection Model { get; }
    private InspectionPlan Plan => Model.Plan;

    internal InspectionView(LispSession image, InspectionPlan plan)
    {
        Model = image.OpenInspection(plan);
    }

    private static string Amount(decimal n) => n.ToString("#,0.############################", CultureInfo.InvariantCulture);
    private static string Fit(string s, int room)
    {
        if (room <= 0) return "";
        if (s.Length <= room) return s;
        if (room < 5) return s[..room];
        if (s.Contains('\\') || s.Contains('/')) return "..." + s[^(room - 3)..];
        return s[..(room - 3)] + "...";
    }

    private const int White = VgaSurface.White, Black = VgaSurface.Black, Dim = VgaSurface.Dim;
    internal void Draw(VgaSurface font, Rectangle rect)
    {
        area = rect;
        cw = font.CellWidth;
        ch = font.CellHeight;
        int columns = rect.Width / cw, height = rect.Height / ch;
        fields.Clear();
        mapArea = Rectangle.Empty;
        font.Fill(rect, Black);
        if (columns == 0 || height == 0) return;
        var entries = Model.Entries;
        bool chart = Plan.Map && !Plan.Detail;
        bool summary = chart || Model.Grouped;
        int footer = height >= 6 && summary ? 2 : 1;
        int body = height - footer;
        left = chart && columns >= 56 ? Math.Min(columns - 27, columns * 56 / 100) : 0;
        width = columns - left;
        rows = Math.Max(0, body - 1);
        top = Math.Clamp(top, Math.Max(0, Model.Selected - Math.Max(1, rows) + 1), Model.Selected);
        top = Math.Min(top, Math.Max(0, entries.Length - rows));

        void Print(string text, int x, int y, int length, int ink = White, int paper = Black, bool right = false)
        {
            if (x < 0 || x >= columns || y < 0 || y >= height || length < 1) return;
            length = Math.Min(length, columns - x);
            text = Fit(text, length);
            if (right) x += length - text.Length;
            font.Print(text, rect.X + x * cw, rect.Y + y * ch, length * cw, ink, paper);
        }
        void Band(int x, int y, int length, int paper)
        {
            if (x >= 0 && y >= 0 && y < height && x < columns && length > 0)
                font.Fill(new Rectangle(rect.X + x * cw, rect.Y + y * ch,
                    Math.Min(length, columns - x) * cw, ch), paper);
        }

        if (left > 0 && body > 0)
        {
            mapArea = new Rectangle(rect.Left, rect.Top, (left - 1) * cw, body * ch);
            map.Draw(font, mapArea, Model.Labels, Model.Weights, Model.Rank);
        }
        if (Plan.Detail && entries.Length > 0)
        {
            // Long paths and property values wrap rather than disappear off the right edge.
            int keyWidth = Math.Min(columns / 3, Model.Fields.Max(s => s.Length) + 2);
            int room = Math.Max(1, columns - keyWidth);
            int n = 0;
            for (int i = 0; i < Model.Fields.Length; i++)
            {
                string value = Inspection.Display(Model.Row[i]);
                for (int k = 0; k < value.Length; k += room, n++)
                {
                    if (n < detailTop || n >= detailTop + body) continue;
                    if (k == 0) Print(Model.Fields[i], 0, n - detailTop, keyWidth - 1, Dim);
                    Print(value.Substring(k, Math.Min(value.Length - k, room)), keyWidth, n - detailTop, room);
                }
            }
            detailRows = n;
        }
        else if (body > 0)
        {
            if (summary)
            {
                int measure = Math.Min(width / 2, Math.Max(10, Math.Max(Amount(Model.Total).Length + 1,
                    Plan.Sum?.Length + 4 ?? 0)));
                int count = Model.Grouped && Model.Sum >= 0 && width >= 32 ? 7 : 0;
                int label = width - measure - count - 2;
                Print(Model.Grouped ? Plan.Group! : Model.GroupKey ?? "ROW", left + 1, 0, label - 1, Dim);
                if (count > 0) Print("N", left + label, 0, count, Dim, right: true);
                Print(Plan.Sum ?? "COUNT", columns - measure, 0, measure, Dim, right: true);
                for (int i = top; i < Math.Min(top + rows, entries.Length); i++)
                {
                    int y = i - top + 1;
                    var item = entries[i];
                    bool active = i == Model.Selected;
                    int paper = active ? White : Black, ink = active ? Black : White;
                    if (active) Band(left, y, width, White);
                    Print(item.Label, left + 1, y, label - 1, ink, paper);
                    if (count > 0) Print(Amount(item.Count), left + label, y, count, active ? Black : Dim, paper, true);
                    Print(Amount(item.Weight), columns - measure, y, measure, ink, paper, true);
                }
                if (footer == 2 && entries.Length != 0)
                    Print(entries[Model.Selected].Label, 0, body, columns, Dim);
            }
            else
            {
                LayoutFields();
                foreach (var (x, length, field) in fields)
                {
                    bool active = Model.Column == field;
                    string header = Model.Fields[field];
                    if (Plan.Sort == header) header += Plan.Descending ? " -" : " +";
                    if (active) Band(x, 0, length, Dim);
                    Print(header, x, 0, length, active ? Black : Dim, active ? Dim : Black, Model.Numeric[field]);
                }
                for (int i = top; i < Math.Min(top + rows, entries.Length); i++)
                {
                    int y = i - top + 1;
                    var entry = entries[i];
                    bool active = i == Model.Selected;
                    if (active) Band(0, y, columns, White);
                    var data = Model.Data.Rows[entry.Index];
                    foreach (var (x, length, field) in fields)
                    {
                        bool cursor = active && Model.Column == field;
                        int paper = cursor ? Black : active ? White : Black;
                        if (cursor) Band(x, y, length, paper);
                        string? cell = data[field];
                        int ink = active && !cursor ? Black : cell == null ? Dim : White;
                        Print(Inspection.Display(cell), x, y, length, ink, paper, Model.Numeric[field]);
                    }
                }
            }
        }

        int last = height - 1;
        Band(0, last, columns, White);
        string mode = Plan.Detail ? "RECORD" : chart ? "TREEMAP" : Model.Grouped ? "GROUP" : "TABLE";
        string status = $" {mode}  {(entries.Length == 0 ? 0 : Model.Selected + 1)}/{entries.Length}";
        if (Plan.Detail) status += $"  #{Plan.Row}";
        if (Model.Grouped) status += $"  {Model.Count} ROWS";
        if (Model.Sum >= 0) status += $"  SUM {Plan.Sum} {Amount(Model.Total)}";
        if (chart && Model.Weights.Length > 0 && Model.Weights[0] == 0) status += "  NO POSITIVE AREA";
        else if (chart && Model.Negative) status += "  POSITIVE AREA ONLY";
        if (Plan.Filter.Length != 0) status += "  /" + Plan.Filter;
        if (Model.GroupKey is { } group) status += "  " + group;
        if (Model.Notice != null) status = " " + Model.Notice;
        if (Filtering)
        {
            status = "/" + Plan.Filter;
            if (status.Length >= columns) status = status[^(columns - 1)..];
        }
        Print(status, 0, last, columns, Black, White);
        if (Filtering)
            font.Fill(new(rect.X + status.Length * cw, rect.Y + last * ch, font.Scale * 2, ch), Black);
    }

    private int detailRows;

    private void LayoutFields()
    {
        int col = Model.Column;
        int Size(int i) => Math.Min(Math.Max(1, width - 1), Math.Min(Math.Max(14, width / 3),
            Math.Max(Model.Fields[i].Length + 2, Model.Widths[i])));
        first = Math.Min(first, col);
        int needed = Size(col);
        for (int i = col - 1; i >= first; i--)
            if ((needed += 2 + Size(i)) >= width) { first = i + 1; break; }
        int x = width > 1 ? 1 : 0;
        for (int i = first; i < Model.Fields.Length && x < width; i++)
        {
            int length = Math.Min(Size(i), width - x);
            if (length < 4 && i > col) break;
            fields.Add((x, length, i));
            x += length + 2;
        }
    }

    internal void Type(char c)
    {
        if (Filtering && !char.IsControl(c) && Plan.Filter.Length < 256)
            Model.Filter(Plan.Filter + c);
    }

    internal void Key(string key, Point? at = null)
    {
        Model.Notice = null;
        if (Filtering)
        {
            switch (key)
            {
                case "ENTER": draft = null; break;
                case "ESCAPE": Model.Filter(draft!, draftRow); draft = null; break;
                case "BACK" when Plan.Filter.Length > 0:
                    var text = Plan.Filter;
                    Model.Filter(text[..(text.Length - (text.Length >= 2 && char.IsSurrogatePair(text, text.Length - 2) ? 2 : 1))]);
                    break;
            }
            return;
        }
        int step = key switch
        {
            "J" or "DOWN" => 1, "K" or "UP" => -1,
            "WHEEL-UP" => -3, "WHEEL-DOWN" => 3,
            "PAGEUP" => -Math.Max(1, rows - 1), "PAGEDOWN" => Math.Max(1, rows - 1),
            "HOME" => -int.MaxValue, "END" => int.MaxValue, _ => 0
        };
        if (step != 0)
        {
            if (Plan.Detail)
                detailTop = (int)Math.Clamp((long)detailTop + step, 0, Math.Max(0, detailRows - rows - 1));
            else Model.Select((int)Math.Clamp((long)Model.Selected + step, 0, Math.Max(0, Model.Entries.Length - 1)));
            return;
        }
        if (key == "BACK") { detailTop = 0; Model.Back(); return; }
        if (Plan.Detail) return;
        switch (key)
        {
            case "LEFT": case "RIGHT":
                if (!Model.Grouped && !Plan.Map) Model.SelectField(Model.Column + (key == "RIGHT" ? 1 : -1));
                break;
            case "S": Model.Sort(); break;
            case "G": Model.ToggleGroup(); break;
            case "A": Model.Measure(); break;
            case "T": case "SPACE": Model.ToggleMap(); break;
            case "F": case "/": case "OEMQUESTION":
                draft = Plan.Filter; draftRow = Plan.Row; Model.Filter(""); break;
            case "ENTER": Model.Enter(); break;
            case "CLICK": case "DOUBLE":
                if (at is not { } p || !area.Contains(p) || cw == 0) break;
                int x = (p.X - area.X) / cw, y = (p.Y - area.Y) / ch;
                if (mapArea.Contains(p))
                {
                    int rank = map.Hit(p);
                    if ((uint)rank >= Model.Order.Length) return;
                    Model.Select(Model.Order[rank]);
                }
                else
                {
                    if (x < left || y > rows) return;
                    foreach (var field in fields)
                        if (x >= field.Start && x < field.Start + field.Width) Model.SelectField(field.Index);
                    if (y == 0) { Model.Sort(); return; }
                    if (top + y - 1 >= Model.Entries.Length) return;
                    Model.Select(top + y - 1);
                }
                if (key == "DOUBLE") Model.Enter();
                break;
        }
    }
}
