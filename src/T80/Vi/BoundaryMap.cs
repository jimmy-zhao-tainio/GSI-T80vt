using T80.Analysis;
using T80.Correlation;
using T80.Lisp;
using static T80.VgaSurface;

namespace T80.Vi;

// Lisp supplies the relationships. Vi only lays them out, picks an endpoint
// and resolves it against the immutable comparison that owns the site IDs.
internal sealed class BoundaryMap
{
    private readonly BoundarySite[] sites;
    private readonly BoundaryColumn commit;
    private readonly BoundaryLinks[] all;
    private BoundaryLinks[] rows;
    private readonly PlotFade fade = new();
    private readonly MatrixCamera camera = new(1, 1);
    private int[] pixels = [];
    private readonly Dictionary<int, float> peerPositions = [];
    private int at, old, other, first, cellHeight, files, links, same, names;
    private bool peerSide;
    private double gain;
    private Rectangle list;
    private (Size Size, int At, int Old, int Other, bool Peer, double Gain) rendered;

    internal BoundaryMap(BoundarySite[] sources, BoundaryColumn column, BoundaryLinks[] entries, int selected,
        BoundaryMap? previous = null)
    {
        sites = sources;
        commit = column;
        rows = all = entries;
        at = Math.Max(0, Array.FindIndex(rows, r => r.Site == selected));
        if (previous != null)
        {
            gain = previous.gain;
            if (previous.Site == Site)
            {
                if (previous.Prior is int p) old = Math.Max(0, Array.IndexOf(Here.Prior, p));
                if (previous.Peer is int q) other = Math.Max(0, Array.IndexOf(Here.Peers, q));
                peerSide = previous.ShowPeer;
            }
        }
        Layout();
    }

    private BoundaryLinks Here => rows[at];
    internal int Site => Here.Site;
    internal int? Prior => Here.Prior.Length == 0 ? null : Here.Prior[old];
    internal int? Peer => Here.Peers.Length == 0 ? null : Here.Peers[other];
    internal IEnumerable<int> Selection => rows.Select(r => r.Site);
    private bool ShowPeer => Peer != null && (peerSide || Prior == null);
    internal HistoricalSite X => new(commit.Id, sites[Site].Use);
    internal HistoricalSite? Y => ShowPeer ? new(commit.Id, sites[Peer!.Value].Use) :
        Prior is int id ? new(commit.Parent, sites[id].Use) : null;
    internal Rectangle Plot => camera.Bounds;
    internal bool Animating => fade.Animating;
    private bool Isolated => rows != all;

    private void Layout()
    {
        // One terminal per unique peer, in source order within its file.
        // Leave an empty pitch between files, even if a peer has many links.
        peerPositions.Clear();
        int slot = 0;
        var groups = rows.SelectMany(r => r.Peers).Distinct().GroupBy(i => sites[i].Use.Path)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        files = 0;
        foreach (var group in groups)
        {
            if (files++ > 0) slot++;
            foreach (int id in group.OrderBy(i => sites[i].Use.Line).ThenBy(i => sites[i].Use.Column))
                peerPositions.Add(id, slot++ + .5f);
        }
        foreach (var id in peerPositions.Keys) peerPositions[id] /= slot;
        links = rows.Sum(r => r.Peers.Length);
        names = rows.Count(r => r.NameOnly);
        same = rows.Count(r => !r.NameOnly && r.Prior.Length > 0);
        rendered = default;
        fade.Reset();
    }

    private void Select(int index)
    {
        at = Math.Clamp(index, 0, rows.Length - 1);
        old = other = 0;
        peerSide = false;
    }

    internal void Key(string key)
    {
        switch (key)
        {
            case "j" or "<Down>": Select(at + 1); break;
            case "k" or "<Up>": Select(at - 1); break;
            case "<Home>": Select(0); break;
            case "<End>" or "G": Select(rows.Length - 1); break;
            case " ":
                var anchor = Here;
                var caller = sites[Site].Caller;
                rows = Isolated ? all : [.. all.Where(r => sites[r.Site].Caller == caller)];
                at = Array.IndexOf(rows, anchor);
                Layout();
                break;
            case "<PageUp>" or "<PageDown>" or "." or "," when Prior != null:
                int n = Here.Prior.Length;
                old = (old + (key is "<PageUp>" or "," ? -1 : 1) + n) % n;
                peerSide = false;
                break;
            case "h" or "l" or "<Left>" or "<Right>" when Peer != null:
                int count = Here.Peers.Length;
                other = (other + (key is "h" or "<Left>" ? -1 : 1) + count) % count;
                peerSide = true;
                break;
            case "<Tab>": peerSide = !ShowPeer; break;
            case "[": gain = Math.Max(Recipe.MinimumGain, gain - 3); break;
            case "]": gain = Math.Min(Recipe.MaximumGain, gain + 3); break;
            case "g": gain = 0; break;
        }
    }

    internal void Scroll(bool horizontal, int delta)
    {
        if (delta != 0) Key(horizontal ? delta < 0 ? "h" : "l" : delta < 0 ? "k" : "j");
    }

    private float Left => Math.Min(14, Plot.Width * .06f);
    private float Middle => Plot.Width * .46f;
    private float Right => Plot.Width - Left;
    private float YAt(float fraction) => 8 + (Plot.Height - 16) * fraction;
    private float RowY(int index) => YAt((index + .5f) / rows.Length);
    private float PriorY(int id)
    {
        var loc = sites[id].Use;
        return YAt((loc.Line - .5f) / Math.Max(loc.Line, loc.LineCount));
    }

    internal bool Move(Point pt)
    {
        if (!Plot.Contains(pt)) return false;
        var before = (at, old, other, ShowPeer);
        return Pick(pt) && before != (at, old, other, ShowPeer);
    }

    internal bool Pick(Point pt)
    {
        if (list.Contains(pt)) { Select(first + (pt.Y - list.Top) / cellHeight); return true; }
        if (!Plot.Contains(pt) || Plot.Height <= 16) return false;
        float x = pt.X - Plot.Left, y = pt.Y - Plot.Top;
        bool peer = x > Middle;
        float u = peer ? (x - Middle) / (Right - Middle) : (Middle - x) / (Middle - Left);
        if (u < .09f)
        {
            int next = Math.Clamp((int)((y - 8) * rows.Length / (Plot.Height - 16)), 0, rows.Length - 1);
            if (next != at) Select(next);
            return true;
        }

        // Invert the horizontal cubic used by the renderer. Resolve a shared
        // endpoint in favour of the current row.
        float lo = 0, hi = 1;
        for (int step = 0; step < 13; step++)
        {
            float t = (lo + hi) / 2;
            if (t * (1.5f + t * (t - 1.5f)) < u) lo = t;
            else hi = t;
        }
        float blend = lo * lo * (3 - 2 * lo);
        int hit = -1, index = 0;
        float best = float.MaxValue;
        for (int i = 0; i < rows.Length; i++)
        {
            var ends = peer ? rows[i].Peers : rows[i].Prior;
            for (int j = 0; j < ends.Length; j++)
            {
                float dest = peer ? YAt(peerPositions[ends[j]]) : PriorY(ends[j]);
                float distance = Math.Abs(y - (RowY(i) * (1 - blend) + dest * blend));
                if (distance + (i == at ? -.01f : 0) >= best) continue;
                best = distance;
                hit = i;
                index = j;
            }
        }
        if (hit < 0 || best > 9) return false;
        if (at != hit) Select(hit);
        peerSide = peer;
        if (peer) other = index; else old = index;
        return true;
    }

    internal string Selected => $"{commit.Id} {X.Use.Path} {sites[Site].Symbol} {sites[Site].Diagnostic}";

    internal string Describe() =>
        $"SEMANTIC  {commit.Id[..8]}  {at + 1}/{rows.Length}  {same} SAME  {names} NAME  {rows.Length - names - same} UNSEEN" +
        $"  {links} LINKS  {files} FILES  {gain:+0;-0;0} dB" + (commit.Issues == 0 ? "" : $"  PARTIAL {commit.Issues}");

    private static string Short(string symbol)
    {
        var name = symbol.Split('(')[0];
        return name[(name.LastIndexOf('.') + 1)..];
    }

    internal void Draw(VgaSurface font, Rectangle area, Func<SourceLocation, string[]> lines, long? ticks)
    {
        int w = font.CellWidth, h = cellHeight = font.CellHeight;
        int width = Math.Min(area.Width / 2, Math.Max(area.Width / 3, area.Width - w * 46));
        int left = area.X + width + w, right = area.Right - left;
        camera.Place(new(area.X, area.Y, width, area.Height));
        fade.Begin(camera, Isolated ? 1 : 0, gain, pixels, (at, ShowPeer ? ~other : old), ticks);
        Render();
        fade.Blit(font, Plot, pixels);
        int available = area.Height / h;
        int count = Math.Min(rows.Length, Math.Max(1, available / 3));
        first = Math.Clamp(at - count / 2, 0, rows.Length - count);
        list = new(left, area.Y, right, count * h);
        fade.Highlight('L', list.Y + (at - first) * h);
        int y = list.Top;
        for (int i = first; i < first + count; i++, y += h)
        {
            var row = rows[i];
            var site = sites[row.Site];
            int paper = fade.Paper('L', y);
            if (paper != Black) font.Fill(new(left, y, right, h), paper);
            string label = $"{site.Use.Line,4} {Short(site.Symbol)}";
            string state = row.NameOnly ? "NAME" : row.Prior.Length == 0 ? "UNSEEN" : "SAME";
            string measure = $"{state,6} {row.Peers.Length,3}";
            int span = right >= 25 * w ? w * measure.Length : 0;
            font.Print(label, left, y, right - span, i == at ? Black : White, paper);
            if (span > 0) font.Print(measure, area.Right - span, y, span, i == at ? Black : Dim, paper);
        }
        int remain = available - count;
        void Note(string line)
        {
            font.Print(line, left, y, right, Dim);
            y += h;
            remain--;
        }
        if (remain >= 6)
        {
            string earlier = $"PRIOR {(Prior == null ? 0 : old + 1)}/{Here.Prior.Length}";
            string peer = $"PEER {(Peer == null ? 0 : other + 1)}/{Here.Peers.Length}";
            Note($"{(Isolated ? "CALLER  " : "")}{Short(sites[Site].Caller)}   {earlier}   {peer}");
        }
        if (remain < 1) return;
        int top = Y == null || remain < 4 ? remain : remain / 2;
        Excerpt(X, 'X', top);
        if (Y is { } target && remain > top) Excerpt(target, 'Y', remain - top);

        void Excerpt(HistoricalSite endpoint, char axis, int height)
        {
            var loc = endpoint.Use;
            var source = lines(loc);
            int i = loc.Line - 1, start = Math.Max(0, i - height);
            SourcePoint[] points = [.. Enumerable.Range(start, Math.Min(source.Length, i + height) - start)
                .Select(k => new SourcePoint(loc.Path, k + 1, source[k], default))];
            CorrelationView.Excerpt(font, new(left, y, right, height * h), axis, loc.Path, points, i - start, fade,
                endpoint.Revision[..8]);
            y += height * h;
        }
    }

    private void Render()
    {
        var state = (Plot.Size, at, old, other, ShowPeer, gain);
        if (state == rendered) return;
        float exposure = MathF.Pow(10, (float)gain / 20);
        List<float> wires = [], bright = [], points = [], marks = [];
        void Trace(float x0, float y0, float x1, float y1, bool chosen, float ink)
        {
            float mid = (x0 + x1) / 2;
            var target = chosen ? bright : wires;
            target.AddRange([ScopeCommand.Cubic, x0, y0, mid, y0, mid, y1, x1, y1, chosen ? 1 : Math.Min(1, ink * exposure)]);
        }
        void Ring(float x, float y, float radius) =>
            marks.AddRange([ScopeCommand.Arc, x, y, radius, 0, MathF.Tau, 1]);
        void Line(float a, float b, float c, float d, float ink = 1) =>
            marks.AddRange([ScopeCommand.Line, a, b, c, d, ink]);

        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            float y = RowY(i);
            bool active = i == at;
            foreach (int id in row.Prior)
            {
                float dest = PriorY(id);
                bool chosen = active && !ShowPeer && id == Prior;
                if (!row.NameOnly) Trace(Left, dest, Middle, y, chosen, active ? .7f : .45f);
                Line(Left - 7, dest, Left, dest, active ? 1 : .55f);
                if (chosen) Ring(Left, dest, 5);
            }
            foreach (int id in row.Peers)
            {
                float dest = YAt(peerPositions[id]);
                bool chosen = active && ShowPeer && id == Peer;
                Trace(Middle, y, Right, dest, chosen, active ? .72f : .31f);
                Line(Right, dest, Right + 5, dest, active ? 1 : .5f);
                if (chosen) Ring(Right, dest, 5);
            }

            float x = Middle;
            if (row.NameOnly) Ring(x, y, 4);
            else if (row.Prior.Length == 0)
            {
                Line(x - 5, y, x, y - 5); Line(x, y - 5, x + 5, y);
                Line(x + 5, y, x, y + 5); Line(x, y + 5, x - 5, y);
            }
            else points.AddRange([ScopeCommand.Dot, x, y, active ? 1 : .9f]);
            if (active)
            {
                Line(x - 12, y, x - 5, y); Line(x + 5, y, x + 12, y);
                Line(x, y - 11, x, y - 5); Line(x, y + 5, x, y + 11);
            }
        }
        var scene = new Lisp.Panel("scope", Width: Plot.Width, Height: Plot.Height, Layers:
            [new([.. wires], Width: 1), new([.. bright], Width: 1.65f),
             new([.. points], Width: 4), new([.. marks], Width: 1.2f)]);
        using var renderer = new ScopeRenderer(software: true);
        var ink = renderer.Render(scene, Plot.Size, 0);
        if (pixels.Length != ink.Length) pixels = new int[ink.Length];
        for (int j = 0; j < ink.Length; j++) pixels[j] = Black | ink[j] * 0x10101;
        rendered = state;
    }
}
