using System.Numerics;

namespace T80.Lisp;

internal enum NetworkMode { Force, Fan, Bundle, Hops }

// A reading of the visible graph. Rows in the physical model always keep
// their original indices. Only this projection contracts folded groups.
internal sealed class NetworkMap
{
    internal readonly int[] Index;
    internal readonly NetworkScene Scene;
    internal readonly Vector2[] Positions;
    internal readonly int[] Parent, Distance;
    internal readonly Vector2[] Handles;
    internal readonly int Root;
    internal readonly int Reachable;
    internal readonly List<(string Name, Vector2 Axis, int Count)> Sectors = [];

    internal NetworkMap(NetworkLayout layout, NetworkMode mode, float aspect, string? root)
    {
        var source = layout.Scene;
        var nodes = new List<NetworkNode>();
        Index = new int[source.Nodes.Length];
        for (int i = 0; i < Index.Length; i++)
        {
            var group = layout.Bodies[i].Group;
            if (group is { Closed: true } && group.First != i)
            {
                Index[i] = Index[group.First];
                continue;
            }
            Index[i] = nodes.Count;
            var node = source.Nodes[i];
            nodes.Add(group is { Closed: true } ? node with { Label = group.Name } : node);
        }
        var edges = new List<NetworkLink>();
        foreach (var e in source.Links)
            if (Index[e.From] != Index[e.To])
                edges.Add(new(Index[e.From], Index[e.To], e.Weight));
        Scene = new(nodes.ToArray(), edges.ToArray());
        Positions = new Vector2[nodes.Count];
        Parent = Distance = [];
        Handles = [];
        Root = -1;
        if (nodes.Count == 0) return;
        switch (mode)
        {
            case NetworkMode.Fan:
                Parent = NetworkFan.Arrange(Scene, Positions, aspect);
                break;
            case NetworkMode.Bundle:
                Handles = new Vector2[nodes.Count];
                ArrangeCircle(layout.Groups.Where(g => g.Closed).Select(g => g.Name).ToHashSet());
                break;
            case NetworkMode.Hops:
                Parent = new int[nodes.Count];
                Distance = new int[nodes.Count];
                int index = layout.IndexOf(root);
                Root = index >= 0 ? Index[index] : Busiest();
                Reachable = ArrangeHops();
                break;
        }
    }

    private int Busiest()
    {
        var degree = new int[Positions.Length];
        foreach (var e in Scene.Links) { degree[e.From]++; degree[e.To]++; }
        return Array.IndexOf(degree, degree.Max());
    }

    private static Vector2 Unit(float turn) =>
        new(MathF.Sin(turn * MathF.Tau), -MathF.Cos(turn * MathF.Tau));

    private void ArrangeCircle(HashSet<string> folded)
    {
        var groups = Enumerable.Range(0, Positions.Length).GroupBy(i => Scene.Nodes[i].Group).ToArray();
        // Keep the source order within each arc. Reserve a small angular
        // gap between named sectors even for very dense input.
        float gap = groups.Length <= 1 ? 0 : Math.Min(.0045f, .16f / groups.Length);
        float pitch = (1 - gap * groups.Length) / Positions.Length;
        float start = gap / 2;
        foreach (var group in groups)
        {
            float span = pitch * group.Count();
            var axis = Unit(start + span / 2);
            if (group.Key.Length > 0 && !folded.Contains(group.Key)) Sectors.Add((group.Key, axis, group.Count()));
            int k = 0;
            foreach (int i in group)
            {
                Vector2 v = Unit(start + pitch * (k++ + .5f));
                Positions[i] = v;
                // Unclassified vertices have individual handles. Otherwise
                // a large unnamed sector would imply a group where none exists.
                Handles[i] = group.Key.Length == 0 || groups.Length == 1
                    ? v : Vector2.Lerp(v, axis, .78f);
            }
            start += span + gap;
        }
    }

    private int ArrangeHops()
    {
        var neighbours = new List<int>[Positions.Length];
        for (int i = 0; i < neighbours.Length; i++) neighbours[i] = [];
        foreach (var e in Scene.Links)
        {
            neighbours[e.From].Add(e.To);
            neighbours[e.To].Add(e.From);
        }
        Array.Fill(Distance, -1);
        Array.Fill(Parent, -1);
        Distance[Root] = 0;
        var queue = new int[Positions.Length];
        int end = 1;
        queue[0] = Root;
        for (int j = 0; j < end; j++)
        {
            int i = queue[j];
            foreach (int next in neighbours[i])
            {
                if (Distance[next] >= 0) continue;
                Distance[next] = Distance[i] + 1;
                Parent[next] = i;
                queue[end++] = next;
            }
        }

        // Breadth-first order keeps siblings together. Each step outwards
        // represents one visible edge, irrespective of its weight.
        int depth = Math.Max(1, Distance[queue[end - 1]]);
        for (int first = 1; first < end;)
        {
            int d = Distance[queue[first]], last = first + 1;
            while (last < end && Distance[queue[last]] == d) last++;
            for (int j = first; j < last; j++)
                Positions[queue[j]] = Unit((j - first + .5f) / (last - first)) * (d / (float)depth);
            first = last;
        }

        // No path is a separate population, never a further hop.
        int outside = Positions.Length - end;
        int rows = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(2 * outside)));
        int rank = 0;
        for (int i = 0; i < Positions.Length; i++)
            if (Distance[i] < 0)
            {
                float step = Math.Min(.18f, 1.8f / rows);
                Positions[i] = new(1.3f + rank / rows * step,
                    (rank % rows - (Math.Min(rows, outside) - 1) * .5f) * step);
                rank++;
            }
        return end;
    }
}
