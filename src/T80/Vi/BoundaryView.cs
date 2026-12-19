using System.IO.Compression;
using System.Text;
using T80.Analysis;
using T80.Correlation;
using static T80.VgaSurface;

namespace T80.Vi;

// One lane per (consumer file, caller, provider symbol). A lane never moves
// when the operator changes commits, gain, selection or viewing scale.
internal sealed partial class BoundaryView
{
    private readonly BoundaryFrame frame;
    private readonly BoundaryReport report;
    private readonly MatrixCamera camera;
    private readonly int[] first;
    private readonly int[] owners;
    private readonly int[][][] lanes;
    private readonly PlotFade fade = new();
    private readonly Dictionary<string, string[]> cache = [];
    private readonly record struct Mark(int Row, int Column, int Item);
    private readonly List<Mark> events = [];
    private const int Units = 1024;
    private readonly int[][][] positions;
    private int row, column, item, declaration;
    private bool earlier;
    private Rectangle list;
    private int listFirst, lineHeight;
    private Point? drag;
    private double gain;
    private bool field;

    internal BoundaryView(BoundaryFrame data)
    {
        frame = data;
        report = data.Reading;
        first = new int[report.Rows.Length];
        lanes = new int[report.Rows.Length][][];
        positions = new int[report.Rows.Length][][];
        var rows = new List<int>();
        for (int r = 0; r < report.Rows.Length; r++)
        {
            first[r] = rows.Count;
            var files = report.Rows[r];
            var slots = new Dictionary<(string, string, string), int>();
            lanes[r] = new int[files.Cells.Length][];
            positions[r] = new int[files.Cells.Length][];
            for (int c = 0; c < files.Cells.Length; c++)
            {
                var changes = files.Cells[c].Changes;
                lanes[r][c] = new int[changes.Length];
                positions[r][c] = new int[changes.Length];
                for (int i = 0; i < changes.Length; i++)
                {
                    var change = changes[i];
                    var site = report.Sites[(change.After ?? change.Before)!.Value];
                    // Inside a commit, horizontal position follows the source
                    // line in its consumer. Preserve the same mapping for picks.
                    double fraction = (site.Use.Line - .5) / Math.Max(site.Use.Line, site.Use.LineCount);
                    positions[r][c][i] = c * Units + (int)(Units * (.05 + .9 * fraction));
                    var key = (site.Caller.Split('(')[0], site.Project, site.Symbol);
                    if (!slots.TryGetValue(key, out int lane))
                    {
                        slots.Add(key, lane = rows.Count);
                        rows.Add(r);
                    }
                    lanes[r][c][i] = lane;
                    if (change.State != "retained")
                        events.Add(new(r, c, i));
                }
            }
            rows.Add(r);
        }
        owners = [.. rows];
        camera = new(Math.Max(1, report.Timeline.Length) * Units, Math.Max(1, owners.Length));
        events.Sort((a, b) => (a.Column, a.Row, a.Item).CompareTo((b.Column, b.Row, b.Item)));
        if (Rows == 0) return;
        var start = events.OrderBy(m => Priority(report.Rows[m.Row].Cells[m.Column].Changes[m.Item]))
            .ThenByDescending(m => m.Column).FirstOrDefault(new Mark(0,
                Array.FindLastIndex(report.Rows[0].Cells, c => c.Changes.Length != 0), 0));
        Select(start.Row, start.Column, start.Item);
    }

    private static int Priority(BoundaryChange change) => change.State switch
    {
        "rebound" => -1, "added" => 0, "changed" => 1, "removed" => 2, "unknown" => 4, _ => 3
    };
    private int Rows => report.Rows.Length;
    private int Columns => report.Timeline.Length;
    private BoundaryColumn Commit => report.Timeline[column];
    private BoundaryRow Consumer => report.Rows[row];
    private BoundaryCell Cell => Consumer.Cells[column];
    private BoundaryChange? Change => Rows == 0 ? null : Cell.Changes.ElementAtOrDefault(item);
    private int Lane => Change == null ? first[row] : lanes[row][column][item];
    private int Position => field || Change == null ? column * Units + Units / 2 : positions[row][column][item];
    private BoundarySite? Site => (earlier ? Change?.Before : Change?.After) is int index ? report.Sites[index] : null;
    internal SourceLocation? Use => Site?.Use;
    internal SourceLocation? Target => Site?.Declarations.ElementAtOrDefault(declaration);
    internal string Revision => Rows == 0 ? report.Revision : earlier ? Commit.Parent : Commit.Id;
    internal bool Animating => Map?.Animating ?? fade.Animating;
    internal Rectangle Plot => Map?.Plot ?? camera.Bounds;
    internal string Selected => Map?.Selected ?? (Rows == 0 ? report.Selector :
        $"{Commit.Id} {Consumer.Project} {Consumer.Path} {Site?.Symbol} {Site?.Diagnostic}");

    internal string Describe()
    {
        if (Map != null) return Map.Describe();
        if (Rows == 0) return $"BOUNDARY   {report.Revision[..8]}   {(report.Diagnostics.Length == 0 ? "NO DIRECT USE" : "NO RESOLVED USE / PARTIAL")}   {Columns} COMMITS";
        string state = Change?.State.ToUpperInvariant() ?? (Commit.Available ? "NO MATCH" : "UNKNOWN");
        string where = Change == null ? "" : $"  {item + 1}/{Cell.Changes.Length}";
        return $"{(field ? "FIELD" : "SPECTRUM")}  {Commit.Date}  {Commit.Id[..8]}  {column + 1}/{Columns}  {state}{where}" +
            $"  {(earlier ? "OLD" : "NEW")} {Revision[..8]}  {gain:+0;-0;0} dB  {camera.Zoom:0.00}x" +
            (Commit.Issues == 0 ? "" : $"  PARTIAL {Commit.Issues}");
    }

    internal string[] Lines(SourceLocation site)
    {
        if (cache.TryGetValue(site.Blob, out var lines)) return lines;
        if (cache.Count >= 6) cache.Clear();
        using var input = new MemoryStream(frame.Files[site.Blob]);
        using var zip = new BrotliStream(input, CompressionMode.Decompress);
        using var text = new StreamReader(zip, Encoding.UTF8);
        return cache[site.Blob] = text.ReadToEnd().ReplaceLineEndings("\n").Split('\n');
    }

    private void Select(int r, int c, int i = 0, bool reveal = true)
    {
        row = Math.Clamp(r, 0, Rows - 1);
        column = Math.Clamp(c, 0, Columns - 1);
        item = Math.Clamp(i, 0, Math.Max(0, Cell.Changes.Length - 1));
        earlier = Change?.After == null && Change?.Before != null;
        declaration = 0;
        if (reveal) camera.Locate(Position, Lane);
    }

    internal void Key(string key)
    {
        if (Rows == 0) return;
        if (Map != null) { Map.Key(key); return; }
        switch (key)
        {
            case "f" or "s":
                if (field == (key == "f")) break;
                field = key == "f";
                camera.Locate(Position, Lane);
                break;
            case "h" or "<Left>": Select(row, column - 1); break;
            case "l" or "<Right>": Select(row, column + 1); break;
            case "j" or "<Down>": Select(row + 1, column); break;
            case "k" or "<Up>": Select(row - 1, column); break;
            case "<PageDown>": Select(row + 10, column); break;
            case "<PageUp>": Select(row - 10, column); break;
            case "n" or "N" when events.Count > 0:
                int Compare(Mark m) => (m.Column, m.Row, m.Item).CompareTo((column, row, item));
                int i = key == "n" ? events.FindIndex(m => Compare(m) > 0) : events.FindLastIndex(m => Compare(m) < 0);
                var jump = events[i < 0 ? key == "n" ? 0 : events.Count - 1 : i];
                Select(jump.Row, jump.Column, jump.Item);
                break;
            case "." or "," when Cell.Changes.Length > 0:
                int n = Cell.Changes.Length;
                Select(row, column, (item + n + (key == "." ? 1 : -1)) % n);
                break;
            case " " when Change is { Before: not null, After: not null }:
                earlier = !earlier;
                declaration = 0;
                break;
            case "d" when Site is { Declarations.Length: > 1 } s:
                declaration = (declaration + 1) % s.Declarations.Length;
                break;
            case "0" or "<Home>": camera.Fit(); break;
            case "+" or "=" or "-" or "_":
                camera.Locate(Position, Lane);
                camera.Magnify(key is "+" or "=" ? 1 : -1);
                break;
            case "[": gain = Math.Max(Recipe.MinimumGain, gain - 3); break;
            case "]": gain = Math.Min(Recipe.MaximumGain, gain + 3); break;
            case "g": gain = 0; break;
        }
    }

    private void Pick(Point pt)
    {
        camera.Pick(pt);
        int r = owners[camera.Y], c = camera.X / Units;
        int i = 0;
        double best = double.MaxValue;
        for (int j = 0; j < lanes[r][c].Length; j++)
        {
            double dx = field ? 0 : (positions[r][c][j] - camera.X) / camera.StepX;
            double dy = (lanes[r][c][j] - camera.Y) / camera.StepY;
            double distance = dx * dx + dy * dy;
            // Stacked uses share a single field mark. Keep the witness chosen
            // with '.' or ',' while the pointer traverses its band.
            if (distance < best || (field && distance == best && r == row && c == column && j == item))
            {
                best = distance;
                i = j;
            }
        }
        if (row != r || column != c || item != i) Select(r, c, i, false);
    }

    internal bool Press(Point point)
    {
        if (Rows == 0) return false;
        if (Map != null) return Map.Pick(point);
        if (list.Contains(point)) { Select(listFirst + (point.Y - list.Top) / lineHeight, column); return true; }
        if (!Plot.Contains(point)) return false;
        Pick(point);
        drag = point;
        return true;
    }

    internal bool Move(Point pt)
    {
        if (Map != null) return Map.Move(pt);
        if (Rows == 0) return false;
        if (drag is Point last)
        {
            camera.Pan(pt.X - last.X, pt.Y - last.Y);
            drag = pt;
            return true;
        }
        if (!Plot.Contains(pt)) return false;
        var previous = (row, column, item);
        Pick(pt);
        return previous != (row, column, item);
    }

    internal void Release() => drag = null;

    internal void Scroll(Point pt, bool horizontal, int delta)
    {
        if (Rows == 0) return;
        if (Map != null) { Map.Scroll(horizontal, delta); return; }
        if (list.Contains(pt)) Select(row + Math.Sign(delta), column);
        else if (Plot.Contains(pt))
        {
            if (horizontal) camera.Pan(-delta, 0);
            else camera.Magnify(-delta / 300d, pt);
        }
    }
}
