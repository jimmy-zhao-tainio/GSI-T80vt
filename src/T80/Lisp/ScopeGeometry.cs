using System.Numerics;

namespace T80.Lisp;

// A pair of equal endpoints is a dot. The GL instance buffer and the
// software renderer use round caps for peak strokes. Additive paths share endpoints.
internal readonly record struct ScopeSegment(float X0, float Y0, float X1, float Y1, float Ink);
internal readonly record struct ScopeBatch(ScopeSegment[] Segments, Matrix3x2 Transform, float Width, float Intensity,
    bool Additive = false, int Count = -1)
{
    // A live network reuses its storage even when the visible set shrinks.
    internal ReadOnlySpan<ScopeSegment> Strokes => Count < 0 ? Segments : Segments.AsSpan(0, Count);
}

internal sealed class ScopeGeometry
{
    private float[] commands = [];
    private float resolution;
    private ScopeSegment[] strokes = [];
    private int subdivisionLimit;

    internal ScopeSegment[] Prepare(float[] path, float scale, int maxSteps)
    {
        if (scale <= resolution && (subdivisionLimit == maxSteps || float.IsPositiveInfinity(resolution)) &&
            (ReferenceEquals(path, commands) || path.AsSpan().SequenceEqual(commands)))
            return strokes;

        // Leave headroom for small resizes. A chord's maximum deviation is
        // bounded by max |second derivative| * step^2 / 8. Target 1/8 pixel.
        float density = scale * 1.25f;
        var segments = new List<ScopeSegment>(path.Length / 6);
        bool hasCurves = false;
        int i = 0;
        Vector2 Point() => new(path[i++], path[i++]);
        void Line(Vector2 a, Vector2 b, float ink) => segments.Add(new(a.X, a.Y, b.X, b.Y, ink));
        int Steps(float curvature) =>
            (int)Math.Clamp(MathF.Ceiling(MathF.Sqrt(curvature * density)), 1, maxSteps);
        while (i < path.Length)
        {
            switch (path[i++])
            {
                case ScopeCommand.Line:
                    var startPoint = Point();
                    var endPoint = Point();
                    Line(startPoint, endPoint, path[i++]);
                    break;
                case ScopeCommand.Dot:
                    var dot = Point();
                    Line(dot, dot, path[i++]);
                    break;
                case ScopeCommand.Arc:
                {
                    hasCurves = true;
                    var center = Point();
                    float radius = path[i++], start = path[i++], sweep = path[i++], ink = path[i++];
                    int steps = Steps(radius * sweep * sweep);
                    Vector2 At(float radians) => center + radius * new Vector2(MathF.Cos(radians), MathF.Sin(radians));
                    var previous = At(start);
                    for (int j = 1; j <= steps; j++)
                    {
                        var next = At(start + sweep * j / steps);
                        Line(previous, next, ink);
                        previous = next;
                    }
                    break;
                }
                case ScopeCommand.Cubic:
                {
                    hasCurves = true;
                    var a = Point();
                    var b = Point();
                    var c = Point();
                    var d = Point();
                    float ink = path[i++];
                    int steps = Steps(6 * Math.Max((a - 2 * b + c).Length(), (b - 2 * c + d).Length()));
                    var previous = a;
                    for (int j = 1; j <= steps; j++)
                    {
                        float t = (float)j / steps, u = 1 - t;
                        var next = u * u * u * a + 3 * t * u * u * b + 3 * t * t * u * c + t * t * t * d;
                        Line(previous, next, ink);
                        previous = next;
                    }
                    break;
                }
                default: throw new InvalidDataException("Invalid scope primitive.");
            }
        }
        commands = path;
        resolution = hasCurves ? density : float.PositiveInfinity;
        subdivisionLimit = maxSteps;
        return strokes = segments.ToArray();
    }
}
