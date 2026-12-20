using System.Drawing.Imaging;
using T80.Layout;
using Xunit;

namespace T80.Tests;

public sealed class BlockLayoutTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("t80-layout-");

    private string Picture(int w, int h)
    {
        var path = Path.Combine(folder.FullName, $"{w}x{h}.png");
        using var bitmap = new Bitmap(w, h);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        bitmap.Save(path, ImageFormat.Png);
        return path;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task InlineTextHasOneEmptyRowOnEachSideWithoutAddingShellLines(int scale)
    {
        string file = Path.Combine(folder.FullName, "three.txt");
        File.WriteAllText(file, "A\nB\nC");
        using var c = new TerminalCanvas(new(656 * scale, 208 * scale), scale);
        c.Screen.Feed("PS> view three.txt\r\n");
        var flow = c.Transcript;
        var tile = Assert.Single(flow.Insert(new([file], false)).Tiles);
        c.Screen.Feed("PS> ");
        await tile.Load();
        c.Reflow();

        int row = c.Font.CellHeight;
        var body = Assert.Single(flow.Placements).Body;
        Assert.Equal(c.Area.Top, flow.Lines.Single(l => l.Index == 0).Y);
        Assert.Equal(c.Area.Top + 2 * row, body.Top);
        Assert.Equal(3 * row, body.Height);
        Assert.Equal(body.Bottom + row, flow.Lines.Single(l => l.Index == 1).Y);
        Assert.Equal(1, c.Screen.CursorY);
        foreach (int y in new[] { body.Top - 1, body.Bottom })
        {
            var point = new Point(body.Left, y);
            Assert.Null(flow.Hit(point));
            Assert.Null(flow.CellAt(point));
        }

        flow.Select(tile, inspect: true);
        c.Reflow();
        Assert.Equal(c.Area, Assert.Single(flow.Placements).Body);
        Assert.True(flow.TryLeaveViewer(Keys.Q));
        c.Reflow();
        Assert.Equal(body, Assert.Single(flow.Placements).Body);
    }

    [Theory]
    [InlineData(2, 0, 0)]
    [InlineData(3, 0, 0)]
    [InlineData(4, 1, 0)]
    [InlineData(5, 1, 1)]
    public async Task ShortWindowsKeepThePreviewAndPromptBeforeAddingSpace(int rows, int above, int below)
    {
        using var c = new TerminalCanvas(new(656, 16 * (rows + 1)), 1);
        c.Screen.Feed("PS> view tall.png\r\n");
        var tile = Assert.Single(c.Transcript.Insert(new([Picture(30, 200)], false)).Tiles);
        c.Screen.Feed("PS> ");
        await tile.Load();
        c.Reflow();

        var body = Assert.Single(c.Transcript.Placements).Body;
        int prompt = c.Transcript.Lines.Single(l => l.Index == 1).Y;
        Assert.Equal(c.Area.Bottom - 16, prompt);
        Assert.Equal(16, body.Height);
        Assert.Equal(prompt - below * 16, body.Bottom);
        Assert.Equal(c.Area.Top + ((rows > 2 ? 1 : 0) + above) * 16, body.Top);
    }

    [Fact]
    public async Task TallImageFillsAvailableRowsBetweenCommandAndPrompt()
    {
        using var c = new TerminalCanvas(new(976, 624), 1);
        c.Screen.Feed("PS> view photo.png\r\n");
        var gallery = c.Transcript.Insert(new([Picture(300, 900)], false));
        c.Screen.Feed("PS> ");
        c.Reflow();
        await gallery.Tiles[0].Load();
        foreach (var (w, h, unit) in new[] { (976, 624, 1), (752, 432, 1), (1060, 900, 2) })
        {
            c.Resize(new(w, h), unit);
            c.Reflow();
            int row = 16 * unit;
            var body = Assert.Single(c.Transcript.Placements).Body;
            Assert.Equal(c.Area.Top + 2 * row, body.Top);
            Assert.Equal(c.Area.Height - 4 * row, body.Height);
            Assert.Equal(body.Bottom + row, c.Transcript.Lines.Single(l => l.Index == 1).Y);
            Assert.Equal(c.Area.Bottom - 2 * row, body.Bottom);
        }
    }

    [Fact]
    public async Task NaturalImageHeightIsMeasuredAfterDecodeAndRoundsOnlyTheFollowingLine()
    {
        using var gallery = new Gallery(0, [Picture(127, 53)]);
        gallery.Arrange(960, 608, 1);
        await gallery.Tiles[0].Load();
        gallery.Arrange(960, 608, 1);
        Assert.Equal(53, Assert.Single(gallery.Children).Body.Height);
        Assert.Equal(16 + 64 + 16, gallery.Height);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task WideImagesReserveOnlyTheirFittedHeightAndKeepThePromptOnGrid(int scale)
    {
        using var c = new TerminalCanvas(new(656 * scale, 624 * scale), scale);
        c.Screen.Feed("PS> view wide.png\r\n");
        var tile = Assert.Single(c.Transcript.Insert(new([Picture(2048, 640)], false)).Tiles);
        c.Screen.Feed("PS> ");
        c.Reflow();
        await tile.Load();
        c.Reflow();

        // 624 pixels inside the margins at 1x. The fitted height is 195 pixels.
        int row = 16 * scale;
        var body = Assert.Single(c.Transcript.Placements).Body;
        Assert.Equal(new Rectangle(16 * scale, 40 * scale, 624 * scale, 195 * scale), body);
        Assert.Equal(body.Top + 14 * row, c.Transcript.Lines.Single(l => l.Index == 1).Y);
        Assert.Null(c.Transcript.Hit(new Point(body.Left, body.Bottom)));
        c.Transcript.Select(tile, inspect: true);
        c.Reflow();
        Assert.Equal(c.Area, Assert.Single(c.Transcript.Placements).Body);
        c.Transcript.ReturnToCaret();
        c.Resize(new(544 * scale, 624 * scale), scale);
        c.Reflow();
        Assert.Equal(160 * scale, Assert.Single(c.Transcript.Placements).Body.Height);
    }

    [Fact]
    public async Task EachWrappedImageUsesItsAssignedWidthAndTinyImagesKeepTheirPixels()
    {
        string wide = Picture(1024, 256);
        using var gallery = new Gallery(0, [wide, wide, wide]);
        await Task.WhenAll(gallery.Tiles.Select(t => t.Load()));
        gallery.Arrange(720, 608, 1);
        Assert.Equal(new Rectangle(8, 16, 344, 86), gallery.Children[0].Body);
        Assert.Equal(new Rectangle(368, 16, 344, 86), gallery.Children[1].Body);
        Assert.Equal(new Rectangle(8, 128, 704, 176), gallery.Children[2].Body);
        Assert.Equal(320, gallery.Height);

        using var tiny = new Gallery(0, [Picture(12, 8)]);
        await tiny.Tiles[0].Load();
        tiny.Arrange(720, 608, 1);
        Assert.Equal(8, Assert.Single(tiny.Children).Body.Height);
        Assert.Equal(48, tiny.Height);
    }

    [Fact]
    public async Task TextUsesItsOwnLinesAndModelsUseRemainingViewport()
    {
        string file = Path.Combine(folder.FullName, "three.txt");
        File.WriteAllText(file, "A\nB\nC");
        using var text = new Gallery(0, [file]);
        await text.Tiles[0].Load();
        text.Arrange(648, 480, 1);
        Assert.Equal(48, Assert.Single(text.Children).Body.Height);
        using var model = new Gallery(0, [Path.Combine(AppContext.BaseDirectory, "samples", "Trefoil.stl")]);
        await model.Tiles[0].Load();
        model.Arrange(648, 480, 1);
        Assert.Equal(480 - 4 * 16, Assert.Single(model.Children).Body.Height);
        model.Arrange(648, 256, 1);
        Assert.Equal(256 - 4 * 16, Assert.Single(model.Children).Body.Height);
    }

    [Fact]
    public async Task WrappedBlocksShareRowsAndShortItemsReleaseSpace()
    {
        string tall = Picture(300, 900), small = Picture(127, 53);
        using var gallery = new Gallery(0, [tall, tall, small]);
        await Task.WhenAll(gallery.Tiles.Select(t => t.Load()));
        gallery.Arrange(720, 608, 1);
        Assert.Equal(576, gallery.Height);
        Assert.Equal(464, gallery.Children[0].Body.Height);
        Assert.Equal(464, gallery.Children[1].Body.Height);
        Assert.Equal(16, gallery.Children[2].Body.Top - gallery.Children[0].Body.Bottom);
        Assert.Equal(496, gallery.Children[2].Body.Top);
        Assert.Equal(53, gallery.Children[2].Body.Height);
        gallery.Arrange(960, 608, 1);
        Assert.Equal(544, gallery.Children[0].Body.Height);
        Assert.Equal(16, gallery.Children[2].Body.Top);
        Assert.Equal(53, gallery.Children[2].Body.Height);
        gallery.Arrange(608, 608, 1);
        Assert.Equal(256, gallery.Children[0].Body.Height);
        Assert.Equal(288, gallery.Children[1].Body.Top);
        Assert.Equal(560, gallery.Children[2].Body.Top);
        Assert.Equal(640, gallery.Height);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImageDoubleClickChangesPixelsInPlaceWithoutChangingLayout(bool inspect)
    {
        using var c = new TerminalCanvas(new(656, 416), 1);
        var flow = c.Transcript;
        var gallery = flow.Insert(new([Picture(400, 800)], inspect));
        var tile = gallery.Tiles[0];
        await tile.Load();
        c.Reflow();
        var body = Assert.Single(flow.Placements).Body;
        using var frame = new Bitmap(656, 416);
        using var g = Graphics.FromImage(frame);
        int VisibleWidth()
        {
            c.Reflow();
            c.Paint(g, false);
            Assert.Equal(inspect, flow.Inspecting);
            Assert.Equal(body, Assert.Single(flow.Placements).Body);
            return Enumerable.Range(body.Left, body.Width)
                .Count(x => frame.GetPixel(x, body.Top + body.Height / 2).R == 255);
        }
        flow.Press(tile, MouseButtons.Left, 1);
        Assert.Equal(body.Height / 2, VisibleWidth());
        flow.Press(tile, MouseButtons.Left, 2);
        Assert.Equal(400, VisibleWidth());
        flow.Press(tile, MouseButtons.Left, 1);
        flow.Press(tile, MouseButtons.Left, 2);
        Assert.Equal(body.Height / 2, VisibleWidth());
        tile.RightClick();
        Assert.Equal(400, VisibleWidth());
        tile.RightClick();
        Assert.Equal(body.Height / 2, VisibleWidth());
    }

    public void Dispose() => folder.Delete(true);
}
