using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViWrapTests
{
    private static Document Source(string source)
    {
        var doc = new Document();
        doc.Replace(0, 0, source, 0, 0);
        return doc;
    }

    // Specify the expected screen directly, independently of CellLine.
    private static void Frame(ViPane pane, int width, string[] rows, Point? insert = null)
    {
        var size = new Size(width * 8, rows.Length * 16);
        using var font = new VgaSurface(size, 1);
        using var image = new Bitmap(size.Width, size.Height);
        using var expected = new Bitmap(size.Width, size.Height);
        pane.Place(new Rectangle(Point.Empty, size), 8, 16);
        font.Clear();
        pane.Draw(font, true, insert.HasValue, insert.HasValue, -1, -1);
        using (var g = Graphics.FromImage(image)) font.Present(g);
        font.Clear();
        for (int i = 0; i < rows.Length; i++)
            font.Print(rows[i], 0, i * 16, size.Width, VgaSurface.White);
        if (insert is Point p) font.Fill(new Rectangle(p.X * 8, p.Y * 16, 2, 16), VgaSurface.White);
        using (var g = Graphics.FromImage(expected)) font.Present(g);
        for (int y = 0; y < size.Height; y++)
            for (int x = 0; x < size.Width; x++)
                Assert.Equal(expected.GetPixel(x, y).ToArgb(), image.GetPixel(x, y).ToArgb());
    }

    [Fact]
    public void WrapKeepsWholeWordsUntilHardBreakAndNeverEditsTheDocument()
    {
        var doc = Source("one two endlessword\nnext");
        var original = doc.Text;
        using var pane = new ViPane(doc) { SoftWrap = true };
        Frame(pane, 6, ["one", "two", "endles", "sword", "next"]);
        pane.Pick(5, 0); // Padding belongs to the final space of this row.
        Assert.Equal(3, pane.Caret);
        pane.Pick(1, 1);
        Assert.Equal(5, pane.Caret);
        Assert.Equal(5, pane.Column);
        Assert.Equal(1, pane.VisualColumn);
        Assert.Equal(9, pane.MoveRows(1, 1, false, 1));
        Assert.Equal(1, pane.MoveRows(-1, 1, false, 1));
        Assert.Equal(15, pane.MoveRows(2, 1, false, 1));
        Assert.Equal(21, pane.MoveRows(3, 1, false, 1));
        Frame(pane, 8, ["one two", "endlessw", "ord", "next"]);
        Assert.Equal(5, pane.VisualColumn);
        Assert.Same(original, doc.Text);
    }

    [Fact]
    public void TabsUseLogicalStopsAndSurrogatePairsStayInOneCell()
    {
        using var pane = new ViPane(Source("A\t\U0001F4BAx\n\U0001F4BA")) { SoftWrap = true };
        Frame(pane, 4, ["A", "", "\U0001F4BAx", "\U0001F4BA"]);
        pane.Pick(3, 1);
        Assert.Equal(1, pane.Caret);
        Assert.Equal(1, pane.Position(0, 7));
        Assert.Equal(2, pane.Position(0, 8));
        Assert.Equal(2, pane.MoveRows(1, 0, false, 1));
        pane.Pick(1, 2);
        Assert.Equal(4, pane.Caret);
        Assert.Equal(9, pane.Column);
        Assert.Equal(1, pane.VisualColumn);
        Assert.Equal(6, pane.MoveRows(1, 3, false, 1));
        Assert.Equal(8, pane.MoveRows(1, 3, true, 1));
    }

    [Fact]
    public void ManualScrollRevealAndCenterCountScreenRowsWithinTheSameLine()
    {
        using var pane = new ViPane(Source("0123456789abcdefghij\nX")) { SoftWrap = true };
        Frame(pane, 4, ["0123", "4567", "89ab"]);
        pane.Scroll(1);
        Frame(pane, 4, ["4567", "89ab", "cdef"]);
        Assert.Equal(0, pane.Top);
        Assert.Equal(0, pane.Caret);
        pane.Scroll(int.MaxValue);
        Frame(pane, 4, ["cdef", "ghij", "X"]);
        pane.Scroll(int.MinValue);
        pane.Caret = 12;
        Frame(pane, 4, ["4567", "89ab", "cdef"]);
        pane.Center();
        Frame(pane, 4, ["89ab", "cdef", "ghij"]);
        pane.Pick(1, 1);
        Assert.Equal(13, pane.Caret);
        pane.Scroll(-2);
        Frame(pane, 4, ["0123", "4567", "89ab"]);
        pane.Reveal();
        Frame(pane, 4, ["4567", "89ab", "cdef"]);
    }

    [Fact]
    public void PromptAndResizeRoundTripsKeepTheManualScrollAnchor()
    {
        using var panes = new ViPanes(Source(new string('x', 160)));
        var pane = panes.Current;
        pane.SoftWrap = true;
        using var font = new VgaSurface(new Size(48, 64), 1);
        void Draw(int width, string? prompt = null, string? message = null)
        {
            font.Clear();
            panes.Draw(font, new Rectangle(0, 0, width * 8, 64), true, false, prompt, message, -1, -1);
        }
        Draw(4);
        pane.Scroll(5);
        Draw(4, ":set");
        Assert.Equal(3, pane.Rows);
        Draw(6, message: "written");
        Draw(4);
        Assert.Equal(4, pane.Rows);
        Assert.Equal(0, pane.Caret);
        pane.Pick(0, 0);
        Assert.Equal(20, pane.Caret);
    }

    [Fact]
    public void ExactlyFullLinesOnlyGainAContinuationForTheActiveInsertCaret()
    {
        using var pane = new ViPane(Source("abcd\nefgh\nij")) { SoftWrap = true, Caret = 4 };
        Frame(pane, 4, ["abcd", "", "efgh"], new Point(0, 1));
        Assert.Equal(4, pane.Column);
        Assert.Equal(0, pane.VisualColumn);
        Assert.Equal(0, pane.MoveRows(-1, 0, true, 2));
        Assert.Equal(5, pane.MoveRows(1, 0, true, 2));
        pane.Caret = 3; // ViDesk enters normal mode before dispatching a click.
        pane.Pick(0, 2);
        Assert.Equal(5, pane.Caret);
        pane.Pick(0, 1);
        Assert.Equal(4, pane.Caret);
        Frame(pane, 4, [""], Point.Empty);
        pane.Caret = 3;
        Frame(pane, 4, ["abcd", "efgh", "ij"]);
    }

    [Fact]
    public void HorizontalPanCanClipATabAndRevealingTheCaretRestoresIt()
    {
        using var pane = new ViPane(Source("\tabcdefgh"));
        Assert.False(pane.SoftWrap);
        Frame(pane, 5, [""]);
        pane.ScrollHorizontal(6);
        Frame(pane, 5, ["  abc"]);
        Assert.Equal(6, pane.Left);
        pane.Pick(1, 0);
        Assert.Equal(0, pane.Caret);
        pane.Pick(2, 0);
        Assert.Equal(1, pane.Caret);
        pane.ScrollHorizontal(int.MaxValue);
        Frame(pane, 5, ["defgh"]);
        pane.Reveal();
        Frame(pane, 5, ["abcde"]);
        pane.SoftWrap = true;
        pane.ScrollHorizontal(7);
        Assert.Equal(0, pane.Left);
        Frame(pane, 5, ["", "abcde", "fgh"]);
    }

    [Fact]
    public void VerticalScrollingKeepsManualPanAcrossShortRows()
    {
        using var pane = new ViPane(Source("abcdefghij\nX\nY\n0123456789"));
        Frame(pane, 4, ["abcd"]);
        pane.ScrollHorizontal(5);
        Frame(pane, 4, ["fghi"]);
        pane.Scroll(1);
        Frame(pane, 4, [""]);
        Assert.Equal(5, pane.Left);
        pane.Scroll(2);
        Frame(pane, 4, ["5678"]);
        Frame(pane, 10, ["0123456789"]);
        pane.SetDocument(Source("A\nB"));
        pane.ScrollHorizontal(5);
        Assert.Equal(0, pane.Left);
    }

    [Fact]
    public void WrapToggleKeepsPannedTextVisibleAndOnlyFollowsWhenRevealed()
    {
        using var pane = new ViPane(Source("0123456789abcdefghij\nX"));
        Frame(pane, 4, ["0123", "X"]);
        pane.ScrollHorizontal(9);
        Frame(pane, 4, ["9abc", ""]);
        pane.SoftWrap = true;
        Frame(pane, 4, ["89ab", "cdef"]);
        pane.Scroll(1);
        Frame(pane, 4, ["cdef", "ghij"]);
        pane.SoftWrap = false;
        Frame(pane, 4, ["cdef", ""]);
        Assert.Equal(0, pane.Caret);
        pane.Caret = 15;
        pane.SoftWrap = true;
        Frame(pane, 4, ["89ab", "cdef"]);
        pane.SoftWrap = false;
        Frame(pane, 4, ["cdef", ""]);
    }

    [Fact]
    public void SplitCopiesWrapButReflowsAndTracksTheSharedSourceIndependently()
    {
        var doc = Source("0123456789abcdefghij");
        using var panes = new ViPanes(doc);
        var original = panes.Current;
        original.SoftWrap = true;
        panes.Split(true);
        var copy = panes.Current;
        Assert.True(copy.SoftWrap);
        Frame(original, 5, ["01234", "56789"]);
        copy.SoftWrap = false;
        Frame(copy, 8, ["01234567"]);
        original.Scroll(1);
        copy.ScrollHorizontal(7);
        doc.Replace(0, 0, "AAAAA", 0, 5);
        Frame(original, 5, ["56789", "abcde"]);
        Frame(copy, 8, ["23456789"]);
        Assert.True(original.SoftWrap);
        Assert.Equal(0, original.Left);
        Assert.Equal(7, copy.Left);
        doc.Undo();
        Frame(original, 5, ["56789", "abcde"]);
        Frame(copy, 8, ["789abcde"]);
    }

    [Fact]
    public void VeryLongLineCanBeNavigatedFromTheTailAndReflowedAfterEditing()
    {
        var doc = Source(new string('a', 200_000) + "xyz");
        using var pane = new ViPane(doc) { SoftWrap = true, Caret = 200_002 };
        Frame(pane, 8, ["aaaaaaaa", "xyz"]);
        for (int i = 0; i < 100; i++)
            Assert.Equal(199_994, pane.MoveRows(-1, 2, false, 0));
        Assert.Equal(2, pane.VisualColumn);
        doc.Replace(0, 0, "B", 0, 1);
        Frame(pane, 8, ["aaaaaaaa", "axyz"]);
        Assert.Equal(3, pane.VisualColumn);
        Assert.Equal(200_003, pane.Caret);
    }
}
