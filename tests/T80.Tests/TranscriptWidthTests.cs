using T80.Layout;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class TranscriptWidthTests
{
    // ConPTY redraws from home, erasing the padding on each row, before
    // returning to the input point and making the cursor visible again.
    private static void Repaint(TerminalCanvas canvas, int width, params string[] rows)
    {
        canvas.Resize(new((width + 2) * 8, 21 * 16), 1);
        var screen = canvas.Screen;
        screen.Feed("\e[?25l\e[H");
        foreach (var row in rows)
        {
            screen.Feed(row);
            screen.Feed("\e[K\r\n");
            canvas.Reflow();
        }
        screen.Feed(string.Concat(Enumerable.Repeat("\e[K\r\n", 19 - screen.CursorY)) +
            $"\e[K\e[{rows.Sum(s => (s.Length + width - 1) / width)};5H\e[?25h");
        canvas.Transcript.ReturnToCaret();
        canvas.Reflow();
    }

    [Fact]
    public void RewrappedCommandsRetainTheirOwnBlocksBeforeViAndTheFollowingPrompt()
    {
        const string prelude = "some fairly long output that wraps twice";
        const string view = "PS> view .\\same-document.md";
        const string vi = "PS> vi .\\same-document.md";
        using var canvas = new TerminalCanvas(new(18 * 8, 21 * 16), 1);
        var flow = canvas.Transcript;
        canvas.Screen.Feed(prelude + "\r\n" + view + "\r\n");
        var first = flow.Insert(new ViewRequest(["a"], false));
        canvas.Screen.Feed(view + "\r\n");
        var second = flow.Insert(new ViewRequest(["b"], false));
        canvas.Screen.Feed(vi + "\r\nPS> ");
        canvas.Reflow();
        Assert.Equal(5, first.BeforeLine);
        Assert.Equal(7, second.BeforeLine);

        Repaint(canvas, 70, prelude, view, view, vi, "PS> ");
        Assert.Equal(2, first.BeforeLine);
        Assert.Equal(3, second.BeforeLine);
        var last = flow.Placements.Single(p => p.Tile == second.Tiles[0]);
        Assert.Equal(last.Body.Bottom + canvas.Font.CellHeight, flow.Lines.Single(l => l.Index == 3).Y);
        Assert.True(last.Body.Bottom < flow.Lines.Single(l => l.Index == 4).Y);

        Repaint(canvas, 16, prelude, view, view, vi, "PS> ");
        Assert.Equal(5, first.BeforeLine);
        Assert.Equal(7, second.BeforeLine);
        Assert.Same(second.Tiles[0], flow.Placements.Last().Tile);
    }

    [Fact]
    public void ResizeBurstUsesTheOriginalTextEvenIfTheIntermediateSizeClipsIt()
    {
        const string command = "PS> view .\\a-document-with-a-long-name.md";
        using var canvas = new TerminalCanvas(new(72 * 8, 21 * 16), 1);
        canvas.Screen.Feed(command + "\r\n");
        var tile = canvas.Transcript.Insert(new ViewRequest(["a"], false));
        canvas.Screen.Feed("PS> ");
        canvas.Resize(new(10 * 8, 21 * 16), 1);
        Repaint(canvas, 20, command, "PS> ");
        Assert.Equal(3, tile.BeforeLine);
    }
}
