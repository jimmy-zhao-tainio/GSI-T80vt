using System.Numerics;

namespace T80.Lisp;

// World coordinates survive window resizes, projection changes and Lisp snapshots.
// Collapse is a projection. The members retain their relative positions and springs.
internal sealed class NetworkLayout
{
    internal sealed class Group(string name)
    {
        internal readonly string Name = name;
        internal int First, Count;
        internal Vector2 Center;
        internal bool Closed;
        internal float Fold;
    }

    internal sealed class Body(string id)
    {
        internal readonly string Id = id;
        internal Group? Group;
        internal Vector2 Position, Velocity, Force;
        internal int Degree;
        internal float Light;
        internal Vector2 Projected => Group is { Fold: > 0 } g
            ? Vector2.Lerp(Position, g.Center, g.Fold) : Position;
    }

    internal NetworkScene Scene { get; private set; } = new([], []);
    internal Body[] Bodies { get; private set; } = [];
    internal Group[] Groups { get; private set; } = [];
    internal int[] Priority { get; private set; } = [];
    internal int IndexOf(string? id) => id != null && indices.TryGetValue(id, out int i) ? i : -1;
    private readonly Dictionary<string, int> indices = new(StringComparer.Ordinal);
    private readonly NetworkCharge charge = new();
    private float[] springs = [];
    private double remainder;
    private int quiet, age;
    private const float Step = 1f / 60;
    internal bool Moving => quiet < 30 && Bodies.Length != 0;

    // Reproducible scatter, independent of the runtime's randomized string hash.
    private static Vector2 Scatter(string id)
    {
        uint h = 2166136261;
        foreach (char c in id) h = unchecked((h ^ c) * 16777619);
        h = unchecked((h ^ (h >> 16)) * 0x7feb352d);
        float angle = (h & 65535) * (MathF.Tau / 65536);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * MathF.Sqrt(.02f + (h >> 16) / 65536f);
    }

    internal void Update(NetworkScene next)
    {
        if (ReferenceEquals(Scene, next)) return;
        if (Scene.Nodes.AsSpan().SequenceEqual(next.Nodes) && Scene.Links.AsSpan().SequenceEqual(next.Links))
        {
            Scene = next;
            return;
        }
        var old = Bodies;
        bool folded = Groups.Length > 0 && Groups.All(g => g.Closed);
        var groups = Groups.ToDictionary(g => g.Name);
        var cluster = new Dictionary<string, Group>();
        var fresh = new bool[next.Nodes.Length];
        Bodies = new Body[next.Nodes.Length];
        for (int i = 0; i < Bodies.Length; i++)
        {
            var node = next.Nodes[i];
            int was = IndexOf(node.Id);
            fresh[i] = was < 0;
            var body = Bodies[i] = was < 0 ? new Body(node.Id) : old[was];
            body.Degree = 0;
            body.Group = null;
            if (node.Group.Length == 0) continue;
            if (!cluster.TryGetValue(node.Group, out var group))
            {
                if (!groups.TryGetValue(node.Group, out group))
                {
                    float angle = cluster.Count * 2.399963f;
                    float radius = MathF.Sqrt(cluster.Count);
                    group = new(node.Group)
                    {
                        Closed = folded, Fold = folded ? 1 : 0,
                        Center = new Vector2(280 * MathF.Cos(angle), 155 * MathF.Sin(angle)) * radius
                    };
                }
                group.First = i;
                group.Count = 0;
                cluster.Add(node.Group, group);
            }
            group.Count++;
            body.Group = group;
        }

        // A new member enters beside a surviving neighbour, even if its own
        // group has never been seen. Do not disturb existing positions.
        var parent = new Body?[Bodies.Length];
        foreach (var e in next.Links)
        {
            var a = Bodies[e.From];
            var b = Bodies[e.To];
            a.Degree++;
            b.Degree++;
            if (!fresh[e.From]) parent[e.To] ??= a;
            if (!fresh[e.To]) parent[e.From] ??= b;
        }
        for (int i = 0; i < Bodies.Length; i++)
            if (Bodies[i].Group is { } group && !groups.ContainsKey(group.Name) && parent[i] is { } anchor)
                group.Center = anchor.Position;
        indices.Clear();
        for (int i = 0; i < Bodies.Length; i++)
        {
            var b = Bodies[i];
            indices.Add(b.Id, i);
            if (!fresh[i]) continue;
            Vector2 offset = Scatter(b.Id);
            if (b.Group is { } arrival && old.Length > 0 && !groups.ContainsKey(arrival.Name))
                b.Position = arrival.Center + 24 * offset;
            else if (parent[i] is { } p)
                b.Position = p.Position + 20 * offset;
            else if (b.Group is { } g)
                b.Position = g.Center + 8 * MathF.Sqrt(g.Count) * offset;
            else
                b.Position = 17 * MathF.Sqrt(Bodies.Length) * offset * new Vector2(1.45f, .8f);
            b.Light = old.Length == 0 ? 1 : 0;
        }
        Scene = next;
        Groups = cluster.Values.ToArray();
        Priority = Enumerable.Range(0, Bodies.Length)
            .OrderByDescending(i => Bodies[i].Degree * Math.Sqrt(next.Nodes[i].Weight)).ToArray();
        springs = new float[next.Links.Length];
        for (int i = 0; i < springs.Length; i++)
        {
            var e = next.Links[i];
            var a = Bodies[e.From];
            var b = Bodies[e.To];
            bool bridge = a.Group != b.Group && a.Group != null && b.Group != null;
            springs[i] = (bridge ? 1.45f : 9f) * Math.Clamp(MathF.Sqrt(e.Weight), .2f, 4)
                / MathF.Sqrt(Math.Max(a.Degree, b.Degree));
        }
        Centers();
        Wake();
    }

    private void Centers()
    {
        foreach (var g in Groups) g.Center = Vector2.Zero;
        foreach (var b in Bodies)
            if (b.Group != null) b.Group.Center += b.Position;
        foreach (var g in Groups) g.Center /= g.Count;
    }

    internal void Wake() => quiet = age = 0;

    internal void Move(int index, Vector2 delta)
    {
        var target = Bodies[index];
        foreach (var b in Bodies)
            if (b == target || (target.Group is { Closed: true } && b.Group == target.Group))
            {
                b.Position += delta;
                b.Velocity = Vector2.Zero;
            }
        Centers();
        Wake();
    }

    internal bool Advance(double elapsed, bool paused, int held)
    {
        double dt = Math.Clamp(elapsed, 0, .0667);
        bool changing = false;
        foreach (var g in Groups)
        {
            float goal = g.Closed ? 1 : 0;
            if (g.Fold == goal) continue;
            g.Fold += (goal - g.Fold) * (1 - MathF.Exp(-14 * (float)dt));
            if (Math.Abs(goal - g.Fold) < .003f) g.Fold = goal;
            changing = true;
        }
        foreach (var b in Bodies)
            if (b.Light < 1)
            {
                b.Light = Math.Min(1, b.Light + (float)dt * 3);
                changing = true;
            }
        if (paused || !Moving) return changing;
        remainder += dt;
        while (remainder >= Step)
        {
            Integrate(held);
            remainder -= Step;
        }
        return true;
    }

    private void Integrate(int held)
    {
        // Cool slowly after interaction so residual approximation noise
        // does not keep a settled transcript animating indefinitely.
        float heat = Math.Clamp((720 - age++) / 360f, 0, 1);
        charge.Apply(Bodies);
        foreach (var b in Bodies)
        {
            b.Force -= b.Position * new Vector2(.84f, 2.45f);
            if (b.Group != null) b.Force += (b.Group.Center - b.Position) * 6.4f;
        }
        for (int i = 0; i < Scene.Links.Length; i++)
        {
            var edge = Scene.Links[i];
            var a = Bodies[edge.From];
            var b = Bodies[edge.To];
            Vector2 d = b.Position - a.Position;
            var f = d * (springs[i] * (1 - 22 / Math.Max(.01f, d.Length())));
            a.Force += f;
            b.Force -= f;
        }
        var anchor = held >= 0 ? Bodies[held] : null;
        float max = 0;
        foreach (var b in Bodies)
        {
            if (b == anchor || (anchor?.Group is { Closed: true } && b.Group == anchor.Group)) continue;
            b.Velocity = (b.Velocity + b.Force * (Step * heat)) * .906f;
            float speed = b.Velocity.LengthSquared();
            if (speed > 1800 * 1800) b.Velocity *= 1800 / MathF.Sqrt(speed);
            b.Position += b.Velocity * Step;
            max = Math.Max(speed, max);
        }
        Centers();
        quiet = max < .64f ? quiet + 1 : 0;
    }
}

// Barnes-Hut repulsion. Partition a reusable index array, leaving the operator's
// node order intact. Softening and the depth cap also cover coincident vertices.
internal sealed class NetworkCharge
{
    private struct Cell
    {
        internal int First, End, After;
        internal float Size2;
        internal Vector2 Center;
    }

    private Cell[] cells = [];
    private int[] order = [], scratch = [];
    private NetworkLayout.Body[] bodies = [];
    private int used;

    internal void Apply(NetworkLayout.Body[] nodes)
    {
        if (nodes.Length == 0) return;
        bodies = nodes;
        if (order.Length < nodes.Length)
        {
            order = new int[nodes.Length];
            scratch = new int[nodes.Length];
            cells = new Cell[2 * nodes.Length];
        }
        used = 0;
        var lo = nodes[0].Position;
        var hi = lo;
        for (int i = 0; i < nodes.Length; i++)
        {
            order[i] = i;
            lo = Vector2.Min(lo, nodes[i].Position);
            hi = Vector2.Max(hi, nodes[i].Position);
        }
        var span = hi - lo;
        Build(0, nodes.Length, (lo + hi) / 2, Math.Max(span.X, span.Y), 0);
        foreach (var b in nodes)
        {
            var force = Vector2.Zero;
            for (int j = 0; j < used;)
            {
                ref var cell = ref cells[j];
                Vector2 d = b.Position - cell.Center;
                float r2 = d.LengthSquared();
                if (r2 > cell.Size2 * 1.25f)
                {
                    force += d * ((cell.End - cell.First) / (r2 + 16));
                    j = cell.After;
                }
                else
                {
                    if (cell.After == j + 1)
                        for (int k = cell.First; k < cell.End; k++)
                        {
                            var v = b.Position - nodes[order[k]].Position;
                            force += v / (v.LengthSquared() + 16);
                        }
                    j++;
                }
            }
            b.Force = force * 960;
        }
    }

    private void Build(int start, int end, Vector2 center, float size, int depth)
    {
        if (used == cells.Length) Array.Resize(ref cells, used * 2);
        int index = used++;
        Vector2 sum = Vector2.Zero;
        Span<int> counts = stackalloc int[4];
        counts.Clear();
        for (int i = start; i < end; i++)
        {
            var p = bodies[order[i]].Position;
            sum += p;
            counts[Quadrant(p, center)]++;
        }
        if (end - start > 5 && depth < 14 && size > .1f)
        {
            Span<int> offsets = stackalloc int[4];
            offsets[0] = start;
            for (int q = 1; q < 4; q++) offsets[q] = offsets[q - 1] + counts[q - 1];
            for (int i = start; i < end; i++)
            {
                int id = order[i];
                scratch[offsets[Quadrant(bodies[id].Position, center)]++] = id;
            }
            Array.Copy(scratch, start, order, start, end - start);
            for (int q = 0; q < 4; q++)
                if (counts[q] != 0)
                {
                    var offset = new Vector2((q & 1) == 0 ? -1 : 1, (q & 2) == 0 ? -1 : 1);
                    Build(offsets[q] - counts[q], offsets[q], center + offset * (size * .25f), size / 2, depth + 1);
                }
        }
        cells[index] = new Cell { First = start, End = end, After = used,
            Size2 = size * size, Center = sum / (end - start) };
    }

    private static int Quadrant(Vector2 p, Vector2 center) =>
        (p.X >= center.X ? 1 : 0) + (p.Y >= center.Y ? 2 : 0);
}
