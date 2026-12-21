using T80.Analysis;

namespace T80.Correlation;

// Each finding keeps its evidence sites in navigation order.
internal sealed partial class ObservationField
{
    private sealed record Site(Evidence Evidence, FieldLine? Source);
    private readonly Report report;
    private readonly Site[] sites;
    private readonly int[][] rows;
    private readonly int[] uncaptured;
    private const int Units = 65536;
    private readonly MatrixCamera graphCamera = new(Units, Units);
    internal MatrixCamera Camera => Chart ? flowCamera : PropertyView ? propertyCamera : graphCamera;
    internal int Index { get; private set; }
    internal int Count => rows.Length;
    internal int PointCount => sites.Length;
    internal int Connections => traces.Length;
    internal bool HasPlot => expectGrid != null || traces.Length != 0 || Chart;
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
        var evidence = new List<Site>();
        var byLine = new Dictionary<(string, int), int>();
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
                    id = evidence.Count;
                    byLine.Add(key, id);
                    evidence.Add(new Site(e, originals.GetValueOrDefault(key)));
                }
                if (seen.Add(id)) ids.Add(id);
            }
            rows[i] = ids.ToArray();
        }
        sites = [.. evidence];
        series = snapshot.Series;
        showChart = series != null;
        if (Instrument == "expect")
        {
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
            LoadTrials(0);
            return;
        }
        if (Instrument == "duplicates") traces = BuildSpans();
        int gap = report.Instrument == "procedures" ? Array.FindIndex(report.Rows,
            r => r.Cells.Any(c => c.State == "absent") && r.Cells.Any(c => c.State is "present" or "conditional")) : -1;
        Select(Math.Max(0, gap));
    }

    private void Select(int index, int site = 0, int paired = -1, int input = -1)
    {
        partner = paired;
        focus = input;
        Index = Instrument == "pair" ? Math.Clamp(index, firstRow, firstRow + trialCount - 1) : Math.Clamp(index, 0, Count - 1);
        member = Math.Max(0, site);
        if (expectGrid != null)
        {
            LocateExpectation();
            return;
        }
        if (Instrument == "pair") return;
        if (traces.Length != 0) AimAtPair();
        else if (Chart) AimFlow();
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
        if (Instrument == "pair") { TrialKey(key); return; }
        switch (key)
        {
            case "v" when HasFlow: ChangeView(); break;
            case "n" or "j" or "<Down>": Select((Index + 1) % Count); break;
            case "N" or "k" or "<Up>": Select((Index + Count - 1) % Count); break;
            case "<PageDown>": Select(Index + Math.Max(1, listRows - 1)); break;
            case "<PageUp>": Select(Index - Math.Max(1, listRows - 1)); break;
            case "h" or "l" or "<Left>" or "<Right>":
                int n = rows[Index].Length;
                if (n > 1) Select(Index, (member + n + (key is "h" or "<Left>" ? -1 : 1)) % n);
                break;
            case "<Home>" when !HasPlot: Select(0); break;
            case "<End>" when !HasPlot: Select(Count - 1); break;
            case var _ when !HasPlot: return;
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
        PickCurve(pt);
    }

    internal bool Press(Point pt)
    {
        if (Instrument == "pair") return TrialPress(pt);
        if (list.Contains(pt))
        {
            Select(listFirst + (pt.Y - list.Top) / cellHeight);
            return true;
        }
        if (!HasPlot || !Camera.Bounds.Contains(pt)) return false;
        Pick(pt);
        drag = pt;
        return true;
    }

    internal bool Move(Point pt)
    {
        if (Instrument == "pair") return TrialMove(pt);
        if (drag is Point last && HasPlot)
        {
            Camera.Pan(pt.X - last.X, pt.Y - last.Y);
            drag = pt;
            return true;
        }
        if (!HasPlot || !Camera.Bounds.Contains(pt)) return false;
        int current = Primary, other = Secondary, old = Index, was = focus, previousMember = member;
        Pick(pt);
        return Primary != current || Secondary != other || old != Index || was != focus || previousMember != member;
    }

    internal void Release() => drag = null;

    internal void Scroll(Point pt, bool horizontal, int delta)
    {
        if (Instrument == "pair") { TrialScroll(pt, horizontal, delta); return; }
        if (list.Contains(pt) && !horizontal && delta != 0) Select(Index + Math.Sign(delta));
        else if (HasPlot && Camera.Bounds.Contains(pt))
        {
            if (horizontal) Camera.Pan(-delta, 0);
            else Camera.Magnify(-delta / 300d, pt);
        }
    }
}
