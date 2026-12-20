using System.ComponentModel;
using System.Numerics;

namespace T80.Lisp;

// One renderer per displayed instrument. Retained scopes animate through
// uniforms. Live networks supply new positions on each simulated frame.
internal sealed class ScopeRenderer(bool software = false) : IDisposable
{
    private ScopeGl? device;
    private ScopeGeometry[] geometry = [];
    private ScopeBatch[] batches = [];
    private Matrix3x2[] local = [];
    private Vector3[] deflectors = [];
    private byte[]? source;
    private ScopeBatch cached;
    private Panel? previous;
    private Size size;
    private byte[] pixels = [];
    private bool disposed;

    internal bool Animated { get; private set; }
    internal string? FallbackReason { get; private set; }
    internal int Uploads => device?.Uploads ?? 0;
    internal int Frames { get; private set; }
    internal ReadOnlySpan<ScopeBatch> Batches => batches;

    internal byte[] Render(Panel panel, Size target, double seconds)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var layers = panel.Layers!;
        if (!ReferenceEquals(panel, previous) || target != size)
        {
            Prepare(panel, target);
            previous = panel;
            size = target;
        }
        else if (!Animated) return pixels;

        var fit = Matrix3x2.CreateScale((float)target.Width / panel.Width, (float)target.Height / panel.Height);
        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            var m = local[i];
            if (layer.Spin != 0)
            {
                float angle = (float)((seconds * layer.Spin) % Math.Tau);
                m *= Matrix3x2.CreateRotation(angle, new(layer.PivotX, layer.PivotY));
            }
            batches[i] = batches[i] with { Transform = m * fit };
        }

        if (layers.Length > 0 && layers[0].Deflect is { } points)
        {
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                var center = new Vector2(p.X, p.Y);
                if (p.Spin != 0)
                    center = Vector2.Transform(center, Matrix3x2.CreateRotation(
                        (float)((seconds * p.Spin) % Math.Tau), new(p.PivotX, p.PivotY)));
                deflectors[i] = new(Vector2.Transform(center, fit), p.Strength * fit.M11 * fit.M22);
            }
        }

        Frames++;
        DrawStrokes(target, batches, deflectors, streaming: false);
        if (panel.Fills is { Length: > 0 })
            ScopePolygons.Paint(panel.Fills, target.Width, target.Height, fit.M11, fit.M22, pixels);
        return pixels;
    }

    internal byte[] RenderNetwork(Size target, ScopeBatch[] layers)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        previous = null;
        Animated = false;
        int count = checked(target.Width * target.Height);
        if (pixels.Length != count) pixels = new byte[count];
        Frames++;
        DrawStrokes(target, layers, [], streaming: true);
        return pixels;
    }

    private void DrawStrokes(Size target, ScopeBatch[] layers, Vector3[] points, bool streaming)
    {
        if (layers.Length == 0) { Array.Clear(pixels); return; }
        if (!software && FallbackReason == null)
        {
            try
            {
                device ??= new ScopeGl();
                device.Draw(target.Width, target.Height, layers, pixels, points, streaming);
                return;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException
                or Win32Exception or EntryPointNotFoundException or DllNotFoundException)
            {
                FallbackReason = ex.Message;
                System.Diagnostics.Trace.WriteLine("Scope software fallback: " + ex.Message);
                device?.Dispose();
                device = null;
            }
        }
        if (points.Length == 0) Rasterize(target.Width, target.Height, layers, pixels);
        else
        {
            if (source == null || cached != layers[0])
            {
                source ??= new byte[pixels.Length];
                cached = layers[0];
                Rasterize(target.Width, target.Height, layers.AsSpan(0, 1), source);
            }
            Deflect(target.Width, target.Height, source, pixels, points);
            Rasterize(target.Width, target.Height, layers.AsSpan(1), pixels, clear: false);
        }
    }

    private void Prepare(Panel panel, Size target)
    {
        var layers = panel.Layers!;
        if (batches.Length != layers.Length)
        {
            Array.Resize(ref geometry, layers.Length);
            batches = new ScopeBatch[layers.Length];
            local = new Matrix3x2[layers.Length];
        }
        int count = checked(target.Width * target.Height);
        if (pixels.Length != count) pixels = new byte[count];

        // Bound curve expansion independently of the zoom or drawing size.
        int curves = 0;
        foreach (var layer in layers)
        {
            var path = layer.Commands;
            for (int i = 0; i < path.Length;)
            {
                if (path[i] is ScopeCommand.Arc or ScopeCommand.Cubic) curves++;
                i += ScopeCommand.Length(path[i]);
            }
        }
        int limit = Math.Min(4096, 262144 / Math.Max(1, curves));
        float zoom = Math.Max((float)target.Width / panel.Width, (float)target.Height / panel.Height);
        var points = layers.Length == 0 ? null : layers[0].Deflect;
        if (target != size || points == null) { source = null; cached = default; }
        if (deflectors.Length != (points?.Length ?? 0)) deflectors = new Vector3[points?.Length ?? 0];
        Animated = points != null && points.Any(p => p.Spin != 0 && p.Strength != 0);
        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            var m = local[i] = layer.Transform is [var a, var b, var c, var d, var tx, var ty]
                ? new Matrix3x2(a, b, c, d, tx, ty) : Matrix3x2.Identity;
            float scale = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12 + m.M21 * m.M21 + m.M22 * m.M22);
            var retained = geometry[i] ??= new ScopeGeometry();
            var segments = retained.Prepare(layer.Commands, zoom * scale, limit);
            batches[i] = new(segments, m, layer.Width, layer.Intensity);
            Animated |= layer.Spin != 0 && layer.Intensity > 0 && segments.Length > 0;
        }
    }

    // Sample all offsets at the original pixel center, then look up the
    // resulting source position once. A ray through a pole has no image.
    private static void Deflect(int w, int h, byte[] input, byte[] output, Vector3[] points)
    {
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                float u = x, v = y;
                foreach (var p in points)
                {
                    if (p.Z == 0) continue;
                    float dx = x + .5f - p.X, dy = y + .5f - p.Y;
                    float factor = p.Z / (dx * dx + dy * dy);
                    u -= dx * factor;
                    v -= dy * factor;
                }
                if (!(u > -1 && u < w && v > -1 && v < h))
                {
                    output[y * w + x] = 0;
                    continue;
                }
                int left = (int)MathF.Floor(u), top = (int)MathF.Floor(v);
                float a = u - left, b = v - top;
                float Row(int j) => (uint)j >= h ? 0 :
                    (left < 0 ? 0 : (1 - a) * input[j * w + left]) +
                    (left + 1 >= w ? 0 : a * input[j * w + left + 1]);
                output[y * w + x] = (byte)MathF.Round((1 - b) * Row(top) + b * Row(top + 1));
            }
        });
    }

    // Same distance, coverage, gamma and blending as the fragment
    // shader. Scan a narrow band along the major axis, even for long traces.
    internal static void Rasterize(int width, int height, ReadOnlySpan<ScopeBatch> layers, byte[] output, bool clear = true)
    {
        if (clear) Array.Clear(output, 0, width * height);
        foreach (var layer in layers)
        {
            if (layer.Intensity <= 0) continue;
            float radius = (layer.Width + 1) * .5f;
            float peak = Math.Min(1, layer.Width);
            float band = radius * MathF.Sqrt(2);
            foreach (var segment in layer.Strokes)
            {
                float ink = layer.Intensity * segment.Ink * 255;
                if (ink <= 0) continue;
                var a = Vector2.Transform(new(segment.X0, segment.Y0), layer.Transform);
                var b = Vector2.Transform(new(segment.X1, segment.Y1), layer.Transform);
                bool vertical = Math.Abs(b.Y - a.Y) > Math.Abs(b.X - a.X);
                if (vertical)
                {
                    a = new(a.Y, a.X);
                    b = new(b.Y, b.X);
                }
                if (b.X < a.X) (a, b) = (b, a);
                int major = vertical ? height : width, minor = vertical ? width : height;
                if (b.X < -radius || a.X > major + radius ||
                    Math.Max(a.Y, b.Y) < -radius || Math.Min(a.Y, b.Y) > minor + radius) continue;
                var delta = b - a;
                float length2 = Math.Max(1e-20f, delta.LengthSquared());
                float length = layer.Additive && delta != Vector2.Zero ? MathF.Sqrt(length2) : 0;
                float slope = delta.X == 0 ? 0 : delta.Y / delta.X;
                int first = (int)Math.Max(0, a.X - radius);
                int last = (int)Math.Min(major - 1, b.X + radius);
                for (int x = first; x <= last; x++)
                {
                    float dx = x + .5f - a.X;
                    float center = a.Y + Math.Clamp(dx, 0, delta.X) * slope;
                    if (center < -band || center > minor + band) continue;
                    int lo = (int)Math.Max(0, center - band);
                    int hi = (int)Math.Min(minor - 1, center + band);
                    for (int y = lo; y <= hi; y++)
                    {
                        var offset = new Vector2(dx, y + .5f - a.Y);
                        float t = Vector2.Dot(offset, delta) / length2;
                        float extent = 1;
                        if (length > 0)
                            extent = Math.Clamp(t * length + .5f, 0, 1) - Math.Clamp((t - 1) * length + .5f, 0, 1);
                        else t = Math.Clamp(t, 0, 1);
                        float coverage = radius - (offset - t * delta).Length();
                        if (coverage <= 0) continue;
                        int index = vertical ? x * width + y : y * width + x;
                        int value = (int)MathF.Round(ink * extent * MathF.Pow(Math.Min(peak, coverage), 1 / 2.2f));
                        int prior = output[index];
                        output[index] = (byte)Math.Min(255, layer.Additive ? prior + value : Math.Max(prior, value));
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        device?.Dispose();
        device = null;
    }
}
