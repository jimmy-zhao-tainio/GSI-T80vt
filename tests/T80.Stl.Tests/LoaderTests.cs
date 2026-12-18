using System.Numerics;
using System.Runtime.InteropServices;
using Xunit;

namespace T80.Stl.Tests;

public sealed class LoaderTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.stl");

    public void Dispose() => File.Delete(path);

    [Fact]
    public void AdjacentFacetsRetainTheirOwnNormalsAndPackedPositionNormalOrder()
    {
        File.WriteAllText(path, """
            solid fold
            facet normal 1 0 0
            outer loop
            vertex 0 0 0
            vertex 1 0 0
            vertex 0 1 0
            endloop
            endfacet
            facet normal 0 1 0
            outer loop
            vertex 1 0 0
            vertex 0 0 0
            vertex 0 -1 0.2
            endloop
            endfacet
            endsolid fold
            """);

        Mesh mesh = StlReader.Read(path);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(6, mesh.VertexCount);
        Vertex[] vertices = mesh.Vertices;
        Assert.Equal(vertices[0].Position, vertices[4].Position);
        Assert.Equal(vertices[1].Position, vertices[3].Position);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(Vector3.UnitZ, vertices[i].Normal);
            Assert.Equal(Vector3.Normalize(new Vector3(0, .2f, 1)), vertices[i + 3].Normal);
        }

        // Half of the bounding box diagonal is sqrt(.5² + 1² + .1²).
        var packed = MemoryMarshal.Cast<Vertex, float>(vertices.AsSpan(0, mesh.VertexCount));
        Assert.Equal(6 * mesh.VertexCount, packed.Length);
        Assert.Equal(-.5f / MathF.Sqrt(1.26f), packed[0], 6);
        Assert.Equal(0, packed[1]);
        Assert.Equal(-.1f / MathF.Sqrt(1.26f), packed[2], 6);
        Assert.Equal(new float[] { 0, 0, 1 }, packed[3..6].ToArray());
    }

    [Fact]
    public void DegenerateFacetIsExcludedFromCountAndBounds()
    {
        File.WriteAllText(path, """
            solid surface
            facet normal 0 0 0
            outer loop
            vertex 1e30 0 0
            vertex 1e30 0 0
            vertex 1e30 0 0
            endloop
            endfacet
            facet normal 0 0 0
            outer loop
            vertex -1e-30 0 0
            vertex 1e-30 0 0
            vertex 0 0 1e-30
            endloop
            endfacet
            endsolid surface
            """);

        Mesh mesh = StlReader.Read(path);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.Equal(3, mesh.VertexCount);
        Assert.Equal(-Vector3.UnitY, mesh.Vertices[0].Normal);
        Assert.Equal(-2 / MathF.Sqrt(5), mesh.Vertices[0].Position.X, 6);
        Assert.Equal(1 / MathF.Sqrt(5), mesh.Vertices[2].Position.Z, 6);
    }

    [Fact]
    public void BinaryOverOneMillionFacetsLoadsThroughTheFinalPartialBatch()
    {
        const int count = 1_000_001;
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(new byte[80]);
            file.Write(count);
            using var batch = new MemoryStream();
            using var output = new BinaryWriter(batch);
            for (int i = 0; i < 1024; i++)
            {
                output.Write(0f); output.Write(1f); output.Write(0f); // stale normal
                output.Write(0f); output.Write(0f); output.Write(0f);
                output.Write(1f); output.Write(0f); output.Write(0f);
                output.Write(0f); output.Write(1f); output.Write(0f);
                output.Write((ushort)0);
            }
            byte[] data = batch.ToArray();
            for (int left = count; left > 0; left -= 1024)
                file.Write(data, 0, Math.Min(left, 1024) * 50);
        }

        Mesh mesh = StlReader.Read(path);
        Assert.Equal(count, mesh.TriangleCount);
        Assert.Equal(3 * count, mesh.VertexCount);
        Assert.Equal(3 * count, mesh.Vertices.Length);
        Assert.Equal(Vector3.UnitZ, mesh.Vertices[mesh.VertexCount - 1].Normal);
        Assert.Equal(mesh.Vertices[2], mesh.Vertices[mesh.VertexCount - 1]);
    }

    [Fact]
    public void CountMustMatchLengthBeforeAllocatingBinaryVertices()
    {
        using (var file = new BinaryWriter(File.Create(path)))
        {
            file.Write(new byte[80]);
            file.Write(uint.MaxValue);
        }
        Assert.Throws<InvalidDataException>(() => StlReader.Read(path));
    }

    [Fact]
    public void SoftwareLightIsDoubleSidedAndDarkensAtTheEdges()
    {
        using var frame = new Rasterizer(new Size(300, 100));
        foreach (var normal in new[] { Vector3.UnitZ, -Vector3.UnitZ })
        {
            Vertex[] vertices =
            [
                new(new Vector3(-3, -2, 0), normal),
                new(new Vector3(3, -2, 0), normal),
                new(new Vector3(0, 4, 0), normal)
            ];
            frame.Render(new Mesh(vertices, 3), Matrix4x4.CreateScale(1.5f), Matrix4x4.Identity);
            float light = 1 / MathF.Sqrt(1 + .2f * .2f + .35f * .35f);
            int center = (int)MathF.Round(255 * MathF.Pow(.62f + .32f * light, 1.10f));
            Assert.Equal(center, frame.Image.GetPixel(150, 50).R);
            Assert.Equal((int)MathF.Round(.9f * center), frame.Image.GetPixel(0, 50).R);
        }
    }

    [Fact]
    public void SoftwareRendererClipsBeforePerspectiveDivide()
    {
        Vertex[] vertices =
        [
            new(new Vector3(-1, -1, -2), Vector3.UnitZ),
            new(new Vector3(1, -1, -2), Vector3.UnitZ),
            new(new Vector3(0, 1, 1), Vector3.UnitZ)
        ];
        using var frame = new Rasterizer(new Size(100, 100));
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, .2f, 10);
        frame.Render(new Mesh(vertices, 3), Matrix4x4.Identity, projection);
        Assert.True(frame.Image.GetPixel(50, 50).R > 0);
        Assert.Equal(0, frame.Image.GetPixel(50, 90).R);
        frame.Render(new Mesh(vertices, 3), Matrix4x4.CreateTranslation(0, 0, 3), projection);
        Assert.Equal(0, frame.Image.GetPixel(50, 50).R);
    }
}
