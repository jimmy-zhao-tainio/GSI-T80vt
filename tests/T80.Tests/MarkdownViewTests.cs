using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class MarkdownViewTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private readonly VgaSurface font = new(new(960, 640), 1);
    private ViPane Pane => vi.Panes.Current;
    private string Text => Pane.Document.Text.ToString();
    private void Paint(int width = 60, int height = 14)
    {
        font.Clear();
        vi.Draw(font, new(0, 0, width * 8, height * 16), true);
    }

    private void Feed(string input)
    {
        foreach (char c in input)
            if (c == '\n') vi.Key(Keys.Enter);
            else if (c == '\e') vi.Key(Keys.Escape);
            else vi.Type(c);
    }

    private void Start(string contents)
    {
        vi.Paste(contents);
        Feed("gg0");
        Paint();
    }

    public MarkdownViewTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
    }

    [Fact]
    public void DisplayModeDoesNotEditOrEvaluateTheBuffer()
    {
        const string text = "# Test\n\n**abc** and [link](https://example.com)\n\n- [ ] Task\n";
        Start(text);
        var original = Pane.Document.Text;
        long revision = Pane.Document.Revision;
        Feed(" m");
        Paint();
        Assert.True(Pane.Markdown);
        Assert.Equal(0, Pane.Caret);
        Feed("ixddpu.");
        vi.Paste("paste");
        vi.Key(Keys.F5);
        Feed(" e");
        Feed(":%s/Test/other/\n");
        Assert.Contains("read-only", vi.Message);
        Assert.Same(original, Pane.Document.Text);
        Assert.Equal(revision, Pane.Document.Revision);
        Assert.Equal(0, image.Generation);
        Assert.False(vi.Inserting);
        Feed(" m");
        Assert.False(Pane.Markdown);
        Feed("u");
        Assert.Equal("", Text);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void SplitTracksUnsavedEditsAndUndoWhileLeavingSourceAndWrapIndependent()
    {
        Start("# Heading\n\nsome *text*");
        var source = Pane;
        Feed(":set wrap\n:mdsplit\n");
        Paint(80);
        var preview = Pane;
        Assert.False(source.Markdown);
        Assert.True(source.SoftWrap);
        Assert.True(preview.Markdown);
        Assert.Same(source.Document, preview.Document);
        int before = preview.ReadingRows;
        vi.Key(Keys.Control | Keys.W);
        Feed("hGo\nAdded\e");
        Paint(80);
        Assert.Same(source, Pane);
        Assert.True(preview.ReadingRows > before);
        Feed("u");
        Paint(80);
        Assert.Equal(before, preview.ReadingRows);
        vi.Key(Keys.Control | Keys.W);
        Feed("lq");
        Assert.Same(preview, Pane);
        Assert.False(Pane.Markdown);
        Assert.Equal("# Heading\n\nsome *text*", Text);
        Assert.True(vi.Visible);
        Assert.True(source.SoftWrap);
    }

    [Fact]
    public void SearchAndPointerUseTheSourceEvenWithInvisibleFormatting()
    {
        Start("# Heading\n\nA **bold** [label](./local.txt) end");
        Feed(":markdown\n");
        Paint();
        vi.Pick(new Point(8 * 8, 2 * 16)); // One margin cell and "A bold ".
        Assert.Equal("./local.txt", vi.Message);
        Assert.Equal(Text.IndexOf("label", StringComparison.Ordinal), Pane.Caret);
        Feed("/bold\n");
        Paint();
        Assert.Equal(Text.IndexOf("bold", StringComparison.Ordinal), Pane.Caret);
        Assert.True(Pane.Markdown);
        vi.Pick(new Point(4 * 8, 2 * 16), twice: true);
        Assert.False(Pane.Markdown);
        Assert.Equal(Text.IndexOf("old", StringComparison.Ordinal), Pane.Caret);
        Feed("rX");
        Assert.Contains("**bXld**", Text);
    }

    [Fact]
    public void VisualScrollAndResizeStayInTheReadingPane()
    {
        Start(string.Join("\n\n", Enumerable.Range(0, 80).Select(i => $"Line {i} is longer than a narrow pane.")));
        Feed(":md\n");
        Paint(40, 6);
        Assert.Equal(0, Pane.ReadingRow);
        Feed("4j");
        Paint(40, 6);
        Assert.Equal(4, Pane.ReadingRow);
        int first = Pane.Top;
        Paint(16, 6);
        Assert.Equal(first, Pane.Top);
        Paint(40, 6);
        Assert.Equal(4, Pane.ReadingRow);
        vi.Key(Keys.PageDown);
        Paint(40, 6);
        Assert.Equal(7, Pane.ReadingRow);
        Feed("G");
        Paint(40, 6);
        Assert.Equal(Pane.ReadingRows - Pane.Rows, Pane.ReadingRow);
        Feed("gg");
        Paint(40, 6);
        Assert.Equal(0, Pane.ReadingRow);
        Feed("/Line 68\n");
        Paint(40, 6);
        Assert.True(Pane.Top > 0);
        Feed("\e");
        Paint(40, 6);
        Assert.False(Pane.Markdown);
        Assert.Equal(Text.IndexOf("Line 68", StringComparison.Ordinal), Pane.Caret);
    }

    [Fact]
    public void ReflowRestoresAVisualSpacerAfterReturningToTheSameWidth()
    {
        Start("# Head\n\nSome text\n\nNext\n\nLast\n\nEnd\n\nMore");
        Paint(60, 6);
        Feed(" mj");
        Paint(60, 6);
        Assert.Equal(1, Pane.ReadingRow);
        Paint(16, 6);
        Paint(60, 6);
        Assert.Equal(1, Pane.ReadingRow);
    }

    [Fact]
    public void MouseAndKeyboardCopyTheDisplayedTextWithoutEditingSource()
    {
        const string original = "A **bold** [label](./secret.txt) &amp; `code`";
        Start(original);
        string? copied = null;
        vi.CopyToClipboard = text => copied = text;
        Feed(":md\n");
        Paint();
        long revision = Pane.Document.Revision;
        vi.Pick(new(3 * 8, 0)); // b
        Assert.True(vi.Selecting);
        vi.DragSelection(new Point(19 * 8, 0)); // e in code
        vi.ReleaseSelection();
        Feed("dix");
        vi.Paste("paste");
        Assert.Equal(revision, Pane.Document.Revision);
        Feed("y");
        Assert.Equal("bold label & code", copied);
        Assert.True(Pane.Markdown);
        Assert.Equal(original.IndexOf("bold", StringComparison.Ordinal), Pane.Caret);
        Feed("q$P");
        Assert.Contains("bold label & code", Text);
        Feed("ugg0:md\n");
        Paint();
        Feed("wvey");
        Assert.True(Pane.Markdown);
        Feed("q$P");
        Assert.Equal(original.Insert(original.Length - 1, "bold"), Text);
    }

    [Fact]
    public void CopyPreservesParagraphsAndCodeWithoutAddingSoftLineBreaks()
    {
        const string original = "# Title\n\nOne **two** three four five six longwordacrossrows.\n\n" +
            "```txt\nabcdefghijklmnopqrstu\n  indented\n```";
        Start(original);
        Feed(":md\n");
        Paint(13, 9);
        Feed("ggvGy");
        Assert.True(Pane.Markdown);
        Feed("qggP");
        Assert.Equal("Title\n\nOne two three four five six longwordacrossrows.\n\nabcdefghijklmnopqrstu\n  indented" + original, Text);
    }

    [Fact]
    public void ActiveReadingCaretAndVisualMotionSkipHiddenDelimitersAndRules()
    {
        Start("# Heading\n\nA **bold** [label](url) end");
        Feed(":md\n");
        Paint();
        vi.Pick(new Point(6 * 8, 2 * 16));
        Paint();
        Assert.Equal(Text.IndexOf("d**", StringComparison.Ordinal), Pane.Caret);
        using var bitmap = new Bitmap(960, 640);
        using var g = Graphics.FromImage(bitmap);
        font.Present(g);
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(6 * 8, 2 * 16).ToArgb());
        vi.ReleaseSelection();
        Feed("vll");
        Assert.Equal(Text.IndexOf("label", StringComparison.Ordinal), Pane.Caret);
        Feed("\e");
        Assert.True(Pane.Markdown);
        Feed("0vk$");
        Assert.Equal(Text.IndexOf("g\n", StringComparison.Ordinal), Pane.Caret);
        Feed("\e\e");
        Assert.False(Pane.Markdown);
    }

    [Fact]
    public void ClipboardFollowsDisplayedWordsAndShiftClickAcrossAReflow()
    {
        const string original = "Alpha [**Bravo**](target) Charlie\nDelta echoed twice.";
        Start(original);
        string? copied = null;
        vi.CopyToClipboard = text => copied = text;
        Feed(":md\n");
        Paint();
        vi.Pick(new Point(10 * 8, 0));
        vi.ReleaseSelection();
        Feed("viw");
        vi.Key(Keys.Control | Keys.C);
        Assert.Equal("Bravo", copied);
        Assert.True(Pane.Markdown);
        Assert.Equal(original.IndexOf("Bravo", StringComparison.Ordinal), Pane.Caret);
        vi.Pick(new Point(25 * 8, 0), extend: true);
        vi.ReleaseSelection();
        Paint(12, 8);
        Feed("\"+y");
        Assert.Equal("Bravo Charlie Delta", copied);
        Assert.Equal(original, Text);
    }

    [Fact]
    public void BackwardsSelectionAndLineSelectionSkipTableRulesAndPadding()
    {
        const string original = "| Key | Value |\n| --- | --- |\n| A | **123** |\n| B | [four](url) |";
        Start(original);
        string? copied = null;
        vi.CopyToClipboard = text => copied = text;
        Feed(":md\n");
        Paint();
        Feed("Gvgg");
        vi.Key(Keys.Control | Keys.C);
        Assert.Equal("Key\tValue\r\nA\t123\r\nB\tfour", copied);
        Feed("GV\"+y");
        Assert.Equal("B\tfour\r\n", copied);
        Assert.Equal(original, Text);
    }

    [Fact]
    public void SavingFromAReadingPanePreservesTheExactMarkdownFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.md");
        try
        {
            File.WriteAllText(path, "# Check\r\n\r\n**bold**\n- [x] A\t\U0001f600", new System.Text.UTF8Encoding(true));
            byte[] expected = File.ReadAllBytes(path);
            vi.Open(path);
            Paint();
            Assert.False(Pane.Markdown);
            Feed(" m");
            Paint();
            Assert.True(Pane.Markdown);
            Assert.False(vi.Dirty);
            Feed(":w\n");
            Assert.Equal(expected, File.ReadAllBytes(path));
            Assert.False(vi.Dirty);
        }
        finally { File.Delete(path); }
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        font.Dispose();
    }
}

public sealed class MarkdownPageTests
{
    private static string Text(MdRow row) => string.Concat(row.Cells.Select(c => c.Glyph.ToString()));

    [Fact]
    public void NestedBlocksAndLiteralCodeUseTheVgaRepertoire()
    {
        const string source = "# Station\n\n> one **two**\n\n3. main\n1. next\n   - child\n\n- [x] done\n- [ ] ask\n\n```lisp\n(* 3 4)\n```\n\n---";
        var page = new MarkdownPage(source, 44);
        var lines = Enumerable.Range(0, page.Count).Select(i => Text(page[i])).ToArray();
        Assert.StartsWith(" Station ", lines[0]);
        Assert.Contains("│ one two", lines);
        Assert.Contains("3. main", lines);
        Assert.Contains("4. next", lines);
        Assert.Contains("   • child", lines);
        Assert.Contains("[x] done", lines);
        Assert.Contains("[ ] ask", lines);
        Assert.Contains("│ (* 3 4)", lines);
        Assert.Equal(new string('─', 42), lines.Last());
        Assert.Equal(source.IndexOf("(* 3", StringComparison.Ordinal),
            page.Position(Array.IndexOf(lines, "│ (* 3 4)"), 3));
    }

    [Fact]
    public void SearchFindsActualTableTextAndSkipsBorderRows()
    {
        const string source = "| Left | Right |\n|---|---|\n| alpha | bravo |\n| last | omega |";
        var page = new MarkdownPage(source, 44);
        foreach (string value in new[] { "Left", "Right", "alpha", "bravo", "last", "omega" })
        {
            int offset = source.IndexOf(value, StringComparison.Ordinal);
            var row = page[page.RowAt(offset)];
            Assert.Contains(value, Text(row));
        }
    }

    [Fact]
    public void ExtremelyNarrowPanesAndMalformedMarkupStillFit()
    {
        const string source = "# Wide heading\n\n> > - **word**\n> > - [ ] test\n\n```\n\taaa\tb\n```\n\n| x | y |\n|---|---|\n| *broken | ] |";
        for (int width = 1; width <= 64; width++)
        {
            var page = Assert.IsType<MarkdownPage>(MarkdownPage.TryCreate(source, width));
            for (int i = 0; i < page.Count; i++)
            {
                Assert.InRange(page[i].Cells.Length, 0, width);
                Assert.InRange(page.Position(i, width - 1), 0, source.Length);
            }
        }
        Assert.Null(MarkdownPage.TryCreate(new string('x', MarkdownPage.MaxLength + 1), 80));
    }
}
