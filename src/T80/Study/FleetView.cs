using T80.Dml;
using static T80.VgaSurface;

namespace T80.Study;

internal sealed class FleetView
{
    private readonly Fleet data;
    private readonly Summary[] summary;
    private readonly Summary last;
    private int member, watch, stride = 1;
    private int Count => data.Members.Count;
    private Member? Current => Count == 0 ? null : data.Members[member];
    internal string? Selected => Current?.Subject;
    internal string? Watch => summary.Length == 0 ? null : data.Watches[watch];
    internal string Pin => $"{data.Branch}@{data.Revision}";

    // Partition the subjects for each watch. A known detection survives any
    // missing records. The absence of one in an incomplete history is partial.
    private static bool Partial(Member m) => m.Gaps != 0 || m.Unknown != 0;

    private sealed record Summary(int Hits, int Partial, long Min, long Max, int[] Bins)
    {
        internal static Summary Measure(Fleet data, int? index)
        {
            long? Step(Member m) => index.HasValue ? m.First[index.Value] : m.LastStep;
            int hits = 0, partial = 0;
            long min = long.MaxValue, max = long.MinValue;
            foreach (var m in data.Members)
            {
                if (Step(m) is long step)
                {
                    min = Math.Min(min, step);
                    max = Math.Max(max, step);
                    hits++;
                }
                else if (FleetView.Partial(m)) partial++;
            }

            if (hits == 0) return new(0, partial, 0, 0, []);
            int[] bins = new int[(int)Math.Min(48, (decimal)max - min + 1)];
            var result = new Summary(hits, partial, min, max, bins);
            foreach (var m in data.Members)
                if (Step(m) is long step) bins[result.Bin(step)]++;
            return result;
        }

        internal int Bin(long step) => (int)(((decimal)step - Min) * Bins.Length / ((decimal)Max - Min + 1));
    }

    internal FleetView(Fleet data)
    {
        this.data = data;
        last = Summary.Measure(data, null);
        summary = new Summary[data.Watches.Count];
        for (int i = 0; i < summary.Length; i++)
            summary[i] = Summary.Measure(data, i);
    }

    internal void Move(int dx, int dy)
    {
        if (Count > 0)
            member = (int)Math.Clamp(member + (long)dx + (long)dy * stride, 0, Count - 1);
    }

    internal void Cycle(int direction)
    {
        if (summary.Length != 0)
            watch = (watch + direction % summary.Length + summary.Length) % summary.Length;
    }

    internal void Reset() => member = watch = 0;

    internal void Locate(string watchName, string subject)
    {
        int w = 0;
        while (w < data.Watches.Count && data.Watches[w] != watchName) w++;
        if (w == data.Watches.Count)
            throw new InvalidDataException($"No watch '{watchName}' in {Pin}.");

        int i = 0;
        while (i < Count && data.Members[i].Subject != subject) i++;
        if (i == Count)
            throw new InvalidDataException($"No subject '{subject}' in {Pin}.");
        watch = w;
        member = i;
    }

    private readonly record struct Layout(int Columns, int Rows, int Split, Rectangle Map, int Pitch,
        int Across, int Page, int TableY, int TableStep, int Start, int Visible);

    // Two pixels between groups of ten keep a dense map readable.
    private static int Offset(int index, int pitch) => index * pitch + 2 * (index / 10);
    private static int Cells(int length, int pitch)
    {
        int group = 10 * pitch + 2;
        return length / group * 10 + length % group / pitch;
    }

    private Layout Measure(Rectangle area, int scale)
    {
        int cw = scale * 8, ch = scale * 16;
        int cols = area.Width / cw, rows = area.Height / ch;
        bool wide = cols >= 84 && rows >= 16;
        int split = wide ? Math.Clamp(cols * 5 / 8 - 1, 43, cols - 39) : 0;
        int step = wide && 2 * summary.Length + 17 <= rows ? 2 : 1;
        int visible = Math.Min(summary.Length, wide ? rows - 9 : Math.Max(0, (rows - 5) / 2));
        int table = wide ? 7 : rows - visible - 1;
        int start = Math.Clamp(watch - visible / 2, 0, summary.Length - visible);

        int top = wide ? 4 : 3;
        int left = wide ? 8 * cw : cw;
        int width = Math.Max(0, (wide ? split - 1 : cols - 1) * cw - left);
        int height = Math.Max(0, ((wide ? rows : table) - top) * ch - 8);
        if (wide && Count > 0 && Count <= rows - 5)
            return new(cols, rows, split, new Rectangle(cw, 5 * ch, (split - 2) * cw, Count * ch),
                ch, 1, 0, table, step, start, visible);

        if (Count == 0 || width < 4 || height < 4)
            return new(cols, rows, split, Rectangle.Empty, 1, 1, 0, table, step, start, visible);

        // Choose the largest square cells that fit. Keep round row lengths
        // when possible, and page only when the minimum pitch cannot fit.
        int pitch = Math.Max(4, Math.Min(scale * 24, (int)Math.Sqrt((double)width * height / Count)));
        while (pitch > 4 && (long)Cells(width, pitch) * Cells(height, pitch) < Count) pitch--;
        int across = Math.Min(Count, Cells(width, pitch));
        int down = Cells(height, pitch);
        int minimum = 1 + (Count - 1) / down;
        if (across >= 10 && (minimum > across || across / 10 * 10 >= minimum))
            across = across / 10 * 10;
        down = Math.Min(down, 1 + (Count - 1) / across);
        int page = member / (across * down) * (across * down);
        int w = Offset(across - 1, pitch) + pitch;
        int h = Offset(down - 1, pitch) + pitch;
        int x = left + (width - w) / 2;
        int y = top * ch + 4 + (height - h) / 2;
        return new(cols, rows, split, new Rectangle(x, y, w, h),
            pitch, across, page, table, step, start, visible);
    }

    internal void Pick(Rectangle area, Point point, int scale)
    {
        if (!area.Contains(point)) return;
        Layout layout = Measure(area, scale);
        stride = layout.Across;
        int x = point.X - area.X, y = point.Y - area.Y;
        if (layout.Map.Contains(x, y))
        {
            int index = layout.Across == 1 && layout.Split != 0
                ? (y - layout.Map.Y) / layout.Pitch
                : layout.Page + Cells(y - layout.Map.Y, layout.Pitch) * stride + Cells(x - layout.Map.X, layout.Pitch);
            if (index < Count) member = index;
        }
        else if (x >= layout.Split * 8 * scale)
        {
            int row = y / (16 * scale) - layout.TableY - 1;
            if (row >= 0 && row < layout.Visible * layout.TableStep)
                watch = layout.Start + row / layout.TableStep;
        }
    }

    internal void Draw(VgaSurface surface, Rectangle area)
    {
        if (area.Width < surface.CellWidth || area.Height < surface.CellHeight) return;
        Layout layout = Measure(area, surface.Scale);
        stride = layout.Across;
        if (!area.IntersectsWith(new Rectangle(Point.Empty, surface.Size))) return;
        surface.Fill(area, Black);
        var ink = new Ink(surface, area);
        bool wide = layout.Split > 0;
        int cols = layout.Columns, left = wide ? layout.Split : cols;
        string counts = $"{data.Rows} rows   {Count} subjects";
        if (counts.Length + 18 > cols) counts = $"{Count} subjects";
        int room = cols - counts.Length - 3;
        string identity = $"{data.Name} / {Pin}";
        if (room < identity.Length && cols >= identity.Length + 13)
        {
            counts = $"{Count} subjects";
            room = cols - counts.Length - 3;
        }
        if (room < identity.Length) room = 0;
        ink.Text(1, 0, room == 0 ? cols - 2 : room, identity, White);
        if (room > 0) ink.Text(room + 2, 0, counts.Length, counts);
        if (wide)
        {
            ink.Rule(1, 1, cols - 2);
            ink.Rect(left * ink.W, 2 * ink.H, surface.Scale, (layout.Rows - 2) * ink.H, Dim);
        }

        if (Watch != null)
        {
            Summary s = summary[watch];
            string total = $"■ {s.Hits} hit   · {Count - s.Hits - s.Partial} no hit   ? {s.Partial} partial";
            if (total.Length + 10 > left)
                total = $"■ {s.Hits} hit  · {Count - s.Hits - s.Partial} no hit  ? {s.Partial}";
            if (total.Length + 8 > left)
                total = $"■ {s.Hits}  · {Count - s.Hits - s.Partial}  ? {s.Partial}";
            int y = wide ? 2 : 1;
            int x = left - total.Length - 1;
            ink.Text(1, y, x < 5 ? left - 2 : x - 2, Watch, White);
            if (x >= 5) ink.Text(x, y, total.Length, total);
            if (wide && layout.Across == 1 && !layout.Map.IsEmpty)
                DrawRoster(ink, left);
            else if (!layout.Map.IsEmpty)
                DrawMap(ink, layout);
        }
        DrawDetails(ink, layout);
    }

    private void DrawRoster(Ink ink, int width)
    {
        int name = width - 36;
        ink.Text(3, 4, name, "subject");
        ink.Text(3 + name, 4, 32, "    last    gaps  ? rows   first");
        for (int i = 0; i < Count; i++)
        {
            Member m = data.Members[i];
            int color = i == member ? White : Dim;
            if (i == member) ink.Text(1, 5 + i, 1, "►", White);
            ink.Text(3, 5 + i, name, m.Subject, color);
            ink.Text(3 + name, 5 + i, 32, $"{m.LastStep,8}{m.Gaps,8}{m.Unknown,8}{Value(m, watch),8}", color);
        }
    }

    private static string Value(Member? m, int i) =>
        m?.First[i]?.ToString() ?? (m != null && Partial(m) ? "?" : "·");

    private void DrawMap(Ink ink, Layout layout)
    {
        var map = layout.Map;
        int pitch = layout.Pitch, side = Math.Clamp(pitch - 2, 2, 10 * ink.Scale);
        int end = Math.Min(Count - layout.Page, layout.Across * Cells(map.Height, pitch));
        int labelRows = Math.Max(10, (int)Math.Ceiling(ink.H * 2.0 / pitch));
        for (int i = 0; i < end; i++)
        {
            int row = i / stride, col = i % stride;
            int x = map.X + Offset(col, pitch) + pitch / 2;
            int y = map.Y + Offset(row, pitch) + pitch / 2;
            var m = data.Members[layout.Page + i];
            if (layout.Split != 0)
            {
                if (col == 0 && row % labelRows == 0)
                    ink.Label(map.X - 7 * ink.W, y - ink.H / 2, 6, m.Subject);
                if (row == 0 && col % (pitch * 10 >= ink.W * 5 ? 10 : 20) == 0)
                    ink.Label(x - ink.W, map.Y - ink.H - 2, 5, "+" + col);
            }
            if (m.First[watch].HasValue)
                ink.Rect(x - side / 2, y - side / 2, side, side, White);
            else if (Partial(m))
            {
                int d = Math.Max(3, side);
                ink.Rect(x - d / 2, y - d / 2, d, d, Dim);
                ink.Rect(x - d / 2 + 1, y - d / 2 + 1, d - 2, d - 2, Black);
            }
            else
                ink.Rect(x, y, Math.Max(1, side / 4), Math.Max(1, side / 4), Dim);
        }

        int index = member - layout.Page;
        int cx = map.Left + Offset(index % stride, pitch) + pitch / 2;
        int cy = map.Top + Offset(index / stride, pitch) + pitch / 2;
        int radius = Math.Max(4, side / 2 + 2);
        int arm = radius + 10 * ink.Scale;
        int left = Math.Max(cx - arm, map.Left), right = Math.Min(cx + arm, map.Right);
        int top = Math.Max(cy - arm, map.Top), bottom = Math.Min(cy + arm, map.Bottom);
        ink.Rect(left, cy, cx - radius - left, 1, White);
        ink.Rect(cx + radius, cy, right - cx - radius, 1, White);
        ink.Rect(cx, top, 1, cy - radius - top, White);
        ink.Rect(cx, cy + radius, 1, bottom - cy - radius, White);
        for (int i = radius + 1; i >= radius; i--)
        {
            int color = i == radius ? White : Black;
            ink.Rect(cx - i, cy - i, 2 * i + 1, 1, color);
            ink.Rect(cx - i, cy + i, 2 * i + 1, 1, color);
            ink.Rect(cx - i, cy - i, 1, 2 * i + 1, color);
            ink.Rect(cx + i, cy - i, 1, 2 * i + 1, color);
        }
    }

    private void DrawDetails(Ink ink, Layout layout)
    {
        bool wide = layout.Split > 0;
        int x = layout.Split + (wide ? 2 : 1);
        int width = layout.Columns - x - 1;
        if (Current is { } m)
        {
            if (wide)
            {
                string index = $"{member + 1} / {Count}";
                ink.Text(x, 2, width - index.Length - 1, m.Subject, White);
                ink.Text(x + width - index.Length, 2, index.Length, index);
                // Switch to one field per row when a full precision value
                // would cross the next heading.
                if (m.LastStep.ToString().Length < 15 && m.Gaps.ToString().Length < 10 &&
                    m.Unknown.ToString().Length <= width - 25)
                {
                    ink.Text(x, 4, width, width >= 37 ? "last step      gaps      unknown rows" : "last step      gaps      ? rows");
                    ink.Text(x, 5, width, $"{m.LastStep,-15}{m.Gaps,-10}{m.Unknown}", White);
                }
                else
                {
                    ink.Text(x, 3, width, $"last step      {m.LastStep}", White);
                    ink.Text(x, 4, width, $"gaps           {m.Gaps}", White);
                    ink.Text(x, 5, width, $"unknown rows   {m.Unknown}", White);
                }
                ink.Rule(x, 6, width);
            }
            else
                ink.Text(x, 2, width, $"{m.Subject}   step {m.LastStep}   gaps {m.Gaps}   ? rows {m.Unknown}", White);
        }

        if (layout.Visible == 0) return;
        int y = layout.TableY;
        int digits = Count.ToString().Length;
        int stepWidth = 7;
        for (int i = layout.Start; i < layout.Start + layout.Visible; i++)
            stepWidth = Math.Max(stepWidth, Value(Current, i).Length + 1);
        int hitWidth = Math.Max(7, digits + 1);
        int noHitWidth = Math.Max(8, digits + 1);
        int partialWidth = Math.Max(9, digits + 1);
        int numeric = stepWidth + hitWidth;
        bool full = width >= 10 + numeric + noHitWidth + partialWidth;
        if (full) numeric += noHitWidth + partialWidth;
        int nameWidth = Math.Max(3, width - numeric - 2);
        string Numbers(string step, string hits, string noHit, string partial) =>
            step.PadLeft(stepWidth) + hits.PadLeft(hitWidth) +
            (full ? noHit.PadLeft(noHitWidth) + partial.PadLeft(partialWidth) : "");
        int first = x + nameWidth + 2;
        ink.Text(x + 2, y, nameWidth, "watch");
        ink.Text(first, y, width - nameWidth - 2, Numbers("first", "hits", "no hit", "partial"));
        for (int i = layout.Start; i < layout.Start + layout.Visible; i++)
        {
            int line = y + 1 + (i - layout.Start) * layout.TableStep;
            int color = i == watch ? White : Dim;
            Summary s = summary[i];
            string value = Value(Current, i);
            if (i == watch) ink.Text(x, line, 1, "►", White);
            ink.Text(x + 2, line, nameWidth, data.Watches[i], color);
            string numbers = Numbers(value, s.Hits.ToString(), (Count - s.Hits - s.Partial).ToString(), s.Partial.ToString());
            ink.Text(first, line, width - nameWidth - 2, numbers, color);
            if (layout.TableStep == 2 && Count > 0)
            {
                int w = (width - 2) * ink.W, top = (line + 1) * ink.H + 2 * ink.Scale;
                int hit = (int)((long)w * s.Hits / Count);
                ink.Rect((x + 2) * ink.W, top, w, ink.Scale, Dim);
                ink.Rect((x + 2) * ink.W, top - ink.Scale, hit, 3 * ink.Scale, White);
            }
        }
        if (wide && Watch != null)
        {
            int top = y + 2 + layout.Visible * layout.TableStep;
            if (layout.Rows - top >= 6) DrawHistogram(ink, x, top, width, layout.Rows - top);
        }
    }

    private void DrawHistogram(Ink ink, int x, int y, int width, int rows)
    {
        if (Current is not { } m) return;
        bool first = summary[watch].Hits != 0;
        Summary s = first ? summary[watch] : last;
        ink.Rule(x, y, width);
        ink.Text(x, y + 1, width, first ? $"{Watch}   first confirmed step" : "last step", White);
        int peak = s.Bins.Max();
        int marked = (first ? m.First[watch] : m.LastStep) is long step ? s.Bin(step) : -1;
        int axis = peak.ToString().Length + 1;
        int x0 = (x + axis) * ink.W;
        int w = (width - axis) * ink.W;
        int floor = (y + rows - 2) * ink.H;
        int h = (rows - 4) * ink.H;
        ink.Text(x, y + 2, axis, peak.ToString());
        ink.Text(x, y + rows - 3, axis, "0");
        ink.Rect(x0, floor, w, ink.Scale, Dim);
        for (int i = 0; i < s.Bins.Length; i++)
        {
            int a = i * w / s.Bins.Length, b = (i + 1) * w / s.Bins.Length;
            int bar = (int)((long)h * s.Bins[i] / peak);
            if (s.Bins[i] == 0) continue;
            bar = Math.Max(1, bar);
            int size = Math.Clamp(b - a - ink.Scale, 1, 2 * ink.W);
            int center = x0 + (a + b - size) / 2;
            ink.Rect(center, floor - bar, size, bar, i == marked ? White : Dim);
            ink.Rect(center, floor - bar, size, ink.Scale, White);
        }
        string max = s.Max.ToString();
        int start = s.Max == s.Min ? x + axis + (width - axis - max.Length) / 2 : x + axis;
        ink.Text(start, y + rows - 1, width - axis, s.Min.ToString());
        if (s.Max != s.Min)
            ink.Text(x + width - max.Length, y + rows - 1, max.Length, max);
    }

    // Cell text is always complete. Rectangles can be narrower than a cell.
    private readonly struct Ink(VgaSurface surface, Rectangle area)
    {
        internal int W => surface.CellWidth;
        internal int H => surface.CellHeight;
        internal int Scale => surface.Scale;
        internal void Text(int col, int row, int width, string text, int color = Dim) =>
            Label(col * W, row * H, width, text, color);
        internal void Label(int x, int y, int width, string text, int color = Dim)
        {
            if (x < 0 || y < 0 || y + H > area.Height || width < 1) return;
            width = Math.Min(width, (area.Width - x) / W);
            if (width <= 0) return;
            if (text.Length > width) text = text[..(width - 1)] + "~";
            surface.Print(text, area.Left + x, area.Top + y, width * W, color);
        }
        internal void Rect(int x, int y, int width, int height, int color)
        {
            if (width <= 0 || height <= 0) return;
            surface.Fill(Rectangle.Intersect(area, new Rectangle(area.X + x, area.Y + y, width, height)), color);
        }
        internal void Rule(int col, int row, int width) =>
            Rect(col * W, row * H + H / 2, width * W, Scale, Dim);
    }
}
