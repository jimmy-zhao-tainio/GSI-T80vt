using System.Numerics;

namespace T80.Lisp;

// Each satellite has one real, one-hop link to its hub. The angular sectors
// only allocate space; the view continues to draw the entire original graph.
internal static class NetworkFan
{
    private sealed record Star(int Hub, int[] Leaves, int Order);
    private sealed record Flower(Star[] Stars, int Size);

    internal static int[] Arrange(NetworkScene scene, Vector2[] positions, float aspect)
    {
        int n = scene.Nodes.Length;
        if (n == 0) return [];
        var adjacent = new HashSet<int>[n];
        for (int i = 0; i < n; i++) adjacent[i] = [];
        foreach (var e in scene.Links)
        {
            // An ungrouped satellite may orbit a named hub. Never assign
            // a member of one declared group to a different group.
            string a = scene.Nodes[e.From].Group, b = scene.Nodes[e.To].Group;
            if (a == b || b.Length == 0) adjacent[e.From].Add(e.To);
            if (a == b || a.Length == 0) adjacent[e.To].Add(e.From);
        }

        // Greedy cover. A score can only fall as neighbours are assigned,
        // so recheck it lazily when the candidate reaches the front.
        var ids = Enumerable.Range(0, n).OrderBy(i => scene.Nodes[i].Id, StringComparer.Ordinal).ToArray();
        var candidates = new PriorityQueue<int, (int Cost, int Rank)>();
        int rank = 0;
        foreach (int i in ids.OrderByDescending(i => adjacent[i].Count).ThenByDescending(i => scene.Nodes[i].Weight))
            candidates.Enqueue(i, (-1 - adjacent[i].Count, rank++));
        var parent = new int[n];
        Array.Fill(parent, -1);
        while (candidates.TryDequeue(out int hub, out var priority))
        {
            int gain = parent[hub] < 0 ? 1 : 0;
            foreach (int i in adjacent[hub]) if (parent[i] < 0) gain++;
            if (gain == 0) continue;
            if (gain < -priority.Cost) { candidates.Enqueue(hub, (-gain, priority.Rank)); continue; }
            // A covered candidate with remaining neighbours becomes a hub
            // in its own right. No chain of parent pointers is created.
            parent[hub] = hub;
            foreach (int i in adjacent[hub]) if (parent[i] < 0) parent[i] = hub;
        }

        var flowers = ids.GroupBy(i => parent[i])
            .Select((g, index) => new Star(g.Key, g.Where(i => i != g.Key).ToArray(), index))
            .OrderByDescending(s => s.Leaves.Length)
            .GroupBy(s => scene.Nodes[s.Hub].Group)
            .Select(g => new Flower(g.ToArray(), g.Sum(s => 1 + s.Leaves.Length)))
            .OrderByDescending(g => g.Size).ToArray();
        Pack(flowers, n, Vector2.Zero, new Vector2(Math.Clamp(aspect, .1f, 10), 1), positions);
        return parent;
    }

    // Split the longer axis near half the population. Both the group and
    // its fan sectors stay inside their allotted proportion of the field.
    private static void Pack(ReadOnlySpan<Flower> groups, int population, Vector2 corner,
        Vector2 size, Vector2[] positions)
    {
        if (groups.Length == 1)
        {
            var stars = groups[0].Stars;
            if (stars.Length > 24)
            {
                // Too many hubs for a legible central ring. Give each its
                // own cell, keeping the whole group in its original bounds.
                var cells = stars.Select(s => new Flower([s], s.Leaves.Length + 1)).ToArray();
                Pack(cells, population, corner, size, positions);
            }
            else Spread(stars, corner + size / 2, size * .47f, positions);
            return;
        }
        int cut = 1, left = groups[0].Size;
        while (cut + 1 < groups.Length && 2 * left + groups[cut].Size < population)
            left += groups[cut++].Size;
        float fraction = (float)left / population;
        Vector2 first = size.X >= size.Y ? new(size.X * fraction, size.Y) : new(size.X, size.Y * fraction);
        var offset = size.X >= size.Y ? new Vector2(first.X, 0) : new Vector2(0, first.Y);
        Pack(groups[..cut], left, corner, first, positions);
        Pack(groups[cut..], population - left, corner + offset, size - offset, positions);
    }

    private static void Spread(Star[] stars, Vector2 center, Vector2 radius, Vector2[] positions)
    {
        static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
        float total = stars.Sum(s => MathF.Sqrt(1 + s.Leaves.Length));
        float start = stars[0].Order * 2.399963f % MathF.Tau;
        foreach (var star in stars)
        {
            int n = star.Leaves.Length;
            float span = MathF.Tau * MathF.Sqrt(1 + n) / total;
            float angle = start + span / 2;
            start += span;
            float stem = stars.Length == 1 ? 0 : n == 0 ? .7f : .26f;
            Vector2 hub = stem * Direction(angle);
            positions[star.Hub] = center + radius * hub;
            if (n == 0) continue;
            // Large fans use concentric tiers. Outer arcs have more room,
            // so place more satellites there and stagger the spokes.
            int tiers = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt(n / (10 * span))));
            int placed = 0;
            for (int tier = 0; tier < tiers; tier++)
            {
                float t = (float)(tier + 1) / tiers;
                int end = tier + 1 == tiers ? n : (int)MathF.Round(n * t * (1.35f - .35f * t));
                float reach = 1 - (stars.Length == 1 ? .75f : .5f) * tier / tiers;
                float half = span / 2;
                // From the displaced hub, widen the fan exactly to the
                // two sector boundaries without crossing into its neighbours.
                float sweep = half + MathF.Asin(stem * MathF.Sin(half) / (reach - stem));
                for (int j = placed; j < end; j++)
                {
                    float u = (2 * (j - placed) + 1f + .5f * (tier % 2)) / (end - placed) - 1;
                    var p = hub + (reach - stem) * Direction(angle + sweep * u);
                    positions[star.Leaves[j]] = center + radius * p;
                }
                placed = end;
            }
        }
    }
}
