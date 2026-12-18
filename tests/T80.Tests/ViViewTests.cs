using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViViewTests
{
    private static Document Source(string source)
    {
        var doc = new Document();
        doc.Replace(0, 0, source, 0, 0);
        return doc;
    }

    private static void Draw(ViPanes panes, VgaSurface surface, Rectangle area)
    {
        surface.Clear();
        panes.Draw(surface, area, true, false, null, null, -1, -1);
    }

    [Fact]
    public void MixedSplitsKeepSpatialFocusAndCollapseOnlyTheClosedBranch()
    {
        using var panes = new ViPanes(new Document());
        var left = panes.Current;
        panes.Split(true);
        var right = panes.Current;
        panes.Split(false);
        var lower = panes.Current;
        using var surface = new VgaSurface(new Size(700, 450), 1);
        var area = new Rectangle(8, 8, 81 * 8, 25 * 16);
        Draw(panes, surface, area);
        Assert.Equal(new Rectangle(8, 8, 320, 400), left.Bounds);
        Assert.Equal(new Rectangle(336, 8, 320, 192), right.Bounds);
        Assert.Equal(new Rectangle(336, 216, 320, 192), lower.Bounds);
        panes.Focus("up");
        Assert.Same(right, panes.Current);
        panes.Focus("left");
        Assert.Same(left, panes.Current);
        panes.Focus("right");
        Assert.Same(right, panes.Current);
        panes.Focus("down");
        Assert.Same(lower, panes.Current);
        panes.Switch(1);
        Assert.Same(left, panes.Current);

        Draw(panes, surface, new Rectangle(8, 8, 8, 16));
        Assert.Equal(new Rectangle(8, 8, 8, 16), left.Bounds);
        Assert.True(right.Bounds.IsEmpty);
        panes.Switch(-1);
        Assert.Equal(new Rectangle(8, 8, 8, 16), lower.Bounds);
        Draw(panes, surface, area);
        Assert.Equal(new Rectangle(336, 216, 320, 192), lower.Bounds);
        panes.Close();
        Assert.Same(right, panes.Current);
        Assert.Equal(new Rectangle(336, 8, 320, 400), right.Bounds);
        panes.Only();
        Assert.Same(right, Assert.Single(panes.All));
        Assert.Equal(area, right.Bounds);
    }

    [Fact]
    public void SharedEditsTrackEachCaretAndTheManuallyScrolledLineThroughUndo()
    {
        var doc = Source(string.Join('\n', Enumerable.Range(0, 40).Select(i => $"line {i:00}")));
        using var panes = new ViPanes(doc);
        var a = panes.Current;
        a.Caret = doc.Text.Start(2) + 1;
        panes.Split(true);
        var b = panes.Current;
        Assert.Equal(a.Caret, b.Caret);
        b.Caret = doc.Text.Start(20) + 3;
        using var surface = new VgaSurface(new Size(328, 80), 1);
        var area = new Rectangle(Point.Empty, surface.Size);
        Draw(panes, surface, area);
        Assert.Equal(0, a.Top);
        Assert.Equal(16, b.Top);
        panes.Scroll(-10);
        int before = b.Caret;
        doc.Replace(0, 0, "heading\n", 0, 8);
        Draw(panes, surface, area);
        Assert.Equal(doc.Text.Start(3) + 1, a.Caret);
        Assert.Equal(before + 8, b.Caret);
        Assert.Equal(7, b.Top);
        doc.Undo();
        Draw(panes, surface, area);
        Assert.Equal(before, b.Caret);
        Assert.Equal(6, b.Top);
        b.Reveal();
        Draw(panes, surface, area);
        Assert.Equal(16, b.Top);
        b.Center();
        Assert.Equal(18, b.Top);
        panes.SetDocument(new Document());
        doc.Redo();
        Assert.Equal(0, b.Caret);
        Assert.Equal(doc.Text.Start(3) + 1, a.Caret);
    }

    [Fact]
    public void LispMatchingSkipsCharacterLiteralsStringsSymbolsAndNestedComments()
    {
        const string s = "go (a ; )\n\"str )\n \\\" )\" #\\) \\) |x )|\n#| ) #| (\n |# ) |# (b))";
        var doc = Source(s);
        using var pane = new ViPane(doc);
        Assert.Equal(s.Length - 1, pane.Match(0));
        Assert.Equal(3, pane.Match(s.Length - 1));
        Assert.Equal(-1, pane.Match(s.IndexOf(';')));
        Assert.Equal(-1, pane.Match(doc.Text.Start(2)));
        Assert.Equal(-1, pane.Mate(s.IndexOf("(\n", StringComparison.Ordinal)));
        Assert.Equal(s.Length - 2, pane.Match(doc.Text.Start(4)));
        var syntax = ViSyntax.For(doc);
        Assert.Equal((6, 9), Assert.Single(syntax.Get(0).Comments));
        Assert.Empty(syntax.Get(2).Comments);
        Assert.Equal((0, 8), Assert.Single(syntax.Get(4).Comments));
    }

    [Fact]
    public void RelexingPropagatesOnlyUntilTheReaderStateConverges()
    {
        var doc = Source("(\nx\n)\n; |#\n)\nnext\n(later)");
        var syntax = ViSyntax.For(doc);
        var tail = syntax.Get(6);
        Assert.Equal(doc.Text.Start(2), syntax.Match(0));
        doc.Replace(2, 1, "#|\ntext", 2, 9);
        Assert.Equal(doc.Text.Start(5), syntax.Match(0));
        Assert.Same(tail, syntax.Get(7));
        doc.Undo();
        Assert.Equal(doc.Text.Start(2), syntax.Match(0));
        Assert.Same(tail, syntax.Get(6));
        doc.Redo();
        Assert.Equal(doc.Text.Start(5), syntax.Match(0));
        Assert.Same(tail, syntax.Get(7));
    }

    [Fact]
    public void TransientOpenStringDoesNotRelexOffscreenText()
    {
        var doc = Source(string.Concat(Enumerable.Repeat("(f)\n", 1024)));
        var syntax = ViSyntax.For(doc);
        var end = syntax.Get(1023);
        doc.Replace(0, 0, "\"", 0, 1);
        Assert.Empty(syntax.Get(20).Brackets);
        doc.Replace(1, 0, "\"", 1, 2);
        Assert.Same(end, syntax.Get(1023));
        Assert.Equal(doc.Text.Start(20) + 2, syntax.Match(doc.Text.Start(20)));
    }

    [Fact]
    public void NonLispBracketsSkipQuotedCharactersAndBlockComments()
    {
        var doc = Document.Open(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.cs"));
        const string s = "f({ /* }\n */ [']', \"}\"] // )\n})";
        doc.Replace(0, 0, s, 0, 0);
        using var pane = new ViPane(doc);
        Assert.Equal(s.Length - 1, pane.Match(0));
        Assert.Equal(s.Length - 2, pane.Match(2));
        Assert.Equal(s.LastIndexOf(']'), pane.Match(s.IndexOf('[')));
        Assert.Equal(2, pane.Match(s.Length - 2));
        Assert.Equal(-1, pane.Match(s.IndexOf("//", StringComparison.Ordinal)));
    }

    [Fact]
    public void PickingFollowsTabStopsSingleCellScalarsAndHorizontalScroll()
    {
        using var panes = new ViPanes(Source("A\t\U0001F4BAxyz"));
        using var surface = new VgaSurface(new Size(192, 64), 2);
        Draw(panes, surface, new Rectangle(Point.Empty, surface.Size));
        panes.Pick(new Point(7 * 16, 0));
        Assert.Equal(1, panes.Current.Caret);
        panes.Pick(new Point(8 * 16, 0));
        Assert.Equal(2, panes.Current.Caret);
        panes.Pick(new Point(9 * 16, 0));
        Assert.Equal(4, panes.Current.Caret);
        Draw(panes, surface, new Rectangle(0, 0, 3 * 16, 32));
        panes.Pick(new Point(16, 0));
        Assert.Equal(2, panes.Current.Caret);
    }

    [Theory]
    [InlineData("/word", 1)]
    [InlineData("?w", 2)]
    public void SearchKeepsTheEntireMatchInvertedUnderTheCursor(string query, int scale)
    {
        using var image = new T80.Lisp.LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open();
        vi.Paste("a word word");
        vi.Type('0');
        foreach (char ch in query) vi.Type(ch);
        vi.Key(Keys.Enter);

        using var surface = new VgaSurface(new Size(96 * scale, 16 * scale), scale);
        using var bitmap = new Bitmap(surface.Size.Width, surface.Size.Height);
        using var graphics = Graphics.FromImage(bitmap);
        int w = surface.CellWidth;
        void Check(int start)
        {
            Assert.Equal(start, vi.Panes.Current.Caret);
            surface.Clear();
            vi.Draw(surface, new Rectangle(Point.Empty, surface.Size), true);
            surface.Present(graphics);
            // The identical word outside the match supplies the normal VGA pixels.
            int other = start == 2 ? 7 : 2;
            for (int x = 0; x < 4 * w; x++)
            for (int y = 0; y < surface.CellHeight; y++)
            {
                var normal = bitmap.GetPixel(other * w + x, y).ToArgb();
                bool selected = x < (query.Length - 1) * w;
                int expected = selected ? normal ^ 0xFFFFFF : normal;
                Assert.Equal(expected, bitmap.GetPixel(start * w + x, y).ToArgb());
            }
        }
        bool forward = query[0] == '/';
        Check(forward ? 2 : 7);
        vi.Type('n');
        Check(forward ? 7 : 2);
        vi.Type('N');
        Check(forward ? 2 : 7);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CommentMasksAreDimUnlessSelectedAndInsertCaretIsTwoVgaPixels(int scale)
    {
        using var panes = new ViPanes(Source("A;AA"));
        using var surface = new VgaSurface(new Size(32 * scale, 16 * scale), scale);
        using var bitmap = new Bitmap(32 * scale, 16 * scale);
        using var graphics = Graphics.FromImage(bitmap);
        surface.Clear();
        panes.Draw(surface, new Rectangle(Point.Empty, surface.Size), true, true, null, null, 2, 3);
        surface.Present(graphics);
        using var source = new Bitmap(typeof(VgaSurface).Assembly.GetManifestResourceStream("Vga.bmp")!);
        for (int y = 0; y < 16 * scale; y++)
            for (int x = 0; x < 8 * scale; x++)
            {
                bool ink = source.GetPixel('A' % 32 * 8 + x / scale, 'A' / 32 * 16 + y / scale).R == 255;
                Assert.Equal(x < 2 * scale || ink ? VgaSurface.White : VgaSurface.Black, bitmap.GetPixel(x, y).ToArgb());
                Assert.Equal(ink ? VgaSurface.Black : VgaSurface.White, bitmap.GetPixel(16 * scale + x, y).ToArgb());
                Assert.Equal(ink ? VgaSurface.Dim : VgaSurface.Black, bitmap.GetPixel(24 * scale + x, y).ToArgb());
            }
    }

    [Fact]
    public void OnlyTheActiveCaretAndRequestedPromptUseWhiteInkOnAnEmptyView()
    {
        using var panes = new ViPanes(new Document());
        panes.Split(true);
        using var surface = new VgaSurface(new Size(72, 64), 1);
        using var bitmap = new Bitmap(72, 64);
        using var graphics = Graphics.FromImage(bitmap);
        var area = new Rectangle(Point.Empty, surface.Size);
        Draw(panes, surface, area);
        surface.Present(graphics);
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
            {
                int expected = x == 36 ? VgaSurface.Dim :
                    x is >= 40 and < 48 && y < 16 ? VgaSurface.White : VgaSurface.Black;
                Assert.Equal(expected, bitmap.GetPixel(x, y).ToArgb());
            }
        surface.Clear();
        panes.Draw(surface, area, true, true, ":w", null, -1, -1);
        surface.Present(graphics);
        Assert.Equal(3, panes.Current.Rows);
        Assert.Equal(VgaSurface.Black, bitmap.GetPixel(40, 0).ToArgb());
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(16, 48).ToArgb());
    }
}
