using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViExplorerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("t80 explorer ");
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;

    public ViExplorerTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open(directory: root.FullName);
    }

    private string Write(string relative, string body = "")
    {
        string path = Path.Combine(root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, body);
        return path;
    }

    private void Type(string text)
    {
        foreach (char c in text) vi.Type(c);
    }

    private void Press(params Keys[] keys)
    {
        foreach (var key in keys) Assert.True(vi.Key(key));
    }

    [Fact]
    public void PathAndBufferCompletionRemainLiteralAndWaitForEnter()
    {
        string path = Write(@"Data [1]\$ report.lisp", "original");
        Type(@":source Data [1]\$ r");
        Press(Keys.Tab);
        Assert.Equal(@":source Data [1]\$ report.lisp", vi.PromptText);
        Assert.False(vi.Exploring);
        Press(Keys.Escape);
        Type(":w Data");
        Press(Keys.Tab, Keys.Tab);
        Assert.Equal(@":w Data [1]\$ report.lisp", vi.PromptText);
        Press(Keys.Escape);
        Assert.Equal("original", File.ReadAllText(path));
        Type(":corr . | dat");
        Press(Keys.Tab);
        Assert.Equal(@":corr . | Data [1]\", vi.PromptText);
        Press(Keys.Escape);
        Type(@":e Data [1]\$ report.lisp");
        Press(Keys.Enter);
        Type(":enew");
        Press(Keys.Enter);
        Type(":b $ R");
        Press(Keys.Tab);
        Assert.Equal(":b $ report.lisp", vi.PromptText);
        Assert.Null(Pane.Document.Path);
        Press(Keys.Enter);
        Assert.Equal(path, Pane.Document.Path);
    }

    [Fact]
    public void LiteralFilterAndDirectoryNavigationSubmitARealFilenameToHistory()
    {
        string file = Write(@"Data [1]\$ report [Q] !.md", "first");
        string other = Write(@"Elsewhere\other.txt", "other");
        Type(":e ");
        Press(Keys.Tab);
        Assert.True(vi.Exploring);
        Type("DATA [");
        Press(Keys.Right);
        Type("report [q");
        Press(Keys.Enter);
        Assert.False(vi.Exploring);
        Assert.Null(vi.Message);
        Assert.Equal(file, Pane.Document.Path);
        Assert.Equal("first", Pane.Document.Text.ToString());

        vi.Open(other);
        Type(":e ");
        Press(Keys.Up, Keys.Enter);
        Assert.Equal(file, Pane.Document.Path);
        Assert.Null(vi.Message);
    }

    [Fact]
    public void PartialPathsResolveAgainstTheCurrentDocumentAndPreserveSplitCommands()
    {
        var original = Write(@"folder\original.txt");
        var nested = Write(@"folder\New folder\file one.txt");
        var sibling = Write(@"folder\file two.txt");
        vi.Open(original);
        var left = Pane;
        Type(":vs \"New folder/Fi");
        Press(Keys.Tab, Keys.Enter);
        Assert.Null(vi.Message);
        Assert.Equal(nested, Pane.Document.Path);
        Assert.True(Pane.Bounds.Left >= left.Bounds.Right);
        var right = Pane;
        Type(@":split ..\two");
        Press(Keys.Tab, Keys.Enter);
        Assert.Null(vi.Message);
        Assert.Equal(sibling, Pane.Document.Path);
        Assert.True(Pane.Bounds.Top >= right.Bounds.Bottom);
        Assert.Equal(original, left.Document.Path);
        Assert.Equal(3, vi.Panes.All.Count);
    }

    [Fact]
    public void ArrowsAndBackspaceReturnToTheParentAndRestoreTheDirectoryRow()
    {
        Write(@"A\first.txt");
        var second = Write(@"B\second.txt");
        Type(":edit ");
        Press(Keys.Tab, Keys.Down, Keys.Enter, Keys.Left, Keys.Right);
        Type("nothing");
        Press(Keys.Enter);
        Assert.True(vi.Exploring);
        Assert.Null(Pane.Document.Path);
        Press(Keys.Control | Keys.U, Keys.Back, Keys.Enter, Keys.Enter);
        Assert.False(vi.Exploring);
        Assert.Equal(second, Pane.Document.Path);
    }

    [Fact]
    public void CancellingDoesNotChangeTheDocumentOrRememberACommand()
    {
        Write("new.txt", "new");
        vi.Paste("keep this");
        var original = Pane.Document.Text;
        Type(":e!");
        Press(Keys.Tab);
        Type("new");
        Press(Keys.Escape);
        Assert.False(vi.Exploring);
        Assert.Same(original, Pane.Document.Text);
        Type(":");
        Press(Keys.Up, Keys.Enter);
        Assert.Same(original, Pane.Document.Text);
        Assert.Null(vi.Message);
    }

    [Fact]
    public void UnsavedBufferProtectionAndExplicitBangMatchTypedEditCommands()
    {
        string file = Write("new.txt", "new");
        vi.Paste("unsaved");
        Type(":e ");
        Press(Keys.Tab, Keys.Enter);
        Assert.Equal("Unsaved changes", vi.Message);
        Assert.False(vi.Exploring);
        Assert.Equal("unsaved", Pane.Document.Text.ToString());
        Type(":e! ");
        Press(Keys.Tab, Keys.Enter);
        Assert.Null(vi.Message);
        Assert.Equal(file, Pane.Document.Path);
        Assert.Equal("new", Pane.Document.Text.ToString());
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void PasteTreatsSpacesAndKeyNamesLiterallyAndBackspaceRemovesOneScalar()
    {
        var file = Write("a [tab] \U0001f600.txt");
        Write("aa.txt");
        Type(":e ");
        Press(Keys.Tab);
        vi.Paste("a [TAB] \U0001f680");
        Press(Keys.Back);
        Type("\U0001f600");
        Press(Keys.Enter);
        Assert.Equal(file, Pane.Document.Path);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ClickWheelAndDoubleClickUseRenderedRowsAtEitherScale(int scale)
    {
        Write("a.txt");
        var b = Write("b.txt");
        using var font = new VgaSurface(new Size(664 * scale, 240 * scale), scale);
        using var bitmap = new Bitmap(font.Size.Width, font.Size.Height);
        using var graphics = Graphics.FromImage(bitmap);
        var area = new Rectangle(font.CellWidth, font.CellHeight, 80 * font.CellWidth, 12 * font.CellHeight);
        var aRow = new Point(area.Left, area.Bottom - 3 * font.CellHeight);
        var bRow = new Point(area.Left, area.Bottom - 2 * font.CellHeight);
        void Check(Point selected, Point other)
        {
            font.Clear();
            vi.Draw(font, area, false);
            font.Present(graphics);
            Assert.Equal(VgaSurface.White, bitmap.GetPixel(selected.X, selected.Y).ToArgb());
            Assert.Equal(VgaSurface.Black, bitmap.GetPixel(other.X, other.Y).ToArgb());
            Assert.Equal(VgaSurface.Black, bitmap.GetPixel(selected.X - 1, selected.Y).ToArgb());
        }
        Type(":e ");
        Press(Keys.Tab);
        Check(aRow, bRow);
        vi.ScrollExplorer(1);
        Check(bRow, aRow);
        vi.Pick(aRow);
        Check(aRow, bRow);
        vi.Pick(bRow, twice: true);
        Assert.False(vi.Exploring);
        Assert.Equal(b, Pane.Document.Path);
    }

    [Fact]
    public void TabPagingAndResizingKeepTheHighlightedEntry()
    {
        for (int i = 0; i < 50; i++) Write($"row{i:00}.txt");
        using var font = new VgaSurface(new Size(640, 320), 1);
        Type(":e ");
        Press(Keys.Tab);
        vi.Draw(font, new(0, 0, 640, 160), false);
        Press(Keys.Home, Keys.PageDown, Keys.PageDown, Keys.PageUp, Keys.Tab, Keys.Shift | Keys.Tab);
        vi.Draw(font, new(0, 0, 640, 320), false);
        Press(Keys.Enter);
        Assert.Equal("row07.txt", Path.GetFileName(Pane.Document.Path));
        Type(":e ");
        Press(Keys.Tab, Keys.End, Keys.Tab, Keys.Shift | Keys.Tab, Keys.Enter);
        Assert.Equal("row49.txt", Path.GetFileName(Pane.Document.Path));
    }

    [Fact]
    public void ExactNameWinsOverADirectoryWithTheSamePrefix()
    {
        string file = Write("note");
        Write(@"notes\other.txt");
        Type(":e NOTE");
        Press(Keys.Tab, Keys.Enter);
        Assert.False(vi.Exploring);
        Assert.Equal(file, Pane.Document.Path);
    }

    [Fact]
    public void InvalidDirectoryAndUnrelatedTabDoNotChangeTheBuffer()
    {
        var original = Pane.Document;
        Type(@":e no-such-folder\");
        Press(Keys.Tab);
        Assert.False(vi.Exploring);
        Assert.NotNull(vi.Message);
        Assert.Same(original, Pane.Document);
        Type(":set wrap");
        Press(Keys.Tab, Keys.Enter);
        Assert.True(Pane.SoftWrap);
        Assert.False(vi.Exploring);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        root.Delete(true);
    }
}
