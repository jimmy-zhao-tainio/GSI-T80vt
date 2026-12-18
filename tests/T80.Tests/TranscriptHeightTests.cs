using T80.Screen;
using Xunit;

namespace T80.Tests;

public sealed class TranscriptHeightTests
{
    private const string View = @"PS> view .\VI.md", Edit = @"PS> vi .\VI.md", Prompt = "PS> ";
    private static Size SizeFor(int columns, int rows, int scale = 1) =>
        new((columns + 2) * 8 * scale, (rows + 1) * 16 * scale);

    private static string Text(TerminalScreen screen, long line) =>
        string.Concat(screen.GetLine(line).Select(c => c.Text)).TrimEnd();

    // ConPTY redraws from its first live row after growth. It leaves the
    // previously scrolled lines to the terminal's own history.
    private static void Repaint(TerminalScreen screen, int first)
    {
        var rows = Enumerable.Range(first, 36 - first).Select(i => "row " + i)
            .Concat([View, Edit, Prompt]).ToList();
        int cursor = rows.Count;
        while (rows.Count < screen.Rows) rows.Add("");
        screen.Feed($"\e[?25l\e[8;{screen.Rows};{screen.Columns}t\e[H");
        screen.Feed(string.Join("\e[K\r\n", rows) + $"\e[K\e[{cursor};5H\e[?25h");
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(145, 2)]
    public async Task GrowthAndHostRepaintKeepTheGalleryBeforeTheEditorCommand(int width, int scale)
    {
        using var canvas = new TerminalCanvas(SizeFor(100, 20), 1);
        var screen = canvas.Screen;
        var flow = canvas.Transcript;
        for (int i = 1; i <= 35; i++) screen.Feed($"row {i}\r\n");
        screen.Feed(View + "\r\n");
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(file, string.Concat(Enumerable.Repeat("# Heading\n\nParagraph\n\n", 30)));
            var tile = Assert.Single(flow.Insert(new([file], false)).Tiles);
            await tile.Load();
            Assert.True(tile.Markdown);
            screen.Feed(Edit + "\r\n" + Prompt);
            canvas.Reflow();
            Assert.Equal((18L, 19), (screen.TopLine, screen.CursorY));

            canvas.Resize(SizeFor(width, 50, scale), scale);
            Repaint(screen, 19);
            flow.ReturnToCaret();
            canvas.Reflow();

            Assert.Equal((0L, 18L, 19), (screen.FirstLine, screen.TopLine, screen.CursorY));
            Assert.Equal("row 1", Text(screen, 0));
            Assert.Equal("row 18", Text(screen, 17));
            Assert.Equal(View, Text(screen, 35));
            Assert.Equal(Edit, Text(screen, 36));
            Assert.Equal(Prompt.TrimEnd(), Text(screen, 37));
            int row = canvas.Font.CellHeight;
            var placement = Assert.Single(flow.Placements);
            Assert.Same(tile, placement.Tile);
            Assert.Equal(canvas.Area.Top + row, placement.Body.Top);
            Assert.Equal(46 * row, placement.Body.Height);
            Assert.Equal(placement.Body.Bottom + row, Assert.Single(flow.Lines, l => l.Index == 36).Y);
            Assert.Equal(canvas.Area.Bottom - row, Assert.Single(flow.Lines, l => l.Index == 37).Y);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ShrinkArchivesOnlyRowsAboveTheCursorAndRegrowthLeavesThemInHistory()
    {
        using var canvas = new TerminalCanvas(SizeFor(100, 20), 1);
        var screen = canvas.Screen;
        for (int i = 1; i <= 35; i++) screen.Feed($"row {i}\r\n");
        screen.Feed($"{View}\r\n{Edit}\r\n{Prompt}");
        canvas.Resize(SizeFor(100, 9), 1);
        Repaint(screen, 30);
        Assert.Equal((29L, 8), (screen.TopLine, screen.CursorY));
        Assert.Equal("row 29", Text(screen, 28));
        Assert.Equal("row 30", Text(screen, 29));

        canvas.Resize(SizeFor(100, 20), 1);
        Assert.Equal((29L, 8), (screen.TopLine, screen.CursorY));
        Assert.Equal(Edit, Text(screen, 36));
        Assert.Equal("", Text(screen, 38));
        canvas.Resize(SizeFor(100, 12), 1);
        Assert.Equal((29L, 8), (screen.TopLine, screen.CursorY));
        canvas.Transcript.Seek(0);
        canvas.Reflow();
        Assert.Equal(0L, canvas.Transcript.Lines[0].Index);
        Assert.Equal("row 1", Text(screen, 0));
    }
}
