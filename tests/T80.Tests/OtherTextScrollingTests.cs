using T80.Lisp;
using T80.Views;
using Xunit;

namespace T80.Tests;

public sealed class OtherTextScrollingTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LispHorizontalMotionClampsAndPickingUsesScreenCells(int scale)
    {
        var editor = new EditorView();
        editor.Open("A\t😀xyz");
        Assert.False(editor.Wrap);
        using var font = new VgaSurface(new Size(128 * scale, 64 * scale), scale);
        var bounds = new Rectangle(9, 7, 5 * font.CellWidth, font.CellHeight);
        editor.Draw(font, bounds, false);
        editor.ScrollHorizontal(int.MaxValue);
        editor.Draw(font, bounds, false);
        editor.Pick(bounds.Location, false);
        Assert.Equal(1, editor.Buffer.Caret); // Last cell of the tab.
        editor.Pick(new Point(bounds.Left + font.CellWidth, bounds.Top), false);
        Assert.Equal(2, editor.Buffer.Caret);
        editor.Move(Keys.Right, true, false);
        Assert.Equal("😀", editor.Buffer.Selected);
        editor.Move(Keys.Left, false, false);
        Assert.Equal(2, editor.Buffer.Caret);
        editor.ScrollHorizontal(int.MinValue);
        editor.Draw(font, bounds, false);
        editor.Pick(bounds.Location, false);
        Assert.Equal(0, editor.Buffer.Caret);
    }

    [Fact]
    public void LispWordWrapUsesVisualRowsForClicksAndMovesAndPhysicalOffsetsForSelectionsAndErrors()
    {
        var editor = new EditorView { Wrap = true };
        const string source = "one two\nabcdefghi";
        editor.Open(source);
        using var font = new VgaSurface(new Size(6 * 8, 4 * 16), 1);
        var bounds = new Rectangle(Point.Empty, font.Size);
        editor.Draw(font, bounds, false);
        editor.ScrollHorizontal(999);
        editor.Pick(new Point(8, 16), false);
        Assert.Equal(5, editor.Buffer.Caret);
        editor.Move(Keys.Home, false, false);
        Assert.Equal(4, editor.Buffer.Caret);
        editor.Move(Keys.End, true, false);
        Assert.Equal("two", editor.Buffer.Selected);
        editor.Move(Keys.Down, true, false);
        Assert.Equal("two\nabc", editor.Buffer.Selected);
        editor.Move(Keys.End, false, false);
        Assert.Equal(13, editor.Buffer.Caret);
        editor.Move(Keys.Right, false, false);
        Assert.Equal(14, editor.Buffer.Caret);
        editor.Move(Keys.Home, true, true);
        Assert.Equal("one two\nabcdef", editor.Buffer.Selected);
        editor.Move(Keys.PageDown, false, false);
        Assert.Equal(8, editor.Buffer.Caret);
        editor.Error(15, "missing");
        Assert.Equal("2,8   missing", editor.Message);
        Assert.Equal(source, editor.Buffer.Text);
    }

    [Fact]
    public void LispWrappedScrollStaysPutUntilAnEditAndReflowsTheEditedBuffer()
    {
        var editor = new EditorView { Wrap = true };
        editor.Open("abcdefghijkl");
        using var surface = new VgaSurface(new Size(4 * 8, 2 * 16), 1);
        var bounds = new Rectangle(Point.Empty, surface.Size);
        editor.Draw(surface, bounds, false);
        editor.Scroll(int.MaxValue);
        editor.Draw(surface, bounds, false);
        editor.Pick(bounds.Location, false);
        Assert.Equal(4, editor.Buffer.Caret);
        editor.Buffer.Select(0, 8);
        editor.Buffer.Insert("xx\n");
        editor.Clear();
        editor.Draw(surface, bounds, false);
        editor.Pick(new Point(8, 16), false);
        Assert.Equal(4, editor.Buffer.Caret);
        Assert.Equal("xx\nijkl", editor.Buffer.Text);
    }

    [Fact]
    public void FullWrappedLineHasAnEndCaretInsideTheAllocatedArea()
    {
        var editor = new EditorView { Wrap = true };
        editor.Open("    ");
        editor.Move(Keys.End, false, false);
        using var surface = new VgaSurface(new Size(40, 32), 1);
        using var image = new Bitmap(40, 32);
        using var graphics = Graphics.FromImage(image);
        surface.Clear();
        editor.Draw(surface, new Rectangle(0, 0, 32, 32), true);
        surface.Present(graphics);
        Assert.Equal(VgaSurface.White, image.GetPixel(31, 0).ToArgb());
        Assert.Equal(VgaSurface.Black, image.GetPixel(32, 0).ToArgb());
        Assert.Equal(VgaSurface.Black, image.GetPixel(0, 16).ToArgb());
    }

    [Fact]
    public void RepeatedWidthChangesDoNotDriftThroughAParagraph()
    {
        var view = new TextViewport(["abcdefghijklmnopqrstuvwxyz0123456789"]) { Wrap = true };
        view.Measure(4, 1);
        view.Scroll(0, 5);
        Assert.Equal(20, view.Visible().First().Index);
        for (int i = 0; i < 5; i++)
        {
            view.Measure(6, 1);
            Assert.Equal(18, view.Visible().First().Index);
            view.Measure(4, 1);
            Assert.Equal(20, view.Visible().First().Index);
        }
        view.Scroll(0, -2);
        view.Measure(5, 1);
        Assert.Equal(10, view.Visible().First().Index);
    }

    [Fact]
    public void WordWrapAndResizeKeepTheFirstVisibleCharacterInView()
    {
        var view = new TextViewport(["0123456789abcde"]);
        view.Measure(4, 1);
        view.Scroll(8, 0);
        view.Wrap = true;
        view.Scroll(int.MaxValue, 0);
        Assert.Equal((0, 2), (view.Left, view.Top));
        Assert.Equal(8, view.Visible().First().Index);
        view.Measure(3, 1);
        Assert.Equal(new[] { 6, 7, 8 }, view.Visible().Select(c => c.Index));
        view.Wrap = false;
        view.Measure(3, 1);
        Assert.Equal((6, 0), (view.Left, view.Top));
        view.Measure(15, 1);
        Assert.Equal((0, 0), (view.Left, view.Top));
    }

    [Fact]
    public async Task PassiveResultKeysAndWheelShareTheSameViewportBelowTheFixedSource()
    {
        using var session = new LispSession();
        const string output = "    ████\n█\n  █\n   █";
        using var result = new Result(session, session.Generation, new Reply(output), " █");
        Assert.False(result.Active);
        Assert.False(result.Wrap);
        using var surface = new VgaSurface(new Size(32, 48), 1);
        using var image = new Bitmap(32, 48);
        using var graphics = Graphics.FromImage(image);
        void Check(string first, string second)
        {
            surface.Clear();
            result.Draw(surface, new Rectangle(Point.Empty, surface.Size));
            surface.Present(graphics);
            string[] rows = [" █  ", first, second];
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < 4; x++)
            {
                int ink = y == 0 ? VgaSurface.Dim : VgaSurface.White;
                int expected = rows[y][x] == '█' ? ink : VgaSurface.Black;
                Assert.Equal(expected, image.GetPixel(8 * x + 4, 16 * y + 8).ToArgb());
            }
        }

        Check("    ", "█   ");
        await result.Send("RIGHT");
        Check("████", "    ");
        result.Scroll(-3, 0);
        Check("   █", "    ");
        await result.Send("LEFT");
        await result.Send("END");
        Check("  █ ", "   █");
        result.Scroll(0, -1);
        Check("█   ", "  █ ");
        await result.Send("HOME");
        result.Wrap = true;
        Check("    ", "████");
        await result.Send("RIGHT");
        result.Scroll(8, 1);
        Check("████", "█   ");
        await result.Send("PAGEDOWN");
        Check("  █ ", "   █");
        await result.Send("PAGEUP");
        Check("████", "█   ");
        Assert.Equal(output, result.Value);
    }

    [Fact]
    public async Task RepeatedFilePreviewsHaveIndependentWrapAndClampedScroll()
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "    ████\n\t█");
            using var first = new Tile(path);
            using var second = new Tile(path) { Wrap = true };
            await Task.WhenAll(first.Load(), second.Load());
            Assert.True(first.IsText);
            Assert.False(first.Wrap);
            Assert.Equal(2, second.TextRows);
            using var surface = new VgaSurface(new Size(48, 48), 1);
            using var image = new Bitmap(48, 48);
            using var graphics = Graphics.FromImage(image);
            var area = new Rectangle(8, 8, 32, 16);
            int Pixel(Tile tile, int column)
            {
                surface.Clear();
                tile.DrawText(surface, area);
                surface.Present(graphics);
                return image.GetPixel(area.Left + 8 * column + 4, area.Top + 8).ToArgb();
            }

            first.ScrollText(area, int.MaxValue, 0, 16);
            Assert.Equal(VgaSurface.White, Pixel(first, 3));
            Assert.Equal(VgaSurface.Black, Pixel(first, 4));
            Assert.Equal(VgaSurface.Black, Pixel(second, 0));
            second.ScrollText(area, int.MaxValue, 1, 16);
            Assert.Equal(VgaSurface.White, Pixel(second, 3));
            second.ScrollText(area, 0, int.MaxValue, 16);
            Assert.Equal(VgaSurface.White, Pixel(second, 0));
            Assert.Equal(VgaSurface.Black, Pixel(second, 1));
            second.Reset();
            Assert.True(second.Wrap);
            Assert.Equal(VgaSurface.Black, Pixel(second, 0));
            Assert.Equal(VgaSurface.White, Pixel(first, 0));
        }
        finally { File.Delete(path); }
    }
}
