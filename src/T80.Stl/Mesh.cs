using System.Numerics;
using System.Runtime.InteropServices;

namespace T80.Stl;

// Interleaved XYZ and facet normal, directly usable by both renderers.
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Vertex(Vector3 Position, Vector3 Normal);

internal sealed class Mesh(Vertex[] vertices, int vertexCount)
{
    internal Vertex[] Vertices { get; } = vertices;
    internal int VertexCount { get; } = vertexCount;
    internal int TriangleCount => VertexCount / 3;

    internal sealed class Builder(int capacity)
    {
        private Vertex[] data = new Vertex[checked(capacity * 3)];
        private int count;
        private Vector3 min = new(float.MaxValue);
        private Vector3 max = new(float.MinValue);

        internal void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            // STL facet normals can be zero or stale. Use the actual winding
            // and keep separate normals even when facets share coordinates.
            Vector3 cross = Vector3.Cross(b - a, c - a);
            float squared = cross.LengthSquared();
            Vector3 normal = float.IsFinite(squared) && squared >= 1e-20f
                ? Vector3.Normalize(cross) : WideNormal(a, b, c);
            if (normal == Vector3.Zero)
                return;

            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            if (count == data.Length)
                Array.Resize(ref data, checked(Math.Max(3, data.Length * 2)));
            data[count++] = new Vertex(a, normal);
            data[count++] = new Vertex(b, normal);
            data[count++] = new Vertex(c, normal);
        }

        // Tiny or extremely large STL units can underflow or overflow a float
        // cross product even though the resulting unit normal is well defined.
        private static Vector3 WideNormal(Vector3 a, Vector3 b, Vector3 c)
        {
            double ux = (double)b.X - a.X, uy = (double)b.Y - a.Y, uz = (double)b.Z - a.Z;
            double vx = (double)c.X - a.X, vy = (double)c.Y - a.Y, vz = (double)c.Z - a.Z;
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            double length = Math.Sqrt(x * x + y * y + z * z);
            return length == 0 ? Vector3.Zero :
                new Vector3((float)(x / length), (float)(y / length), (float)(z / length));
        }

        internal Mesh Build()
        {
            if (count == 0)
                throw new InvalidDataException("This STL has no non-degenerate triangles.");

            // Fit the bounding box's half diagonal to unit length, once per
            // mesh. Double precision preserves the center of offset geometry.
            double x = ((double)min.X + max.X) / 2;
            double y = ((double)min.Y + max.Y) / 2;
            double z = ((double)min.Z + max.Z) / 2;
            double dx = max.X - x, dy = max.Y - y, dz = max.Z - z;
            double scale = 1 / Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (count < data.Length * 3 / 4)
                Array.Resize(ref data, count);
            for (int i = 0; i < count; i++)
            {
                var (p, normal) = data[i];
                Vector3 position = new((float)((p.X - x) * scale),
                    (float)((p.Y - y) * scale), (float)((p.Z - z) * scale));
                data[i] = new Vertex(position, normal);
            }
            return new Mesh(data, count);
        }
    }
}
