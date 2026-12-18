using T80.Layout;
using T80.Terminal;
using T80.Views;
using Xunit;

namespace T80.Tests;

public sealed class ViewerTests
{
    [Fact]
    public async Task RepeatedModelHasIndependentCamerasAndRestoresAfterResize()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "samples", "Trefoil.stl");
        using var g = new Gallery(0, [path, path]);
        await Task.WhenAll(g.Tiles.Select(t => t.Load()));
        g.Arrange(960, 624, 1);
        var original = Pixels(g.Tiles[0]);
        Assert.Equal(7872, g.Tiles[0].TriangleCount);
        Assert.Equal(original, Pixels(g.Tiles[1]));
        g.Tiles[0].Drag(new Size(280, 280), 62, 16, false);
        var rotated = Pixels(g.Tiles[0]);
        Assert.False(original.SequenceEqual(rotated));
        g.Arrange(500, 624, 1);
        Assert.Equal(rotated, Pixels(g.Tiles[0]));
        Assert.Equal(original, Pixels(g.Tiles[1]));
    }

    private static int[] Pixels(Tile tile)
    {
        using var bitmap = new Bitmap(120, 120);
        using (var graphics = Graphics.FromImage(bitmap))
            tile.Draw(graphics, new Rectangle(0, 0, 120, 120));
        return Enumerable.Range(0, 120 * 120)
            .Select(i => bitmap.GetPixel(i % 120, i / 120).ToArgb()).ToArray();
    }

    [Fact]
    public async Task InvalidPacketsFailBeforeAllocationOrFileAccess()
    {
        foreach (byte[] bytes in new byte[][]
        {
            [0, 33, 0, 0, 0], [1, 0, 0, 0, 0], [2, 1, 0, 0, 0],
            [0, 1, 0, 0, 0, 0xff, 0xff, 0xff, 0x7f],
            [0, 1, 0, 0, 0, 1, 0, 0, 0, (byte)'a']
        })
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ViewPipe.ReadRequest(new MemoryStream(bytes), CancellationToken.None));
    }

    [Fact]
    public void InspectAfterCursorMovedUpDoesNotEvictItsOwnGallery()
    {
        using var c = new TerminalCanvas(new(976, 624), 1);
        c.Screen.Feed("\r\n\r\n");
        c.Transcript.Insert(new(Enumerable.Repeat("a", 32).ToArray(), false));
        c.Screen.Feed("\x1b[H");
        var first = c.Transcript.Insert(new(["b"], true));
        c.Reflow();
        c.Transcript.Cycle(1);
        Assert.Same(first.Tiles[0], c.Transcript.Focus);
    }
}
