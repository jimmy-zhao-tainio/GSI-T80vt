using T80.Layout;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public class TranscriptTests
{
    [Fact]
    public void BoxEngineWrapsExactlyAtMinWidthAndEachTileKeepsItsOwnIdentity()
    {
        using var g = new Gallery(0, ["a", "a", "c"]);
        g.Arrange(960, 608, 1);
        Assert.Equal(3, g.Children.Length);
        Assert.NotSame(g.Tiles[0], g.Tiles[1]);
        var first = g.Children[0];
        Assert.Equal(304, first.Body.Width);
        Assert.Equal(16, first.Body.Top);
        Assert.Equal(328, g.Children[1].Body.X);
        Assert.Equal(648, g.Children[2].Body.X);
        int lineHeight = first.Body.Height + 16;
        Assert.Equal(16 + lineHeight, g.Height);
        g.Arrange(959, 608, 1);
        Assert.Equal(16 + lineHeight, g.Children[2].Body.Top);
        Assert.Equal(16 + 2 * lineHeight, g.Height);
        Assert.Equal(first.Tile, g.Children[0].Tile);
        Assert.True(g.Children[1].Body.Width > first.Body.Width);
        Assert.Equal(943, g.Children[2].Body.Width);
        g.Arrange(319, 608, 1);
        Assert.Equal(16 + 3 * lineHeight, g.Height);
    }

    [Fact]
    public void GalleryDoesNotConsumeTerminalRowsOrStealAlternateScreen()
    {
        using var canvas = new TerminalCanvas(new(976, 624), 1);
        var flow = canvas.Transcript;
        canvas.Screen.Feed("PS> view a b\r\n");
        var gallery = flow.Insert(new ViewRequest(["a", "b"], false));
        canvas.Screen.Feed("PS> ");
        canvas.Reflow();
        Assert.Equal(1, canvas.Screen.CursorY);
        Assert.Equal(2, flow.Placements.Count);
        Assert.Equal(40, flow.Placements[0].Body.Top);
        Assert.Equal(24 + gallery.Height, flow.Lines.Single(l => l.Index == 1).Y);
        flow.Select(gallery.Tiles[0], true);
        canvas.Reflow();
        Assert.Single(flow.Placements);
        Assert.Equal(canvas.Area, flow.Placements[0].Body);
        Assert.Empty(flow.Lines);
        flow.Cycle(-1);
        canvas.Reflow();
        Assert.Same(gallery.Tiles[1], flow.Placements[0].Tile);
        flow.Escape();
        canvas.Screen.Feed("\u001b[?1049h");
        canvas.Reflow();
        Assert.Empty(flow.Placements);
        Assert.Equal(canvas.Screen.Rows, flow.Lines.Count);
        canvas.Screen.Feed("\u001b[?1049l");
        canvas.Reflow();
        Assert.Equal(2, flow.Placements.Count);
        Assert.Same(gallery.Tiles[1], flow.Placements[1].Tile);
        canvas.Screen.Feed("\u001b[3J");
        canvas.Reflow();
        Assert.Empty(flow.Placements);
    }

    [Fact]
    public void OutputAndHistoryScrollReturnToTheSameView()
    {
        using var c = new TerminalCanvas(new(976, 624), 1);
        c.Screen.Feed("PS> view a\r\n");
        var tile = c.Transcript.Insert(new(["a"], false)).Tiles[0];
        c.Screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 70)));
        c.Reflow();
        Assert.Empty(c.Transcript.Placements);
        c.Transcript.Scroll(-5000);
        c.Reflow();
        Assert.Same(tile, Assert.Single(c.Transcript.Placements).Tile);
        c.Screen.Feed("another line\r\n");
        c.Reflow();
        Assert.Equal(40, c.Transcript.Placements[0].Body.Y);
        c.Transcript.Follow();
        c.Reflow();
        Assert.Empty(c.Transcript.Placements);
    }

    [Fact]
    public void TextSelectionCopiesContentAcrossMediaAndTrimsPadding()
    {
        using var c = new TerminalCanvas(new(976, 624), 1);
        c.Screen.Feed("åäö └\r\n");
        c.Transcript.Insert(new(["a"], false));
        c.Screen.Feed("hello");
        c.Reflow();
        c.SelectionStart = c.Transcript.CellAt(new(8 + 4 * 8, c.Transcript.Lines[1].Y));
        c.SelectionEnd = c.Transcript.CellAt(new(8, 8));
        Assert.Equal("åäö └\r\nhello", c.SelectedText());
    }
}
