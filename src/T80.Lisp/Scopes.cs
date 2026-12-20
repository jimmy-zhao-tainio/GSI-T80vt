using DotCL;
using System.Numerics;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Each dynamic drawing context owns its recorder, including when a live
// callback constructs a scope while painting another one. Only the finished
// arrays and the independent layer settings cross the worker boundary.
internal static class Scopes
{
    private const float Extent = 10_000_000;
    private const int MaxCommands = 131_072;

    // Charge an instance even if the same geometry or panel is used twice.
    // Apply this both while building individual scopes and to the final tree.
    internal sealed class Budget
    {
        private int layers, commands, floats;

        internal void Layer()
        {
            if (++layers > 64) throw new InvalidOperationException("Scope layer limit exceeded.");
        }

        internal void Add(int count, int size)
        {
            if ((commands += count) > MaxCommands || (floats += size) > 1_048_576)
                throw new InvalidOperationException("Scope command limit exceeded.");
        }

        internal int Measure(ScopeLayer[] layers)
        {
            int bytes = 0;
            foreach (var layer in layers)
            {
                Layer();
                var path = layer.Commands;
                int count = 0;
                for (int i = 0; i < path.Length; count++)
                    i += ScopeCommand.Length(path[i]);
                Add(count, path.Length);
                bytes += sizeof(float) * path.Length;
            }
            return bytes;
        }
    }

    private sealed record Geometry(float[] Commands, int Count);

    private sealed class Recorder(Budget budget, Geometry? cached = null)
    {
        private readonly List<float> commands = [];
        private int count;

        internal void Write(ReadOnlySpan<float> values)
        {
            if (cached != null) throw new InvalidOperationException("Cannot draw into cached geometry.");
            budget.Add(1, values.Length);
            commands.AddRange(values);
            count++;
        }

        internal void Line(Vector2 a, Vector2 b, float ink) => Write([ScopeCommand.Line, a.X, a.Y, b.X, b.Y, ink]);
        internal void Point(Vector2 p, float ink) => Write([ScopeCommand.Dot, p.X, p.Y, ink]);
        internal Geometry Finish() => cached ?? new Geometry(commands.ToArray(), count);
    }

    private sealed class Frame(int width, int height, string name)
    {
        private readonly Budget budget = new();
        private readonly List<(ScopeLayer Style, Recorder Path)> layers = [];
        private Recorder? direct;
        private readonly List<ScopeLabel> labels = [];

        private readonly List<ScopeFill> fills = [];

        internal void Fill(object? points, float ink, float? alpha)
        {
            var path = new List<float>();
            foreach (var item in Sequence(points, MaxCommands))
            {
                var point = Position(item);
                path.Add(point.X);
                path.Add(point.Y);
            }
            if (path.Count < 6) throw new ArgumentException("Expected at least three polygon vertices.");
            budget.Add(path.Count / 2, path.Count);
            fills.Add(new(path.ToArray(), ink, alpha));
        }

        internal void Label(ScopeLabel label)
        {
            if (labels.Count >= 128) throw new ArgumentException("Scope label limit exceeded.");
            labels.Add(label);
        }

        // A run of primitives outside explicit layers uses the default pen.
        // Start a new run after a layer to preserve the original paint order.
        internal Recorder Direct => direct ??= Layer(new ScopeLayer([]), null);

        internal Recorder Layer(ScopeLayer style, Geometry? geometry)
        {
            if (style.Deflect != null && layers.Count != 0)
                throw new ArgumentException("Only the first scope layer can be deflected.");
            budget.Layer();
            if (geometry != null) budget.Add(geometry.Count, geometry.Commands.Length);
            var path = new Recorder(budget, geometry);
            layers.Add((style, path));
            direct = null;
            return path;
        }

        internal Panel Finish() => new("scope", Width: width, Height: height, Name: name,
            Labels: labels.Count == 0 ? null : labels.ToArray(),
            Fills: fills.Count == 0 ? null : fills.ToArray(),
            Layers: layers.Select(p => p.Style with { Commands = p.Path.Finish().Commands }).ToArray());
    }

    private static Recorder Pen(object? target) => target switch
    {
        Frame frame => frame.Direct,
        Recorder path => path,
        _ => throw new ArgumentException("Expected a scope, layer or geometry.")
    };

    private static int Dimension(object? value) => value switch
    {
        int n when n is >= 1 and <= 4096 => n,
        long n when n is >= 1 and <= 4096 => (int)n,
        _ => throw new ArgumentException("Scope dimensions must be integers from 1 to 4096.")
    };

    // DotCL converts ratios to doubles. Complex components and vector items
    // still arrive as Lisp numbers, so convert them through the same bridge.
    private static float Scalar(object? value, double min = -Extent, double max = Extent)
    {
        if (value is int or long or float or double)
        {
            double n = Convert.ToDouble(value);
            if (n >= min && n <= max) return (float)n;
        }
        throw new ArgumentException($"Expected a real number in [{min}, {max}].");
    }

    private static float Ink(object? value) => Scalar(value, 0, 255) / 255f;

    // Stream the sequence rather than materializing an arbitrarily large
    // list (or following a circular one forever).
    private static IEnumerable<object?> Sequence(object? value, int limit)
    {
        if (value is LispVector v)
        {
            if (v.Length > limit) throw new ArgumentException("Scope sequence too long.");
            for (int i = 0; i < v.Length; i++) yield return ToClr(v[i]);
            yield break;
        }
        while (value is Cons cell)
        {
            if (--limit < 0) throw new ArgumentException("Scope sequence too long.");
            yield return ToClr(cell.Car);
            value = cell.Cdr;
        }
        if (value is not (null or Nil)) throw new ArgumentException("Expected a list or vector.");
    }

    private static Vector2 Position(object? value)
    {
        if (value is DoubleComplex d)
            return new(Scalar(d.RealValue), Scalar(d.ImagValue));
        if (value is BoxedComplex z)
            return new(Scalar(ToClr(z.Real)), Scalar(ToClr(z.Imaginary)));
        if (value is Cons or LispVector)
        {
            var pair = Sequence(value, 2).ToArray();
            if (pair.Length != 2) throw new ArgumentException("Expected an (x y) pair.");
            return new(Scalar(pair[0]), Scalar(pair[1]));
        }
        // Common Lisp canonicalizes #C(x 0) to x for rational components.
        return new(Scalar(value), 0);
    }

    private static float[]? Transform(object? value)
    {
        if (value == null) return null;
        var m = Sequence(value, 6).Select(n => Scalar(n)).ToArray();
        return m.Length == 6 ? m : throw new ArgumentException("Expected six affine coefficients.");
    }

    private static Deflector[]? Deflectors(object? value)
    {
        if (value == null) return null;
        var points = Sequence(value, 8).Select(item =>
        {
            var args = Sequence(item, 4).ToArray();
            if (args.Length is not (2 or 4))
                throw new ArgumentException("Expected (point strength) or (point strength spin pivot).");
            var point = Position(args[0]);
            var pivot = args.Length == 4 ? Position(args[3]) : Vector2.Zero;
            return new Deflector(point.X, point.Y, Scalar(args[1]),
                args.Length == 4 ? Scalar(args[2], -1000, 1000) : 0, pivot.X, pivot.Y);
        }).ToArray();
        return points.Length == 0 ? null : points;
    }

    public static void RegisterDrawing()
    {
        Register("%scope", a => new Frame(Dimension(a[0]), Dimension(a[1]),
            a[2] is string { Length: <= 256 } name && !name.Any(char.IsControl) ? name :
                throw new ArgumentException("Expected a scope name up to 256 characters.")));
        Register("%scope-finish", a => ((Frame)a[0]!).Finish());
        Register("%geometry", _ => new Recorder(new Budget()));
        Register("%geometry-finish", a => ((Recorder)a[0]!).Finish());
        Register("%layer", a =>
        {
            if (a[0] is not Frame frame) throw new ArgumentException("A layer must be inside a scope.");
            var pivot = Position(a[5]);
            if (a[6] is not (null or Geometry)) throw new ArgumentException("Expected cached geometry.");
            return frame.Layer(new ScopeLayer([], Scalar(a[1], 0, 1), Scalar(a[2], 0.125, 128),
                Transform(a[3]), Scalar(a[4], -1000, 1000), pivot.X, pivot.Y,
                Deflect: Deflectors(a[7])), (Geometry?)a[6]);
        });
        Register("%scope-fill", a =>
        {
            if (a[0] is not Frame frame) throw new ArgumentException("Place fills directly inside a scope.");
            frame.Fill(a[1], Ink(a[2]), a[3] == null ? null : Scalar(a[3], 0, 1));
            return null;
        });
        Register("%scope-label", a =>
        {
            if (a[0] is not Frame frame) throw new ArgumentException("Place labels directly inside a scope.");
            if (a[3] is not string { Length: <= 256 } label || label.Any(char.IsControl))
                throw new ArgumentException("Expected a scope label up to 256 characters.");
            frame.Label(new(Scalar(a[1]), Scalar(a[2]), label, (int)Scalar(a[4], 0, 2), (int)Scalar(a[5], 0, 255), (int)Scalar(a[6], 0, 255)));
            return null;
        });
        Register("%scope-line", a =>
        {
            Pen(a[0]).Line(new(Scalar(a[1]), Scalar(a[2])), new(Scalar(a[3]), Scalar(a[4])), Ink(a[5]));
            return null;
        });
        Register("%scope-dot", a =>
        {
            Pen(a[0]).Point(new(Scalar(a[1]), Scalar(a[2])), Ink(a[3]));
            return null;
        });
        Register("%segment", a => { Pen(a[0]).Line(Position(a[1]), Position(a[2]), Ink(a[3])); return null; });
        Register("%point", a => { Pen(a[0]).Point(Position(a[1]), Ink(a[2])); return null; });
        Register("%arc", a =>
        {
            var p = Position(a[1]);
            const double turn = Math.Tau + 1e-6;
            Pen(a[0]).Write([ScopeCommand.Arc, p.X, p.Y, Scalar(a[2], 0), Scalar(a[3]), Scalar(a[4], -turn, turn), Ink(a[5])]);
            return null;
        });
        Register("%cubic", a =>
        {
            var p = Position(a[1]);
            var q = Position(a[2]);
            var r = Position(a[3]);
            var s = Position(a[4]);
            Pen(a[0]).Write([ScopeCommand.Cubic, p.X, p.Y, q.X, q.Y, r.X, r.Y, s.X, s.Y, Ink(a[5])]);
            return null;
        });
        Register("%scope-path", a =>
        {
            var pen = Pen(a[0]);
            float ink = Ink(a[2]);
            Vector2? previous = null;
            foreach (var item in Sequence(a[1], MaxCommands + 1))
            {
                var p = Position(item);
                if (a[3] != null) pen.Point(p, ink);
                else if (previous is { } q) pen.Line(q, p, ink);
                previous = p;
            }
            return null;
        });
        Register("%crosshair", a =>
        {
            var pen = Pen(a[0]);
            var p = Position(a[1]);
            float radius = Scalar(a[2], 0, Extent - Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
            float ink = Ink(a[3]);
            pen.Line(new(p.X - radius, p.Y), new(p.X + radius, p.Y), ink);
            pen.Line(new(p.X, p.Y - radius), new(p.X, p.Y + radius), ink);
            return null;
        });
    }
}
