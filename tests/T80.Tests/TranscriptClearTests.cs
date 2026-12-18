using T80.Layout;
using T80.Lisp;
using T80.Terminal;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class TranscriptClearTests
{
    [Fact]
    public async Task QuittingViAfterShellClearCannotLeaveAnOldMarkdownPreviewBelowThePrompt()
    {
        using var canvas = new TerminalCanvas(new(1056, 800), 1);
        var screen = canvas.Screen;
        var flow = canvas.Transcript;
        string path = Path.Combine(AppContext.BaseDirectory, "samples", "Calibration.md");
        screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 10)) + @"PS> view .\VI.md" + "\r\n");
        var tile = Assert.Single(flow.Insert(new ViewRequest([path], false)).Tiles);
        await tile.Load();
        Assert.True(tile.Markdown);
        screen.Feed("PS> ");
        canvas.Reflow();
        Assert.True(Assert.Single(flow.Placements).Body.Top > canvas.Area.Top + 2 * canvas.Font.CellHeight);

        // PSReadLine Ctrl+L on ConPTY erases the visible display, sweeps
        // the grid and redraws the prompt. It does not erase scrollback.
        screen.Feed("\e[2J\e[?25l\e[H" + string.Concat(Enumerable.Repeat("\e[K\r\n", screen.Rows - 1)) +
            "\e[K\e[12;5H\e[?25h\e[?25l\e[HPS> \e[?25hvi .\\VI.md\r\nPS> ");
        canvas.Reflow();
        using var image = new LispSession();
        using var editor = new ViDesk(image, canvas.Reflow);
        editor.LastPaneClosed = flow.ReturnToCaret;
        editor.Open(path);
        editor.Type(':');
        editor.Type('q');
        editor.Key(Keys.Enter);
        Assert.False(editor.Visible);
        Assert.Empty(flow.Placements);
        Assert.False(flow.Contains(tile));
        Assert.False(tile.Loaded);
        Assert.Equal(0, flow.ScrollRange);
        Assert.Equal(canvas.Area.Top + canvas.Font.CellHeight, flow.Lines.Single(l => l.Index == 1).Y);
    }

    [Fact]
    public void ConPtyResizeRedrawAndAlternateScreenDoNotClearTheMainGallery()
    {
        using var canvas = new TerminalCanvas(new(816, 432), 1);
        var screen = canvas.Screen;
        var flow = canvas.Transcript;
        screen.Feed("PS> view a\r\n");
        var tile = Assert.Single(flow.Insert(new ViewRequest(["a"], false)).Tiles);
        screen.Feed("PS> ");
        canvas.Resize(new(688, 432), 1);
        screen.Feed("\e[?25l\e[8;26;84t\e[HPS> view a\e[K\r\nPS> \e[K\r\n" +
            string.Concat(Enumerable.Repeat("\e[K\r\n", screen.Rows - 3)) + "\e[K\e[2;5H\e[?25h");
        canvas.Reflow();
        Assert.Same(tile, Assert.Single(flow.Placements).Tile);
        screen.Feed("\e[?1049h\e[2J\e[?1049l");
        canvas.Reflow();
        Assert.Same(tile, Assert.Single(flow.Placements).Tile);
        Assert.Equal(canvas.Area.Y + 32, flow.Placements[0].Body.Top);
        Assert.Equal(flow.Placements[0].Body.Bottom + 16, flow.Lines.Single(l => l.Index == 1).Y);
    }

    [Fact]
    public void ClearingTheVisibleGridPreservesOlderScrollbackAndDropsOnlyAffectedLinksAndTiles()
    {
        using var canvas = new TerminalCanvas(new(656, 416), 1);
        var screen = canvas.Screen;
        var flow = canvas.Transcript;
        screen.Feed("old.md\r\n");
        flow.AttachLinks([new ListingEntry("old.md", "old.md", false)]);
        var archived = Assert.Single(flow.Insert(new ViewRequest(["old.md"], false)).Tiles);
        screen.Feed(string.Concat(Enumerable.Repeat("output\r\n", screen.Rows + 5)) + "new.md\r\n");
        flow.AttachLinks([new ListingEntry("new.md", "new.md", false)]);
        var current = Assert.Single(flow.Insert(new ViewRequest(["new.md"], true)).Tiles);
        var newLine = screen.TopLine + screen.CursorY - 1;
        Assert.True(screen.TopLine > 1);
        canvas.Reflow();
        Assert.Same(current, flow.Focus);

        // A later repaint with the same text must not revive a stale link.
        screen.Feed($"\e[2J\e[{newLine - screen.TopLine + 1};1Hnew.md\r\nPS> ");
        canvas.Reflow();
        Assert.False(flow.Inspecting);
        Assert.Null(flow.Focus);
        Assert.False(flow.Contains(current));
        Assert.True(flow.Contains(archived));
        int y = flow.Lines.Single(l => l.Index == newLine).Y;
        Assert.Null(flow.LinkAt(new(canvas.Area.X, y)));
        flow.Seek(0);
        canvas.Reflow();
        Assert.Same(archived, Assert.Single(flow.Placements).Tile);
        Assert.Equal("old.md", flow.LinkAt(canvas.Area.Location)?.Path);
    }
}
