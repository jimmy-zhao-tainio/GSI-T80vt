using System.Numerics;

namespace T80.Acoustics;

// Short path segments of the mean intensity field. The independent variable
// is a display parameter, never physical air speed. Reverse traverses the
// very same paths backwards. Only projection and exposure run per frame.
internal sealed class FluxLines
{
    private const int Count = 1900, Steps = 112;
    private readonly Vector3[] paths = new Vector3[Count * (Steps + 1)];

    internal FluxLines(int mode)
    {
        Mode = mode;
        float dt = .008f / mode;
        Parallel.For(0, Count, i =>
        {
            var rng = new Random(i + 9361);
            Vector3 p = new(rng.NextSingle(), rng.NextSingle(), rng.NextSingle());
            int start = i * (Steps + 1);
            paths[start] = p;
            for (int j = 1; j <= Steps; j++)
            {
                var mid = p + (.5f * dt) * Cube.At(p, mode, 1).Intensity;
                p += dt * Cube.At(mid, mode, 1).Intensity;
                paths[start + j] = p;
            }
        });
    }

    internal int Mode { get; }

    internal void Draw(ViewFrame f, int stride, byte[] pixels)
    {
        var right = f.Right * f.Scale;
        var down = -f.Up * f.Scale;
        var center = f.Center;
        Vector2 Project(Vector3 p)
        {
            p -= new Vector3(.5f);
            return new(center.X + Vector3.Dot(p, right), center.Y + Vector3.Dot(p, down));
        }

        for (int i = 0; i < Count; i++)
        {
            // sense * phase is continuous across time reversal including the wrap.
            float t = (float)(f.Sense * f.Phase / Math.Tau + (i * 0.618033988749895 % 1));
            t -= MathF.Floor(t);
            const int length = 6;
            float head = length + (Steps - 2 * length - 1) * t;
            float strength = Math.Min(1, Math.Min(t, 1 - t) * 9);
            int start = i * (Steps + 1);
            Vector2 Point(float position)
            {
                int j = (int)position;
                return Project(Vector3.Lerp(paths[start + j], paths[start + j + 1], position - j));
            }
            Vector2 prev = Point(head);
            for (int k = 1; k <= length; k++)
            {
                var next = Point(head - k * f.Sense);
                if (Math.Max(prev.X, next.X) < 0 || Math.Min(prev.X, next.X) >= f.Volume.Width ||
                    Math.Max(prev.Y, next.Y) < 0 || Math.Min(prev.Y, next.Y) >= f.Volume.Height)
                {
                    prev = next;
                    continue;
                }
                var delta = next - prev;
                float distance = delta.Length();
                int samples = Math.Max(1, (int)Math.Ceiling(distance));
                float a = strength * (1 - (k - 1f) / length) * Math.Min(.84f, distance / samples);
                for (int n = 0; n < samples; n++)
                {
                    Vector2 point = prev + delta * (n / (float)samples);
                    int x = (int)MathF.Floor(point.X), y = (int)MathF.Floor(point.Y);
                    if (x < 0 || y < 0 || x + 1 >= f.Volume.Width || y + 1 >= f.Volume.Height) continue;
                    float fx = point.X - x, fy = point.Y - y;
                    int pos = y * stride + x;
                    Light(pos, a * (1 - fx) * (1 - fy));
                    Light(pos + 1, a * fx * (1 - fy));
                    Light(pos + stride, a * (1 - fx) * fy);
                    Light(pos + stride + 1, a * fx * fy);
                }
                prev = next;
            }
        }
        void Light(int pos, float alpha) => pixels[pos] += (byte)((255 - pixels[pos]) * alpha);
    }
}
