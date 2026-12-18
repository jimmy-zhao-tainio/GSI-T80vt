using T80.Layout;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class CaretTests
{
    private static void AssertPromptVisible(TerminalCanvas canvas)
    {
        canvas.Reflow();
        var flow = canvas.Transcript;
        Assert.Null(flow.Focus);
        Assert.False(flow.Inspecting);
        var position = new Position(canvas.Screen.TopLine + canvas.Screen.CursorY, canvas.Screen.CursorX);
        Assert.Equal("X", canvas.Screen.GetLine(position.Line)[position.Column].Text);
        var line = Assert.Single(flow.Lines, l => l.Index == position.Line);
        var cell = new Rectangle(canvas.Area.Left + position.Column * canvas.Font.CellWidth,
            line.Y, canvas.Font.CellWidth, canvas.Font.CellHeight);
        Assert.True(canvas.Area.Contains(cell));
        Assert.Equal(position, flow.CellAt(cell.Location));
        Assert.Equal(position, flow.CellAt(new Point(cell.Right - 1, cell.Bottom - 1)));
        using var target = new Bitmap(canvas.Font.Size.Width, canvas.Font.Size.Height);
        using (var graphics = Graphics.FromImage(target)) canvas.Paint(graphics, true);
        Assert.True(cell.Contains(canvas.CaretBounds));
        Assert.Equal(Color.White.ToArgb(), target.GetPixel(cell.Left, cell.Bottom - 1).ToArgb());
    }

    [Theory]
    [InlineData(Keys.Q, false)]
    [InlineData(Keys.Escape, true)]
    public void LeavingAnOlderTileReturnsToThePrompt(Keys key, bool inspect)
    {
        using var canvas = new TerminalCanvas(new(656, 416), 1);
        var flow = canvas.Transcript;
        canvas.Screen.Feed("PS> view a\r\n");
        var tile = flow.Insert(new ViewRequest(["a"], false)).Tiles[0];
        canvas.Screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 70)) + "PS> X\u001b[D");
        canvas.Reflow();
        flow.Scroll(-5000);
        canvas.Reflow();
        flow.Press(Assert.Single(flow.Placements).Tile, MouseButtons.Left, inspect ? 2 : 1);
        canvas.Reflow();
        Assert.Same(tile, flow.Focus);
        Assert.Equal(inspect, flow.Inspecting);
        Assert.False(flow.Following);
        Assert.DoesNotContain(flow.Lines, l => l.Index == canvas.Screen.TopLine + canvas.Screen.CursorY);

        Assert.True(flow.TryLeaveViewer(key));
        AssertPromptVisible(canvas);
        Assert.True(flow.Following);
    }

    [Theory]
    [InlineData(Keys.Escape, false)]
    [InlineData(Keys.Q, true)]
    public void NonblankRowsAndGalleriesBelowTheCaretMustNotHideIt(Keys key, bool inspect)
    {
        using var canvas = new TerminalCanvas(new(1312, 832), 2);
        var flow = canvas.Transcript;
        canvas.Screen.Feed("command\r\noutput\r\n");
        flow.Insert(new ViewRequest(["before"], false));
        canvas.Screen.Feed("PS> X\r\n" + string.Concat(Enumerable.Repeat("data\r\n", 11)));
        var later = flow.Insert(new ViewRequest(["after"], false)).Tiles[0];
        canvas.Screen.Feed(string.Concat(Enumerable.Repeat("more\r\n", 10)) + "last\u001b[3;5H");
        flow.Follow();
        canvas.Reflow();
        Assert.DoesNotContain(flow.Lines, l => l.Index == 2);
        Assert.Contains(flow.Placements, p => p.Tile == later);
        flow.Select(later, inspect);
        canvas.Reflow();
        Assert.True(flow.TryLeaveViewer(key));
        AssertPromptVisible(canvas);

        // A subsequent keystroke follows the prompt. Explicit scroll still
        // reaches the output below it.
        flow.Follow();
        AssertPromptVisible(canvas);
        flow.Seek(1);
        canvas.Reflow();
        Assert.Contains(flow.Lines, l => l.Index == 24);
    }

    [Fact]
    public void EditorCanReturnToTheCaretWithoutAFocusedTile()
    {
        using var canvas = new TerminalCanvas(new(656, 416), 1);
        canvas.Screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 70)) + "PS> X\u001b[D");
        canvas.Reflow();
        canvas.Transcript.Seek(0);
        canvas.Reflow();
        Assert.False(canvas.Transcript.Following);
        Assert.Null(canvas.Transcript.Focus);
        canvas.Transcript.ReturnToCaret();
        AssertPromptVisible(canvas);
    }

    [Fact]
    public void ClickingOutsideAndTypingQAtThePromptPreserveScrollback()
    {
        using var canvas = new TerminalCanvas(new(656, 416), 1);
        var flow = canvas.Transcript;
        var tile = flow.Insert(new ViewRequest(["a"], false)).Tiles[0];
        canvas.Screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 70)));
        canvas.Reflow();
        flow.Seek(0);
        canvas.Reflow();
        var original = flow.Lines.ToArray();
        flow.Select(tile);
        flow.Escape();
        Assert.False(flow.TryLeaveViewer(Keys.Q));
        canvas.Reflow();
        Assert.False(flow.Following);
        Assert.Equal(original, flow.Lines);
    }
}
