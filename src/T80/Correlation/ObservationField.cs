using T80.Analysis;

namespace T80.Correlation;

// A point is a physical evidence location. The same location can appear in
// several findings, so the inverse index retains all memberships.
internal sealed partial class ObservationField
{
    private sealed class Site(Evidence evidence, FieldLine? source)
    {
        internal readonly Evidence Evidence = evidence;
        internal readonly FieldLine? Source = source;
        internal readonly List<int> Rows = [];
        internal int X, Y;
    }

    private readonly record struct Link(int A, int B, bool Direct);
    private readonly Report report;
    private readonly Site[] sites;
    private readonly int[][] rows;
    private readonly Link[] links;
    private readonly int[] uncaptured;
    private readonly bool clipped;
    private const int Units = 65536;
    private readonly MatrixCamera graphCamera = new(Units, Units);
    internal MatrixCamera Camera => Chart ? flowCamera : PropertyView ? propertyCamera : graphCamera;
    internal int Index { get; private set; }
    internal int Count => rows.Length;
    internal int PointCount => sites.Length;
    internal int Connections => traces.Length != 0 ? traces.Length : links.Length;
    internal string Instrument => report.Instrument;
    internal string Selected => report.Rows[Index].Label;
    internal double GainDb { get; private set; }
    private int member;
    private Point? drag;
    private int Primary => rows[Index].Length > 0 ? rows[Index][member] : -1;
    private int Secondary => partner >= 0 ? partner : rows[Index].Length > 1 ? rows[Index][(member + 1) % rows[Index].Length] : -1;

    internal ObservationField(FieldReport snapshot)
    {
        report = snapshot.Report;
        if (report.Rows.Length == 0) throw new IOException("No findings");
        var originals = snapshot.Lines.ToDictionary(l => (l.Path, l.Line));
        var vertices = new List<Site>();
        var byLine = new Dictionary<(string, int), int>();
        var names = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        void Occurs(string name, int i)
        {
            if (!names.TryGetValue(name, out var group)) names[name] = group = [];
            group.Add(i);
        }

        rows = new int[report.Rows.Length][];
        uncaptured = new int[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var cells = report.Rows[i].Cells;
            var ids = new List<int>();
            var seen = new HashSet<int>();
            // A direct observation in each column precedes secondary evidence
            // such as possible helpers and nested handler bodies.
            foreach (var e in cells.SelectMany(c => c.Sites.Take(1)).Concat(cells.SelectMany(c => c.Sites.Skip(1))))
            {
                var key = (e.Path, e.Line);
                if (!byLine.TryGetValue(key, out int id))
                {
                    if (e.Line > 0 && !originals.ContainsKey(key)) { uncaptured[i]++; continue; }
                    id = vertices.Count;
                    byLine.Add(key, id);
                    var vertex = new Site(e, originals.GetValueOrDefault(key));
                    vertices.Add(vertex);
                    if (vertex.Source is { } source)
                        foreach (var name in source.Names) Occurs(name, id);
                }
                if (seen.Add(id)) { vertices[id].Rows.Add(i); ids.Add(id); }
                if (e.Line == 0 && e.Context != null) Occurs(e.Context, id);
            }
            rows[i] = ids.ToArray();
        }
        sites = [.. vertices];
        series = snapshot.Series;
        showChart = series != null;
        if (Instrument == "expect")
        {
            links = [];
            graphCamera = new(ExpectGrid.Scale, ExpectGrid.Scale);
            LoadExpectations();
            if (snapshot.Requirements is { } checks)
            {
                requirements = new ObservationField(new FieldReport(checks, []));
                showRequirements = unexpected == 0 && requirements.unexpected > 0;
            }
            return;
        }
        if (Instrument == "pair")
        {
            links = [];
            LoadTrials(0);
            return;
        }
        // Source order along X. Y is the stable fingerprint of the line
        // spelling. Identical spellings land on the same ordinate.
        int rank = 0;
        foreach (var site in sites.OrderBy(s => s.Evidence.Path, StringComparer.Ordinal).ThenBy(s => s.Evidence.Line))
        {
            site.X = Coordinate((rank++ + .5) / sites.Length);
            var text = site.Source?.Text.Trim() ?? site.Evidence.Path;
            uint h = 2166136261;
            foreach (var c in text) h = unchecked((h ^ c) * 16777619);
            h ^= h >> 16;
            h = unchecked(h * 0x7feb352d);
            h ^= h >> 15;
            site.Y = Coordinate(h / (double)uint.MaxValue);
        }
        if (Instrument == "duplicates") traces = BuildSpans();
        if (traces.Length != 0)
        {
            links = [];
            Select(0);
            return;
        }
        var edges = new Dictionary<(int, int), bool>();
        void Join(int a, int b, bool direct)
        {
            if (a == b) return;
            var key = a < b ? (a, b) : (b, a);
            if (direct) edges[key] = true;
            else edges.TryAdd(key, false);
        }
        foreach (var group in rows)
            for (int k = 1; k < group.Length; k++) Join(group[0], group[k], true);
        // Bias toward rare names. A ubiquitous spelling should not draw a
        // complete graph and obscure the much smaller families beneath it.
        foreach (var group in names.Values.Where(g => g.Count > 1).OrderBy(g => g.Count))
        {
            var set = group.Distinct().OrderBy(id => sites[id].X).ToArray();
            for (int i = 0; i < set.Length && edges.Count < 48000; i++)
                for (int k = i + 1; k < Math.Min(i + 13, set.Length); k++) Join(set[i], set[k], false);
            if (edges.Count >= 48000) { clipped = true; break; }
        }
        links = edges.Select(p => new Link(p.Key.Item1, p.Key.Item2, p.Value)).ToArray();
        int gap = report.Instrument == "procedures" ? Array.FindIndex(report.Rows,
            r => r.Cells.Any(c => c.State == "absent") && r.Cells.Any(c => c.State is "present" or "conditional")) : -1;
        Select(Math.Max(0, gap));
    }

    private static int Coordinate(double f) => (int)Math.Round((.033 + .934 * f) * (Units - 1));
    private Point Screen(int id) => new(Camera.Bounds.X + (int)((sites[id].X - Camera.Left) / Camera.StepX),
        Camera.Bounds.Y + (int)((sites[id].Y - Camera.Top) / Camera.StepY));

    private void Select(int index, int site = 0, int paired = -1, int input = -1)
    {
        partner = paired;
        focus = input;
        Index = Math.Clamp(index, firstRow, firstRow + VisibleRows - 1);
        member = Math.Max(0, site);
        if (expectGrid != null)
        {
            LocateExpectation();
            return;
        }
        if (traces.Length != 0) AimAtPair();
        else if (Chart) AimFlow();
        else if (Primary >= 0) Camera.Locate(sites[Primary].X, sites[Primary].Y);
        if (Instrument == "pair")
        {
            upper.At = lower.At = Index - firstRow;
            return;
        }
        upper = Preview(Primary);
        lower = Preview(Secondary);
    }

    internal (SourcePoint? First, SourcePoint? Second) Targets()
    {
        SourcePoint? Source(int id) => id >= 0 && sites[id].Source is { } line
            ? new(line.Path, line.Line, line.Text, default) : null;
        return (Source(Primary), Source(Secondary));
    }

    internal void Key(string key)
    {
        if (expectGrid != null && ExpectKey(key)) return;
        if (Instrument == "pair" && TrialKey(key)) return;
        switch (key)
        {
            case "v" when series != null: ChangeView(); break;
            case "n" or "j" or "<Down>": Select(firstRow + (Index - firstRow + 1) % VisibleRows); break;
            case "N" or "k" or "<Up>": Select(firstRow + (Index - firstRow + VisibleRows - 1) % VisibleRows); break;
            case "<PageDown>": Select(Index + Math.Max(1, listRows - 1)); break;
            case "<PageUp>": Select(Index - Math.Max(1, listRows - 1)); break;
            case "h" or "l" or "<Left>" or "<Right>":
                int n = rows[Index].Length;
                if (n > 1) Select(Index, (member + n + (key is "h" or "<Left>" ? -1 : 1)) % n);
                break;
            case "[": GainDb = Math.Max(Recipe.MinimumGain, GainDb - 3); break;
            case "]": GainDb = Math.Min(Recipe.MaximumGain, GainDb + 3); break;
            case "g": GainDb = 0; break;
            case "0" or "<Home>": Camera.Fit(); break;
            case "+" or "=" or " ": Camera.Magnify(1); break;
            case "-" or "_": Camera.Magnify(-1); break;
        }
    }

    private void Pick(Point pt)
    {
        if (expectGrid != null) { PickExpectation(pt); return; }
        if (Chart) { PickFlow(pt); return; }
        if (traces.Length != 0) { PickCurve(pt); return; }
        int nearest = -1;
        double best = double.MaxValue;
        for (int i = 0; i < sites.Length; i++)
        {
            var p = Screen(i);
            if (!Camera.Bounds.Contains(p)) continue;
            double dx = p.X - pt.X, dy = p.Y - pt.Y;
            if (dx * dx + dy * dy >= best) continue;
            best = dx * dx + dy * dy;
            nearest = i;
        }
        if (nearest < 0 || nearest == Primary) return;
        int row = sites[nearest].Rows.Contains(Index) ? Index : sites[nearest].Rows[0];
        Select(row, Array.IndexOf(rows[row], nearest));
    }

    internal bool Press(Point pt)
    {
        if (list.Contains(pt))
        {
            Select(listFirst + (pt.Y - list.Top) / cellHeight);
            return true;
        }
        if (!Camera.Bounds.Contains(pt)) return false;
        Pick(pt);
        drag = pt;
        return true;
    }

    internal bool Move(Point pt)
    {
        if (drag is Point last)
        {
            Camera.Pan(pt.X - last.X, pt.Y - last.Y);
            drag = pt;
            return true;
        }
        if (!Camera.Bounds.Contains(pt)) return false;
        int current = Primary, other = Secondary, old = Index, was = focus, previousMember = member;
        Pick(pt);
        return Primary != current || Secondary != other || old != Index || was != focus || previousMember != member;
    }

    internal void Release() => drag = null;

    internal void Scroll(Point pt, bool horizontal, int delta)
    {
        if (list.Contains(pt) && !horizontal && delta != 0) Select(Index + Math.Sign(delta));
        else if (Camera.Bounds.Contains(pt))
        {
            if (horizontal) Camera.Pan(-delta, 0);
            else Camera.Magnify(-delta / 300d, pt);
        }
    }
}
