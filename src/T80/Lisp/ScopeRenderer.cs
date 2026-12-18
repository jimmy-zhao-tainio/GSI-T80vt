using System.ComponentModel;
using System.Numerics;

namespace T80.Lisp;

// A renderer belongs to one displayed scope. Static repaints use the last
// intensity buffer. Motion updates only uniform values, on the UI thread.
internal sealed class ScopeRenderer(bool software = false) : IDisposable
{
    private ScopeGl? device;
    private ScopeGeometry[] geometry = [];
    private ScopeBatch[] batches = [];
    private Matrix3x2[] local = [];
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

        Frames++;
        if (!software && FallbackReason == null)
        {
            try
            {
                device ??= new ScopeGl();
                device.Draw(target.Width, target.Height, batches, pixels);
                return pixels;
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
        Rasterize(target.Width, target.Height, batches, pixels);
        return pixels;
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
        Animated = false;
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

    // Same distance, coverage, gamma and maximum blend as the fragment
    // shader. Scan a narrow band along the major axis, even for long traces.
    internal static void Rasterize(int width, int height, ScopeBatch[] layers, byte[] output)
    {
        Array.Clear(output, 0, width * height);
        foreach (var layer in layers)
        {
            if (layer.Intensity <= 0) continue;
            float radius = (layer.Width + 1) * .5f;
            float peak = Math.Min(1, layer.Width);
            float band = radius * MathF.Sqrt(2);
            foreach (var segment in layer.Segments)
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
                        float t = Math.Clamp(Vector2.Dot(offset, delta) / length2, 0, 1);
                        float coverage = radius - (offset - t * delta).Length();
                        if (coverage <= 0) continue;
                        int index = vertical ? x * width + y : y * width + x;
                        byte value = (byte)MathF.Round(ink * MathF.Pow(Math.Min(peak, coverage), 1 / 2.2f));
                        output[index] = Math.Max(output[index], value);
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
