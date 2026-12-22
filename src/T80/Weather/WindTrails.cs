using System.Numerics;

namespace T80.Weather;

// Heads live on the sphere. Trace a short streamline upstream each frame
// so camera motion never leaves trails in the old screen coordinates.
internal sealed class WindTrails
{
    private struct Particle
    {
        public Vector3 Head;
        public float Age, Life;
    }

    private readonly Random random = new(80);
    private Particle[] particles = [];
    private GfsGrid? target;
    private Vector4[]? source;
    private long started, last;
    private float blend, angularScale;
    private double magnification;
    internal bool Transitioning => source != null;

    private void SetGrid(GfsGrid grid, long tick)
    {
        if (source != null)
        {
            float t = Math.Clamp((tick - started) / 600f, 0, 1);
            blend = t * t * (3 - 2 * t);
            if (t >= 1) source = null;
        }
        if (target == grid) return;
        if (target != null)
        {
            // When the operator steps again mid-turn, start at the visible
            // east/north components. Never interpolate compass bearings.
            if (source == null) source = target.Cells.ToArray();
            else
                for (int i = 0; i < source.Length; i++)
                    source[i] = Vector4.Lerp(source[i], target.Cells[i], blend);
        }
        target = grid;
        started = tick;
        blend = 0;
    }

    internal void Draw(int[] image, Size size, WeatherMap map, GfsGrid grid, int scale, bool paused, long tick)
    {
        float dt = paused || last == 0 ? 0 : Math.Clamp((tick - last) * .001f, 0, .06f);
        last = tick;
        SetGrid(grid, tick);
        angularScale = 10 * scale / (float)map.Radius;
        int w = size.Width, h = size.Height;
        int count = Math.Clamp(w * h / (305 * scale * scale), 16, 4800);
        if (particles.Length != count) Array.Resize(ref particles, count);

        // A wider field of view reduces the area occupied by existing
        // particles. Thin them in proportion and seed the newly visible area.
        double ratio = magnification > 0 ? map.Magnification / magnification : 1;
        magnification = map.Magnification;
        bool jump = ratio >= 2 || ratio <= .5;
        int margin = scale * 32;
        foreach (ref var p in particles.AsSpan())
        {
            bool first = p.Life == 0;
            p.Age += dt;
            if (p.Age >= p.Life || (p.Head == default && ratio > 1) ||
                (ratio < 1 && random.NextDouble() > ratio * ratio))
            {
                if (!Seed(ref p, size, map, first || paused || jump)) continue;
            }
            else
            {
                if (p.Head == default) continue;
                if (dt > 0) p.Head = Vector3.Normalize(p.Head + Velocity(p.Head) * dt);
                float z = map.ProjectVector(p.Head, out var a);
                if (z < -.06f || a.X < -margin || a.X > w + margin || a.Y < -margin || a.Y > h + margin)
                {
                    // Recycle local tracers on the incoming edge during a pan.
                    // Otherwise one side empties while the other grows denser.
                    PointF? entry = map.Local && ratio == 1
                        ? new PointF((a.X % w + w) % w, (a.Y % h + h) % h) : null;
                    if (!Seed(ref p, size, map, paused || jump, entry)) continue;
                }
            }

            float fade = Math.Min(1, Math.Min(p.Age * 3, (p.Life - p.Age) * 2));
            Vector3 head = p.Head;
            if (map.ProjectVector(head, out var start) < 0) continue;
            const int steps = 8;
            for (int i = 0; i < steps; i++)
            {
                head = Vector3.Normalize(head - Velocity(head) * .075f);
                if (map.ProjectVector(head, out var end) < 0) break;
                Stroke(image, w, h, start, end, fade * 156 * (steps - i) / steps);
                start = end;
            }
        }
    }

    private bool Seed(ref Particle p, Size size, WeatherMap map, bool mature, PointF? entry = null)
    {
        p.Life = 2.8f + 2 * random.NextSingle();
        p.Age = mature ? .4f + random.NextSingle() * (p.Life - .9f) : 0;
        var point = entry ?? new PointF(random.NextSingle() * size.Width, random.NextSingle() * size.Height);
        // Keep the density per unit screen area constant at the globe's rim.
        if (!map.Locate(point, out double lat, out double lon))
        {
            p.Head = default;
            return false;
        }
        p.Head = WeatherMap.Sphere(lat * Math.PI / 180, lon * Math.PI / 180);
        return true;
    }

    private Vector3 Velocity(Vector3 p)
    {
        double lat = Math.Asin(Math.Clamp(p.Z, -1, 1)) * (180 / Math.PI);
        double lon = Math.Atan2(p.Y, p.X) * (180 / Math.PI);
        var v = GfsGrid.Interpolate(target!.Cells, lat, lon);
        if (source != null) v = Vector4.Lerp(GfsGrid.Interpolate(source, lat, lon), v, blend);
        Vector3 east = new(-p.Y, p.X, 0);
        east = east.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(east);
        float speed = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
        return (east * v.X + Vector3.Cross(p, east) * v.Y) * (angularScale / MathF.Sqrt(Math.Max(.8f, speed)));
    }

    // Subpixel coverage per unit of arc length, independent of frame time.
    private static void Stroke(int[] image, int width, int height, PointF a, PointF b, float light)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        int n = (int)MathF.Ceiling(length * 1.6f);
        if (n <= 0) return;
        float intensity = light * length / n;
        for (int j = 0; j < n; j++)
        {
            float t = (j + .5f) / n;
            float x = a.X + dx * t, y = a.Y + dy * t;
            if (x < 0 || y < 0 || x >= width - 1 || y >= height - 1) continue;
            int k = (int)y * width + (int)x;
            float fx = x - (int)x, fy = y - (int)y;
            Add(k, intensity * (1-fx) * (1-fy));
            Add(k + 1, intensity * fx * (1-fy));
            Add(k + width, intensity * (1-fx) * fy);
            Add(k + width + 1, intensity * fx * fy);
        }
        void Add(int i, float amount)
        {
            int value = Math.Min(255, (image[i] & 255) + (int)(amount + .5f));
            image[i] = VgaSurface.Black | value * 0x010101;
        }
    }
}
