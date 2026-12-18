using T80.Layout;
using T80.Terminal;
using T80.Views;
using Xunit;

namespace T80.Tests;

public sealed class MarkdownTileTests : IDisposable
{
    private readonly List<string> files = [];

    private string Write(string extension, string source)
    {
        string file = Path.Combine(Path.GetTempPath(), $"t80-{Guid.NewGuid():N}{extension}");
        files.Add(file);
        File.WriteAllText(file, source);
        return file;
    }

    public void Dispose()
    {
        foreach (string file in files) File.Delete(file);
    }

    private static int[] Pixels(Rectangle area, int scale, Action<VgaSurface> draw)
    {
        using var font = new VgaSurface(new Size(area.Right + 4, area.Bottom + 4), scale);
        using var image = new Bitmap(font.Size.Width, font.Size.Height);
        using var graphics = Graphics.FromImage(image);
        font.Clear();
        draw(font);
        font.Present(graphics);
        var result = new int[image.Width * image.Height];
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            result[y * image.Width + x] = image.GetPixel(x, y).ToArgb();
        return result;
    }

    private static int[] Paint(Tile tile, Rectangle area, int scale = 1) =>
        Pixels(area, scale, font => tile.DrawText(font, area));

    private static void Check(Tile tile, Rectangle area, MarkdownPage page, int top, int scale = 1) =>
        Assert.Equal(Pixels(area, scale, font => page.Draw(font, area, top)), Paint(tile, area, scale));

    [Theory]
    [InlineData(".md", 1)]
    [InlineData(".MaRkDoWn", 2)]
    public async Task RepeatedFilesStartRenderedAndToggleIndependentlyWithoutRereading(string extension, int scale)
    {
        const string source = "# Title\r\n\r\n**bold** and שלום";
        string path = Write(extension, source);
        using var gallery = new Gallery(0, [path, path]);
        await Task.WhenAll(gallery.Tiles.Select(t => t.Load()));
        File.Delete(path);
        var first = gallery.Tiles[0];
        var second = gallery.Tiles[1];
        Assert.True(first.IsText && first.CanRenderMarkdown && first.Markdown);
        var area = new Rectangle(3, 5, 20 * 8 * scale, 4 * 16 * scale);
        var page = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source.Replace("\r\n", "\n"), 20));
        Check(first, area, page, 0, scale);
        var rendered = Paint(first, area, scale);
        first.Markdown = false;
        int[] raw = Pixels(area, scale, font =>
        {
            font.Print("# Title", area.X, area.Y, area.Width, VgaSurface.White);
            font.Print("**bold** and שלום", area.X, area.Y + 2 * font.CellHeight, area.Width, VgaSurface.White);
        });
        Assert.False(raw.SequenceEqual(rendered));
        Assert.Equal(raw, Paint(first, area, scale));
        Assert.Equal(rendered, Paint(second, area, scale));
        first.Markdown = true;
        Assert.Equal(rendered, Paint(first, area, scale));
    }

    [Fact]
    public async Task AListingEntryOpensTheSameRenderedTileInlineAndInInspection()
    {
        string path = Write(".md", "# Heading\n\nBody");
        using var canvas = new TerminalCanvas(new Size(216, 208), 1);
        var transcript = canvas.Transcript;
        canvas.Screen.Feed("notes.md\r\n");
        transcript.AttachLinks([new ListingEntry(path, "notes.md", false)]);
        canvas.Reflow();
        var link = Assert.IsType<ListingEntry>(transcript.LinkAt(canvas.Area.Location));
        var tile = Assert.Single(transcript.Insert(new ViewRequest([link.Path], false)).Tiles);
        await tile.Load();
        using var image = new Bitmap(216, 208);
        using var graphics = Graphics.FromImage(image);
        int LeadingPixel()
        {
            canvas.Reflow();
            var placement = Assert.Single(transcript.Placements);
            Assert.Same(tile, placement.Tile);
            canvas.Paint(graphics, false);
            return image.GetPixel(placement.Body.X, placement.Body.Y).ToArgb();
        }

        Assert.Equal(VgaSurface.White, LeadingPixel()); // Inverse heading margin.
        transcript.Press(tile, MouseButtons.Left, 2);
        Assert.True(transcript.Inspecting);
        Assert.Equal(VgaSurface.White, LeadingPixel());
        tile.Markdown = false;
        Assert.Equal(VgaSurface.Black, LeadingPixel());
        Assert.Equal(1, canvas.Screen.CursorY);
    }

    [Fact]
    public async Task ScrollUsesVisualRowsAndResizeRoundTripsKeepTheSourceAnchor()
    {
        string source = string.Join(" ", Enumerable.Range(0, 100).Select(i => $"word{i:00}"));
        using var gallery = new Gallery(0, [Write(".MD", source)]);
        var tile = Assert.Single(gallery.Tiles);
        await tile.Load();
        gallery.Arrange(320, 12 * 16, 1);
        Assert.Equal(10 * 16, gallery.Height); // A long paragraph can use the space below the prompt.
        var wide = new Rectangle(3, 4, 22 * 8, 3 * 16);
        var narrow = new Rectangle(3, 4, 16 * 8, 3 * 16);
        var first = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source, 22));
        var second = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source, 16));
        tile.ScrollText(wide, 0, 4, 16);
        tile.Wheel(wide, Point.Empty, -1, 16);
        tile.ScrollText(wide, int.MaxValue, 0, 16);
        Check(tile, wide, first, 7);
        int anchor = first[7].Source;
        Assert.NotEqual(anchor, second[second.RowAt(anchor)].Source);
        for (int i = 0; i < 3; i++)
        {
            Check(tile, narrow, second, second.RowAt(anchor));
            Check(tile, wide, first, 7);
        }
        tile.ScrollText(wide, 0, int.MaxValue, 16);
        Check(tile, wide, first, first.Count - 3);
        tile.ScrollText(wide, 0, int.MinValue, 16);
        Check(tile, wide, first, 0);
    }

    [Fact]
    public async Task ResizingBackToTheOriginalWidthRestoresAnEmptySpacerRow()
    {
        const string source = "# One\n\n# Two";
        using var tile = new Tile(Write(".md", source));
        await tile.Load();
        var area = new Rectangle(0, 0, 12 * 8, 2 * 16);
        tile.ScrollText(area, 0, 1, 16);
        var before = Paint(tile, area);
        Paint(tile, new Rectangle(0, 0, 10 * 8, 2 * 16));
        Assert.Equal(before, Paint(tile, area));
    }

    [Fact]
    public async Task RawAndRenderedNavigationFollowTheSameNormalizedSourceLine()
    {
        const string source = "# One😀\n\n# Two\n\n# Three\n\n# Four";
        using var tile = new Tile(Write(".markdown", source.Replace("\n", "\r\n")));
        await tile.Load();
        var area = new Rectangle(4, 0, 12 * 8, 16);
        var page = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source, 12));
        int second = page.RowAt(source.IndexOf("# Two", StringComparison.Ordinal));
        tile.ScrollText(area, 0, second, 16);
        Check(tile, area, page, second);
        tile.Markdown = false;
        Assert.Equal(Pixels(area, 1, font => font.Print("# Two", 4, 0, area.Width, VgaSurface.White)), Paint(tile, area));
        tile.ScrollText(area, 0, 2, 16);
        tile.Markdown = true;
        Check(tile, area, page, page.RowAt(source.IndexOf("# Three", StringComparison.Ordinal)));
        tile.Reset();
        Check(tile, area, page, 0);
    }

    [Fact]
    public async Task ALongParagraphCanSwitchToSourceAndScrollInEitherDirection()
    {
        const string source = "0123456789abcdefghijklmnopqrstuvwxyz";
        using var tile = new Tile(Write(".md", source));
        await tile.Load();
        var area = new Rectangle(0, 0, 6 * 8, 16);
        var page = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source, 6));
        tile.ScrollText(area, 0, 2, 16);
        tile.Markdown = false;
        Assert.Equal(Pixels(area, 1, font => font.Print("cdefgh", 0, 0, area.Width, VgaSurface.White)), Paint(tile, area));
        tile.ScrollText(area, 6, 0, 16);
        tile.Markdown = true;
        Check(tile, area, page, 3);
        tile.Markdown = false;
        tile.Wrap = true;
        tile.ScrollText(area, 0, -2, 16);
        tile.Markdown = true;
        Check(tile, area, page, 1);
    }

    [Fact]
    public async Task PlainTextAndReadErrorsCannotBeToggledIntoMarkdown()
    {
        foreach (string path in new[]
        {
            Write(".md.txt", "# ordinary"),
            Write(".md", "# binary\0"),
            Write(".markdown", new string('x', 2 * 1024 * 1024 + 1))
        })
        {
            using var tile = new Tile(path);
            await tile.Load();
            Assert.True(tile.IsText);
            Assert.False(tile.CanRenderMarkdown);
            tile.Markdown = true;
            Assert.False(tile.Markdown);
            Assert.Equal(1, tile.TextRows);
        }
    }

    [Fact]
    public async Task OverBudgetLayoutFallsBackToTheRawFileForTheLifeOfTheTile()
    {
        using var tile = new Tile(Write(".md", "# A\n\n" + new string('x', 270_000)));
        await tile.Load();
        Assert.True(tile.Markdown);
        Paint(tile, new Rectangle(0, 0, 8, 16));
        Assert.False(tile.CanRenderMarkdown);
        tile.Markdown = true;
        var area = new Rectangle(0, 0, 32 * 8, 16);
        Assert.Equal(Pixels(area, 1, font => font.Print("# A", 0, 0, area.Width, VgaSurface.White)), Paint(tile, area));
        Assert.False(tile.Markdown);
    }
}
