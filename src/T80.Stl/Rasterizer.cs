using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace T80.Stl;

internal sealed class Rasterizer : IDisposable
{
    private static readonly Vector3 Light = Vector3.Normalize(new(.2f, .35f, 1));
    internal Size Size { get; }
    internal Bitmap Image { get; }

    private readonly int width, height, samples;
    private readonly float[] depth;
    private readonly byte[] luminance;
    private readonly int[] pixels;

    internal Rasterizer(Size size)
    {
        Size = size;
        // Bound memory even for a document much larger than its visible window.
        // Small panes use 2x2 supersampling for clean edges and thin geometry.
        double ratio = Math.Min(1, Math.Min(8192.0 / Math.Max(size.Width, size.Height),
            Math.Sqrt(4_194_304.0 / size.Width / size.Height)));
        int w = Math.Max(1, (int)(size.Width * ratio));
        int h = Math.Max(1, (int)(size.Height * ratio));
        samples = w * h <= 420_000 ? 2 : 1;
        width = samples * w;
        height = samples * h;
        depth = new float[width * height];
        luminance = new byte[width * height];
        pixels = new int[w * h];
        Image = new Bitmap(w, h, PixelFormat.Format32bppRgb);
    }

    internal void Render(Mesh mesh, Matrix4x4 view, Matrix4x4 projection)
    {
        Array.Fill(depth, 1f);
        Array.Clear(luminance);
        Matrix4x4 transform = view * projection;
        Vertex[] vertices = mesh.Vertices;
        for (int i = 0; i < mesh.VertexCount; i += 3)
        {
            Vector4 a = Vector4.Transform(vertices[i].Position, transform);
            Vector4 b = Vector4.Transform(vertices[i + 1].Position, transform);
            Vector4 c = Vector4.Transform(vertices[i + 2].Position, transform);
            if (a.Z > a.W && b.Z > b.W && c.Z > c.W)
                continue;

            Vector3 n = Vector3.TransformNormal(vertices[i].Normal, view);
            if (a.Z >= -a.W && b.Z >= -b.W && c.Z >= -c.W)
                DrawTriangle(a, b, c, n);
            else
                ClipNear(a, b, c, n);
        }
        Resolve();
    }

    // Clip to z >= -w in homogeneous space before the perspective divide.
    // A cut through one triangle leaves at most a quadrilateral.
    private void ClipNear(Vector4 a, Vector4 b, Vector4 c, Vector3 normal)
    {
        Span<Vector4> input = stackalloc Vector4[] { a, b, c };
        Span<Vector4> output = stackalloc Vector4[4];
        int count = 0;
        Vector4 previous = c;
        foreach (Vector4 current in input)
        {
            float from = previous.Z + previous.W;
            float to = current.Z + current.W;
            if ((from >= 0) != (to >= 0))
                output[count++] = Vector4.Lerp(previous, current, from / (from - to));
            if (to >= 0)
                output[count++] = current;
            previous = current;
        }
        for (int i = 2; i < count; i++)
            DrawTriangle(output[0], output[i - 1], output[i], normal);
    }

    private Vector3 Screen(Vector4 p)
    {
        float invW = 1 / p.W;
        return new((1 + p.X * invW) * (.5f * width),
            (1 - p.Y * invW) * (.5f * height), p.Z * invW);
    }

    private void DrawTriangle(Vector4 p, Vector4 q, Vector4 r, Vector3 normal)
    {
        if (p.W <= 0 || q.W <= 0 || r.W <= 0)
            return;
        Vector3 a = Screen(p), b = Screen(q), c = Screen(r);
        Vector3 min = Vector3.Min(a, Vector3.Min(b, c));
        Vector3 max = Vector3.Max(a, Vector3.Max(b, c));
        if (min.X >= width || min.Y >= height || max.X < 0 || max.Y < 0)
            return;

        Vector3 ab = b - a, ac = c - a;
        float area = ab.X * ac.Y - ab.Y * ac.X;
        if (!float.IsFinite(area) || MathF.Abs(area) < 1e-8f)
            return;

        // Match the GPU's two-sided, view-space facet light and tone curve.
        float diffuse = MathF.Abs(Vector3.Dot(Vector3.Normalize(normal), Light));
        byte color = (byte)MathF.Round(255 * MathF.Pow(.62f + .32f * diffuse, 1.1f));
        int x0 = (int)Math.Max(0, min.X), x1 = (int)Math.Min(width - 1, max.X);
        int y0 = (int)Math.Max(0, min.Y), y1 = (int)Math.Min(height - 1, max.Y);
        float ux = ac.Y / area, uy = -ac.X / area;
        float vx = -ab.Y / area, vy = ab.X / area;
        for (int y = y0; y <= y1; y++)
        {
            float dy = y + .5f - a.Y;
            int index = y * width + x0;
            for (int x = x0; x <= x1; x++, index++)
            {
                float dx = x + .5f - a.X;
                float u = dx * ux + dy * uy;
                float v = dx * vx + dy * vy;
                if (u < -1e-6f || v < -1e-6f || u + v > 1.000001f)
                    continue;

                float z = a.Z + u * ab.Z + v * ac.Z;
                if (z >= depth[index])
                    continue;
                depth[index] = z;
                luminance[index] = color;
            }
        }
    }

    private void Resolve()
    {
        int i = 0;
        for (int y = 0; y < height; y += samples)
        {
            int row = y * width;
            for (int x = 0; x < width; x += samples)
            {
                int p = row + x;
                int value = luminance[p];
                if (samples == 2)
                    value = (value + luminance[p + 1] + luminance[p + width] + luminance[p + width + 1] + 2) / 4;
                if (value > 0)
                {
                    // Aspect-correct distance to the viewport center, in viewport heights.
                    float dx = x + .5f * (samples - width);
                    float dy = y + .5f * (samples - height);
                    float radius = MathF.Sqrt(dx * dx + dy * dy) / height;
                    float t = Math.Clamp((radius - .55f) / .40f, 0, 1);
                    float vignette = .10f * t * t * (3 - 2 * t);
                    value = (int)MathF.Round(value * (1 - vignette));
                }
                pixels[i++] = value * 0x010101;
            }
        }

        var bits = Image.LockBits(new Rectangle(Point.Empty, Image.Size),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try { Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length); }
        finally { Image.UnlockBits(bits); }
    }

    public void Dispose() => Image.Dispose();
}
