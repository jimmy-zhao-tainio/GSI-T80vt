using System.Numerics;

namespace T80.Lisp;

internal sealed partial class NetworkView
{
    private Vector2[] screen = [];
    private bool[] neighbours = [];
    private readonly Dictionary<(int A, int B), float> combined = [];
    private readonly List<Rectangle> labels = [];
    private readonly ScopeBatch[] batches = new ScopeBatch[7];
    private readonly int[] count = new int[7];

    private bool[] route = [];
    internal int Crossings { get; private set; }
    private int focusedCrossings;

    private void Resize(NetworkScene scene, NetworkScene old, bool keep)
    {
        int n = scene.Nodes.Length;
        var prior = screen;
        screen = new Vector2[n];
        if (keep && prior.Length != 0)
        {
            Array.Fill(screen, origin);
            for (int i = 0; i < old.Nodes.Length; i++)
            {
                int next = Layout.IndexOf(old.Nodes[i].Id);
                if (next >= 0) screen[next] = prior[i];
            }
        }
        else transition = 1;
        route = new bool[n];
        neighbours = new bool[n];
        float[] widths = [.62f, 1, 1.45f, 2.4f, 3.8f, 6, 1.1f];
        for (int i = 0; i < batches.Length; i++)
        {
            int length = i < 2 ? scene.Links.Length : i == 6 ? 40 : n;
            var buffer = batches[i].Segments;
            if (buffer == null || buffer.Length < length) buffer = new ScopeSegment[length];
            batches[i] = new(buffer, Matrix3x2.Identity, widths[i], 1, Additive: i == 0);
        }
    }

    private void Stroke(int pen, Vector2 a, Vector2 b, float ink)
    {
        if (count[pen] == batches[pen].Segments.Length)
        {
            var storage = batches[pen].Segments;
            Array.Resize(ref storage, Math.Max(32, storage.Length * 2));
            batches[pen] = batches[pen] with { Segments = storage };
        }
        batches[pen].Segments[count[pen]++] = new(a.X, a.Y, b.X, b.Y, ink);
    }

    // A quadratic with its midpoint offset by a fraction of the chord.
    // Stable endpoint order keeps undirected links on the same side after
    // a snapshot reorders the rows. Tree edges sweep out from their parent.
    private void Arc(int pen, Vector2 start, Vector2 end, float ink, float amount, int limit)
    {
        var chord = end - start;
        var bow = new Vector2(-chord.Y, chord.X) * amount;
        // The maximum deviation per chord is |bow| / pieces^2 pixels.
        int pieces = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(bow.Length() * 5)), 1, limit);
        var prior = start;
        for (int j = 1; j < pieces; j++)
        {
            float t = (float)j / pieces;
            var next = start + t * chord + (4 * t * (1 - t)) * bow;
            Stroke(pen, prior, next, ink);
            prior = next;
        }
        Stroke(pen, prior, end, ink);
    }

    private int Representative(int i) =>
        i >= 0 && Layout.Bodies[i].Group is { Fold: 1 } group ? group.First : i;

    private void Paint(VgaSurface surface, int bar)
    {
        var scene = Layout.Scene;
        var nodes = Layout.Bodies;
        int focus = Representative(Layout.IndexOf(selected));
        Array.Clear(count);
        Array.Clear(neighbours);
        combined.Clear();
        float ease = transition * transition * (3 - 2 * transition);
        for (int i = 0; i < nodes.Length; i++)
        {
            var p = Project(map == null ? nodes[i].Projected : map.Positions[map.Index[i]]);
            screen[i] = transition < 1 ? Vector2.Lerp(departure[i], p, ease) : p;
        }
        Array.Clear(route);
        int target = focus < 0 || map == null ? -1 : map.Index[focus];
        if (mode == NetworkMode.Hops && target >= 0)
            for (int i = target; i >= 0; i = map!.Parent[i]) route[i] = true;
        // Reduce the contribution of unrelated crossings while the points travel.
        float exposure = MathF.Pow(10, displayGain / 20f) * (1 - 2.8f * ease * (1 - ease));
        float treeInk = Math.Clamp(4.6f / MathF.Sqrt(Math.Max(1, nodes.Length)), .05f, .34f);
        Crossings = focusedCrossings = 0;
        float curvature = .14f * bend * bend * (3 - 2 * bend);
        int limit = Math.Clamp(720000 / Math.Max(1, scene.Links.Length), 1, 96);
        void Line(int a, int b, float weight)
        {
            bool direct = a == focus || b == focus;
            bool? reverse = null;
            if (direct) neighbours[a] = neighbours[b] = true;
            float level = .132f;
            if (map != null)
            {
                int u = map.Index[a], v = map.Index[b];
                if (mode == NetworkMode.Bundle)
                {
                    bool local = nodes[a].Group != null && nodes[a].Group == nodes[b].Group;
                    level = local ? .021f : External ? .32f : .17f;
                }
                else
                {
                    bool spoke = map.Parent[u] == v || map.Parent[v] == u;
                    if (spoke) reverse = map.Parent[u] == v;
                    if (mode == NetworkMode.Hops)
                    {
                        direct = spoke && route[u] && route[v];
                        level = spoke ? treeInk : treeInk * .16f;
                    }
                    else level = spoke ? .38f : map.Scene.Nodes.Length <= 64 ? .16f : .045f;
                }
            }
            float factor = Math.Min(2.8f, MathF.Sqrt(weight)) * Math.Min(nodes[a].Light, nodes[b].Light);
            float ink = direct ? Math.Clamp(.88f * exposure * factor, .56f, 1)
                : Math.Min(1, level * (1 - .81f * isolation) * exposure * factor);
            if (mode == NetworkMode.Bundle) Bundle(a, b, direct, ink, ease);
            else if (curvature > 0)
            {
                if (reverse ?? string.CompareOrdinal(nodes[a].Id, nodes[b].Id) > 0) (a, b) = (b, a);
                Arc(direct ? 1 : 0, screen[a], screen[b], ink, curvature, limit);
            }
            else Stroke(direct ? 1 : 0, screen[a], screen[b], ink);
        }

        // In the folded view one weighted link represents every crossing of
        // the same pair of endpoints. Internal links vanish with the group.
        foreach (var e in scene.Links)
        {
            int a = Representative(e.From), b = Representative(e.To);
            if (External)
            {
                if (nodes[a].Group == null || nodes[b].Group == null || nodes[a].Group == nodes[b].Group) continue;
                Crossings++;
                if (a == focus || b == focus) focusedCrossings++;
            }
            if (a == b) continue;
            var group = nodes[a].Group;
            if (group?.Fold == 1 || nodes[b].Group?.Fold == 1)
            {
                var key = a < b ? (a, b) : (b, a);
                combined[key] = combined.GetValueOrDefault(key) + e.Weight;
            }
            else
            {
                float f = group != null && nodes[b].Group == group ? 1 - group.Fold : 1;
                Line(a, b, e.Weight * f * f);
            }
        }
        foreach (var (pair, weight) in combined) Line(pair.A, pair.B, weight);
        for (int i = 0; i < nodes.Length; i++)
        {
            if (Representative(i) != i) continue;
            var b = nodes[i];
            bool hub = b.Group?.Fold == 1;
            float size = MathF.Sqrt(scene.Nodes[i].Weight) * MathF.Sqrt(1 + b.Degree * .12f);
            int pen = hub || size >= 3 ? 5 : size >= 1.85f ? 4 : size >= 1.32f ? 3 : 2;
            bool prominent = i == focus || neighbours[i];
            float light = Math.Min(1, .52f + .18f * size);
            if (map != null)
            {
                int k = map.Index[i];
                if (mode == NetworkMode.Fan)
                {
                    if (map.Parent[k] == k && b.Degree > 0) pen = 5;
                    else if (!hub) pen = 3;
                }
                if (mode == NetworkMode.Bundle && !hub && nodes.Length > 240)
                    pen = b.Degree > 12 ? 4 : 2;
                if (mode == NetworkMode.Hops)
                {
                    prominent = k == map.Root || route[k];
                    if (map.Distance[k] < 0) light *= .48f;
                    if (!hub && nodes.Length > 240) pen = 2;
                    if (prominent) pen = 5;
                }
            }
            if (zoom >= 2 && pen < 5) pen++;
            if (i == focus) pen = 5;
            light = prominent ? 1 : light * (1 - .72f * isolation);
            Stroke(pen, screen[i], screen[i], light * b.Light);
        }
        if (focus >= 0)
        {
            var p = screen[focus];
            var prior = p + new Vector2(8, 0);
            for (int i = 1; i <= 32; i++)
            {
                float t = i * (MathF.Tau / 32);
                var next = p + 8 * new Vector2(MathF.Cos(t), MathF.Sin(t));
                Stroke(6, prior, next, 1);
                prior = next;
            }
        }
        for (int i = 0; i < batches.Length; i++) batches[i] = batches[i] with { Count = count[i] };
        surface.Blit(plot, renderer.RenderNetwork(plot.Size, batches));
        Annotate(surface, focus, bar);
    }

    private void Annotate(VgaSurface surface, int focus, int bar)
    {
        int cw = surface.CellWidth, ch = surface.CellHeight;
        var nodes = Layout.Bodies;
        var data = Layout.Scene.Nodes;
        labels.Clear();
        void Label(int i, int tone)
        {
            if (Representative(i) != i || labels.Count >= 64) return;
            var p = screen[i];
            if (p.X < 0 || p.X >= plot.Width || p.Y < 0 || p.Y >= plot.Height) return;
            string name = nodes[i].Group is { Fold: 1 } g ? g.Name : data[i].Label;
            int width = Math.Min(name.Length, 24) * cw;
            if (width == 0) return;
            int x = plot.X + (int)p.X, y = plot.Y + (int)p.Y;
            int gap = i == focus ? 14 : 9;
            var rect = new Rectangle(x + gap, y - ch / 2, width, ch);
            if (rect.Right > plot.Right) rect.X = x - gap - width;
            if (!plot.Contains(rect)) return;
            foreach (var other in labels)
                if (other.IntersectsWith(rect)) return;
            labels.Add(Rectangle.Inflate(rect, cw, 2));
            surface.Print(name, rect.X, rect.Y, width, tone);
        }
        if (focus >= 0) Label(focus, VgaSurface.White);
        if (map is { Root: >= 0 })
        {
            foreach (int i in Layout.Priority)
                if (route[map.Index[i]] || map.Index[i] == map.Root) Label(i, VgaSurface.White);
        }
        int threshold = zoom >= 8 ? 0 : zoom >= 4 ? 9 : 20;
        foreach (int i in Layout.Priority)
        {
            if (i == focus) continue;
            bool group = nodes[i].Group?.Fold == 1;
            bool detail = nodes.Length <= 24 || zoom >= 2 && nodes[i].Degree >= threshold;
            if (focus >= 0 && mode != NetworkMode.Hops ? neighbours[i] : group || detail)
                Label(i, group ? VgaSurface.White : VgaSurface.Dim);
        }
        if (mode == NetworkMode.Bundle && transition == 1 && zoom < 2)
            SectorLabels(surface);
        if (bar == 0) return;
        var strip = new Rectangle(plot.X, plot.Bottom, plot.Width, bar);
        surface.Fill(strip, VgaSurface.White);
        string reading = $" {nodes.Length} NODES   {Layout.Scene.Links.Length} LINKS";
        if (Layout.Groups.Length != 0) reading += $"   {Layout.Groups.Length} GROUPS";
        if (focus >= 0)
        {
            var node = data[focus];
            var b = nodes[focus];
            int adjacent = neighbours.Count(v => v) - (neighbours[focus] ? 1 : 0);
            reading = b.Group is { Fold: 1 } g
                ? $" {g.Name}   {g.Count} NODES   {adjacent} NEIGHBOURS"
                : $" {node.Label}   {b.Degree} LINKS" + (node.Group.Length == 0 ? "" : $"   {node.Group}");
        }
        if (map is { Root: >= 0 })
        {
            int target = focus < 0 ? map.Root : map.Index[focus];
            reading = $" {map.Scene.Nodes[map.Root].Label}";
            if (target != map.Root)
            {
                reading += $" > {map.Scene.Nodes[target].Label}   ";
                reading += map.Distance[target] switch { < 0 => "NO ROUTE", 1 => "1 HOP", var n => $"{n} HOPS" };
            }
            else reading += $"   {map.Reachable}/{map.Scene.Nodes.Length} REACHABLE";
            if (nodes.Length != map.Scene.Nodes.Length) reading += "   FOLDED";
        }
        else if (mode == NetworkMode.Fan && focus >= 0 && map != null)
        {
            int k = map.Index[focus];
            reading += map.Parent[k] == k ? $"   {map.Parent.Count(i => i == k) - 1} SPOKES" :
                       $"   HUB {map.Scene.Nodes[map.Parent[k]].Label}";
        }
        if (External)
        {
            reading = focus < 0 ? $" {Crossings} INTERGROUP LINKS" :
                $" {map!.Scene.Nodes[map.Index[focus]].Label}   {focusedCrossings} INTERGROUP LINKS";
        }
        reading = " " + mode.ToString().ToUpperInvariant() + "  " + reading;
        string settings = (paused ? "   HOLD" : "") + $"   {gain:+0;-0;0} dB   {zoom:0.00}x ";
        int right = Math.Min(strip.Width, settings.Length * cw);
        surface.Print(reading, strip.X, strip.Y, strip.Width - right, VgaSurface.Black, VgaSurface.White);
        surface.Print(settings, strip.Right - right, strip.Y, right, VgaSurface.Black, VgaSurface.White);
    }
}
