namespace T80.Acoustics;

// Specular image construction for convex sheets on coordinate planes.
// Trace backwards from one capsule to all sources. Each work item covers
// a continuum of directions. Only the final fold evaluates a physical ray.
// Other orientations and concave panels use the general image search.
internal sealed partial class AxialPaths
{
    private sealed record Sheet(Reflector Wall, double Coord, Extent Box, OrientedPlane[] Edges);
    private static double Get(Metres p, int i) => i == 0 ? p.X : i == 1 ? p.Y : p.Z;
    private static Metres Axis(int i, double a) => i == 0 ? new(a, 0, 0) : i == 1 ? new(0, a, 0) : new(0, 0, a);
    private static int Next(int i) => i == 2 ? 0 : i + 1;
    private const double Tol = PlaneFace.Epsilon;

    private readonly Sheet[][] stack;
    private readonly Metres[] targets;
    private readonly double range;
    private readonly Extent limits;
    private readonly PlanarWorld world;

    private AxialPaths(StudioField field, Sheet[][] planes)
    {
        stack = planes;
        world = field.World!;
        targets = field.Sources.Select(s => s.Position).ToArray();
        range = field.Duration * StudioField.C;
        // Beyond the last mirror on an axis, no other reflection can
        // change the sign of that velocity component.
        var box = Extent.Of(targets);
        for (int i = 0; i < 3; i++)
        {
            if (stack[i].Length == 0) continue;
            double lo = stack[i][0].Coord, hi = stack[i][^1].Coord;
            box = new(box.Lo + Axis(i, Math.Min(0, lo - Get(box.Lo, i))),
                    box.Hi + Axis(i, Math.Max(0, hi - Get(box.Hi, i))));
        }
        limits = box;
    }

    internal static AxialPaths? Create(StudioField field)
    {
        if (field.World is not { } w || field.Curves != null || field.Diffracting) return null;
        List<Sheet>[] axes = [[], [], []];
        foreach (var wall in w.Mirrors)
        {
            // Completely absorbing obstacles are still tested in Trace.
            if (wall.Silent(field.Materials)) continue;
            var b = wall.Bounds;
            int a = b.Lo.X == b.Hi.X ? 0 : b.Lo.Y == b.Hi.Y ? 1 : b.Lo.Z == b.Hi.Z ? 2 : -1;
            if (a < 0) return null;
            int u = Next(a), v = Next(u);
            List<Sheet> list = [];
            foreach (var face in wall.Panels)
            {
                if (!face.Convex) return null;
                var ps = face.Vertices;
                List<OrientedPlane> edges = [];
                bool rectangle = ps.Length == 4;
                for (int i = 0; i < ps.Length; i++)
                {
                    var p = ps[i]; var d = ps[(i + 1) % ps.Length] - p;
                    var n = face.Plane.Normal.Cross(d) * (1 / d.Length);
                    if (Get(d, u) != 0 && Get(d, v) != 0) rectangle = false;
                    edges.Add(new(p, n));
                }
                list.Add(new(wall, Get(b.Lo, a), face.Bounds, rectangle ? [] : edges.ToArray()));
            }
            // Merge adjacent, rectangular panels when their union is a rectangle.
            for (int i = 0; i < list.Count; i++)
                for (int j = 0; j < i; j++)
                {
                    var p = list[i]; var q = list[j];
                    if (p.Edges.Length != 0 || q.Edges.Length != 0) continue;
                    bool Join(int d, int e) => Get(p.Box.Lo, d) == Get(q.Box.Lo, d) && Get(p.Box.Hi, d) == Get(q.Box.Hi, d)
                        && Get(p.Box.Lo, e) <= Get(q.Box.Hi, e) && Get(q.Box.Lo, e) <= Get(p.Box.Hi, e);
                    if (!Join(u, v) && !Join(v, u)) continue;
                    list[j] = p with { Box = new(Extent.Of(p.Box.Lo, q.Box.Lo).Lo, Extent.Of(p.Box.Hi, q.Box.Hi).Hi) };
                    list.RemoveAt(i); i = -1; break;
                }
            axes[a].AddRange(list);
        }
        return new(field, axes.Select(l => l.OrderBy(p => p.Coord).ToArray()).ToArray());
    }

    // Every triangle covers its whole angular extent. A mirror sequence
    // appearing in more than one partition is folded and accumulated once.
    // Two different sequences with equal flight times remain distinct.
    private readonly record struct Sector(int Octant, Metres A, Metres B, Metres C);

    private static IEnumerable<Sector> Sectors(int n)
    {
        Metres Ray(int x, int y) => new(x / (double)n, y / (double)n, (n - x - y) / (double)n);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n - y; x++)
                for (int o = 0; o < 8; o++)
                {
                    yield return new(o, Ray(x, y), Ray(x + 1, y), Ray(x, y + 1));
                    if (x + y + 1 < n) yield return new(o, Ray(x + 1, y), Ray(x + 1, y + 1), Ray(x, y + 1));
                }
    }

    private int Divisions => range > 60 ? 16 : range > 20 ? 4 : 1;
    private static int Workers => Math.Min(8, Environment.ProcessorCount);

    internal HashSet<string>[] Search(Metres receiver, CancellationToken token)
    {
        var result = targets.Select(_ => new HashSet<string>()).ToArray();
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workers };
        long stored = 0;
        try
        {
            Parallel.ForEach(Sectors(Divisions).ToArray(), options, () => new Traversal(this, receiver, token),
                (part, _, work) => { work.Run(part); return work; },
                work =>
                {
                    lock (result)
                        for (int i = 0; i < targets.Length; i++)
                            foreach (string key in work.keys[i])
                                if (result[i].Add(key) && (stored += key.Length + 32) > 32_000_000)
                                    throw new IOException("Too many candidate paths. Reduce the response horizon.");
                });
        }
        catch (AggregateException error) when (error.Flatten().InnerExceptions.All(e => e is IOException))
        {
            throw new IOException(error.Flatten().InnerExceptions[0].Message, error);
        }
        return result;
    }

    // Unfolded arrival times on a given axis are independent of the order
    // of the other axes. A simultaneous edge or corner contact can be met
    // from either octant. Restore the forward trace's unique mirror order.
    private string Canonical(string key, Metres source, Metres receiver)
    {
        if (key.Length < 2) return key;
        var image = source;
        foreach (int id in key) image = world.Mirrors[id].Plane.Mirror(image);
        var ray = receiver - image;
        double length = ray.Length;
        image = source;
        double previous = -1;
        int first = 0;
        char[]? copy = null;
        for (int i = 0; i < key.Length; i++)
        {
            var plane = world.Mirrors[key[i]].Plane;
            double d = Math.Abs(plane.Normal.Dot(ray));
            if (d == 0) return key;
            double t = Math.Abs(plane.Side(image)) / d;
            if (Math.Abs(previous - t) * length > Tol) first = i;
            else if (key[i] < key[i - 1])
            {
                copy ??= key.ToCharArray();
                Array.Sort(copy, first, i - first + 1);
            }
            previous = t;
            image = plane.Mirror(image);
        }
        return copy == null ? key : new string(copy);
    }

    internal IEnumerable<SurfacePath> Fold(IEnumerable<string> sequences, Radiator source, Metres receiver,
        double seconds, CancellationToken token)
    {
        double radius = (seconds - source.Delay) * StudioField.C;
        if (radius <= 0) yield break;
        var keys = new HashSet<string>();
        foreach (var key in sequences)
        {
            token.ThrowIfCancellationRequested();
            keys.Add(Canonical(key, source.Position, receiver));
        }
        List<SurfaceHit> hits = [];
        foreach (string key in keys.OrderBy(x => x.Length).ThenBy(x => x, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            Beam beam = new(source.Position);
            foreach (int id in key) beam = new(beam, world.Mirrors[id]);
            var d = receiver - beam.Image;
            if (d.Dot(d) > radius * radius) continue;
            hits.Clear();
            if (!world.Trace(beam, receiver, hits)) continue;
            hits.Reverse();
            yield return new(beam.Image, hits.ToArray());
        }
    }

    // Inside one octant a direction is represented by d >= 0, sum(d)=1.
    // Reflection flips only a sign. All previous inequalities on the
    // magnitudes remain valid. lower[3*i+j] encloses min(d[j]/d[i]).
    private sealed class State
    {
        // o is the reflected capsule. dir contains current axis signs.
        // start remembers the first remaining sheet on that axis after
        // its last bounce. pos also skips sheets missed on this leg.
        internal readonly double[] o = new double[3];
        internal readonly int[] dir = new int[3], pos = new int[3], start = new int[3];
        internal Metres[] poly = new Metres[16];
        internal readonly double[] lower = new double[9];
        internal int count, depth, previous = -1;
        internal double before;
        internal void Fit(int n)
        {
            if (n > 8192) throw new IOException("Angular footprint too complex. Reduce the response horizon.");
            if (n > poly.Length) Array.Resize(ref poly, n * 2);
        }
        internal void Bounds()
        {
            var a = lower;
            a[1] = a[2] = a[3] = a[5] = a[6] = a[7] = double.PositiveInfinity;
            for (int j = 0; j < count; j++)
            {
                var p = poly[j];
                if (p.X > 0) { a[1] = Math.Min(a[1], p.Y / p.X); a[2] = Math.Min(a[2], p.Z / p.X); }
                if (p.Y > 0) { a[3] = Math.Min(a[3], p.X / p.Y); a[5] = Math.Min(a[5], p.Z / p.Y); }
                if (p.Z > 0) { a[6] = Math.Min(a[6], p.X / p.Z); a[7] = Math.Min(a[7], p.Y / p.Z); }
            }
        }
        internal void From(State other)
        {
            depth = other.depth; previous = other.previous; before = other.before;
            for (int i = 0; i < 3; i++) { o[i] = other.o[i]; dir[i] = other.dir[i]; pos[i] = other.pos[i]; start[i] = other.start[i]; }
            count = 0; Fit(other.count + 4);
        }
        internal void Add(Metres p)
        {
            if (count > 0 && poly[count - 1] == p) return;
            if (count == poly.Length) Fit(count+1);
            poly[count++] = p;
        }
    }
    private sealed class Traversal(AxialPaths plan, Metres source, CancellationToken token)
    {
        private readonly Sheet[][] stack = plan.stack;
        private readonly Metres[] targets = plan.targets;
        private readonly double range = plan.range;
        private readonly Extent limits = plan.limits;
        internal readonly HashSet<string>[] keys = plan.targets.Select(_ => new HashSet<string>()).ToArray();
        private long moves, stored;
        // One stack per worker. Split-off siblings share the same reflection
        // prefix, so a single path buffer suffices during depth-first traversal.
        readonly List<State> pool = [];
        int top;
        State Slot(int i)
        {
            if (i > 8192) throw new IOException("Too many angular splits. Reduce the response horizon.");
            if (i == pool.Count) pool.Add(new());
            return pool[i];
        }
        // Keep positive side, queue the other side. The current state stays on top.
        bool Cut(ref State p, Metres n, int miss)
        {
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int i = 0; i < p.count; i++)
            {
                double d = n.Dot(p.poly[i]); min = Math.Min(min, d); max = Math.Max(max, d);
            }
            // A vertex on the dividing line may acquire a few ulps of
            // negative distance. Keep the assigned side on a repeat visit.
            if (min >= -2e-14 * (1 + Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z))) return true;
            if (max < 0) return false;
            var left = Slot(top + 1); var right = Slot(top + 2);
            left.From(p); right.From(p);
            var a = p.poly[p.count - 1]; double x = n.Dot(a);
            for (int i = 0; i < p.count; i++)
            {
                var b = p.poly[i]; double y = n.Dot(b);
                if (x < 0 && y > 0 || x > 0 && y < 0)
                {
                    var cross = (a * y - b * x) * (1 / (y - x));
                    left.Add(cross); right.Add(cross);
                }
                if (y >= 0) left.Add(b);
                if (y <= 0) right.Add(b);
                a = b; x = y;
            }
            if (miss >= 0) right.pos[miss] += right.dir[miss];
            left.Bounds(); right.Bounds();
            pool[top + 2] = p; pool[top] = right; top++; p = left;
            return true;
        }
        bool Escaped(State p)
        {
            for (int i = 0; i < 3; i++)
            {
                if (i == p.previous) continue;
                double offset = p.before * p.lower[3 * p.previous + i];
                if (p.dir[i] < 0 ? p.o[i] - offset < Get(limits.Lo, i) - Tol : p.o[i] + offset > Get(limits.Hi, i) + Tol) return true;
            }
            return false;
        }

        // Reject only if every projected direction misses the sheet or
        // reaches it after the last requested sample.
        int Plane(State b, int i, out double distance)
        {
            var sheets = stack[i];
            var o = b.o; var sign = b.dir; var lo = b.lower;
            int j = Next(i), k = Next(j);
            double passed = b.previous >= 0 && b.previous != i ? b.before * lo[3 * b.previous + i] - Tol : 0;
            for (int t = b.pos[i]; (uint)t < (uint)sheets.Length; t += sign[i])
            {
                var sheet = sheets[t];
                double d = (sheet.Coord - o[i]) * sign[i];
                if (d <= 0 || d < passed) continue;
                if (d > range) break;
                var q = sheet.Box;
                double aj = (Get(q.Lo, j) - o[j]) * sign[j], bj = (Get(q.Hi, j) - o[j]) * sign[j];
                if (Math.Max(aj, bj) + Tol < d * lo[3 * i + j] || Math.Min(aj, bj) * lo[3 * j + i] > d + Tol) continue;
                double ak = (Get(q.Lo, k) - o[k]) * sign[k], bk = (Get(q.Hi, k) - o[k]) * sign[k];
                if (Math.Max(ak, bk) + Tol < d * lo[3 * i + k] || Math.Min(ak, bk) * lo[3 * k + i] > d + Tol) continue;
                if (d * d * (1 + lo[3 * i + j] * lo[3 * i + j] + lo[3 * i + k] * lo[3 * i + k]) > range * range + Tol) break;
                distance = d; return t;
            }
            distance = double.PositiveInfinity;
            return sign[i] < 0 ? -1 : sheets.Length;
        }
        readonly Reflector[] path = new Reflector[4096];
        // A receiver image and source define a single trial direction. This
        // ratio test encloses the polygon. Trace rejects any excess candidates.
        void Check(State b)
        {
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                var x = (target.X - b.o[0]) * b.dir[0];
                var y = (target.Y - b.o[1]) * b.dir[1];
                var z = (target.Z - b.o[2]) * b.dir[2];
                if (x < -Tol || y < -Tol || z < -Tol || x * x + y * y + z * z > range * range + Tol) continue;
                var l = b.lower;
                if (x * l[1] > y + Tol || x * l[2] > z + Tol || y * l[3] > x + Tol || y * l[5] > z + Tol || z * l[6] > x + Tol || z * l[7] > y + Tol) continue;
                if (keys[i].Add(string.Create(b.depth, path, (dest, seq) =>
                {
                    for (int j = 0; j < dest.Length; j++) dest[j] = (char)seq[dest.Length - 1 - j].Id;
                })) && (stored += b.depth + 32) > 16_000_000)
                    throw new IOException("Too many candidate paths. Reduce the response horizon.");
            }
        }
        internal void Run(Sector part)
        {
            top = 0;
            var root = Slot(top); root.count = 3; root.previous = -1; root.depth = 0;
            for (int i = 0; i < 3; i++)
            {
                root.o[i] = Get(source, i); root.poly[i] = i == 0 ? part.A : i == 1 ? part.B : part.C;
                root.dir[i] = (part.Octant & (1 << i)) == 0 ? 1 : -1;
                root.pos[i] = root.start[i] = root.dir[i] == 1 ? 0 : stack[i].Length - 1;
            }
            root.Bounds(); Check(root);
            Span<double> distance = stackalloc double[3];
            while (top >= 0)
            {
                if ((++moves & 4095) == 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (moves > 10_000_000_000L) throw new IOException("Reflection search too large. Reduce the response horizon.");
                }
                var p = pool[top]; var o = p.o; var sign = p.dir;
                if (p.previous >= 0 && Escaped(p)) { top--; continue; }
                int a = -1;
                for (int i = 0; i < 3; i++)
                {
                    p.pos[i] = Plane(p, i, out distance[i]);
                    if (double.IsFinite(distance[i]) && (a < 0 || distance[a] * p.lower[a * 3 + i] > distance[i])) a = i;
                }
                if (a == -1) { top--; continue; }
                // The centroid only chooses which side of a cut to visit first.
                // A plane crossed after displacement q on axis i is reached at
                // q/d[i]. Compare two crossing times by cross multiplication.
                // Both sides of a change in ordering remain in the search.
                var ray = p.poly[0];
                for (int t = 1; t < p.count; t++) ray += p.poly[t];
                for (int i = 0; i < 3; i++) if (double.IsFinite(distance[i]) && distance[a] * Get(ray, i) > distance[i] * Get(ray, a)) a = i;
                for (int i = 0; i < 3; i++)
                {
                    if (i == a || double.IsInfinity(distance[i])) continue;
                    if (distance[i] * p.lower[3 * i + a] >= distance[a]) continue;
                    if (!Cut(ref p, Axis(a, distance[i]) - Axis(i, distance[a]), -1)) throw new IOException("Ambiguous reflection order");
                }
                if (p.previous >= 0 && p.previous != a && (distance[a] + Tol) * p.lower[3 * a + p.previous] < p.before && !Cut(ref p, Axis(p.previous, distance[a] + Tol) - Axis(a, p.before), a)) { p.pos[a] += p.dir[a]; continue; }
                var sheet = stack[a][p.pos[a]];
                double tdist = distance[a];
                int b = Next(a), c = Next(b);
                bool inside = true;
                for (int it = 0; it < 2; it++)
                {
                    int j = it == 0 ? b : c;
                    double u = (Get(sheet.Box.Lo, j) - o[j]) * sign[j];
                    double v = (Get(sheet.Box.Hi, j) - o[j]) * sign[j];
                    if (Math.Min(u, v) > tdist * p.lower[3 * a + j] - Tol &&
                        !Cut(ref p, Axis(j, tdist) - Axis(a, Math.Min(u, v) - Tol), a) ||
                       (Math.Max(u, v) + Tol) * p.lower[3 * j + a] < tdist &&
                        !Cut(ref p, Axis(a, Math.Max(u, v) + Tol) - Axis(j, tdist), a))
                    { inside = false; break; }
                }
                // A convex polygon contributes one homogeneous half-space
                // per edge after substituting o + sign*d*q/d[a] for the hit.
                if (inside)
                {
                    foreach (var e in sheet.Edges)
                    {
                        var n = e.Normal;
                        double off = e.Side(new(o[0], o[1], o[2]));
                        var cut = new Metres(n.X * sign[0], n.Y * sign[1], n.Z * sign[2]) * tdist + Axis(a, off + Tol);
                        if (!Cut(ref p, cut, a)) { inside = false; break; }
                    }
                }
                if (!inside) { p.pos[a] += p.dir[a]; continue; }
                // The next reflection may bring a missed sheet back into
                // view. Only crossings of this axis reverse its traversal.
                if (p.depth == path.Length) throw new IOException("Too many reflections. Reduce the response horizon.");
                path[p.depth++] = sheet.Wall;
                p.o[a] = 2 * sheet.Coord - p.o[a]; p.previous = a; p.before = tdist;
                for (int i = 0; i < 3; i++) if (i != a) p.pos[i] = p.start[i];
                p.dir[a] *= -1; p.pos[a] += p.dir[a];
                while ((uint)p.pos[a] < (uint)stack[a].Length && stack[a][p.pos[a]].Coord == sheet.Coord) p.pos[a] += p.dir[a];
                p.start[a] = p.pos[a]; Check(p);
            }
        }
    }
}
