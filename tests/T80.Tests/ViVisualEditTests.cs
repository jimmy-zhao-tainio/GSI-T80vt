using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViVisualEditTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private string Body => vi.Panes.Current.Document.Text.ToString();

    public ViVisualEditTests() => vi = new ViDesk(image, () => { });

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }

    private void Start(string source)
    {
        vi.Open();
        vi.Paste(source);
        Feed("gg0");
    }

    [Fact]
    public void MouseAndKeyboardShareTheVisualAnchor()
    {
        Start("one two three");
        static Point Cell(int column) => new(column * 8 + 4, 8);
        vi.Pick(Cell(5), twice: true);
        vi.DragSelection(Cell(5)); // A move within the word keeps the entire word.
        vi.ReleaseSelection();
        Feed("d");
        Assert.Equal("one  three", Body);
        Feed("u");
        vi.Pick(Cell(5), twice: true);
        vi.DragSelection(Cell(1));
        vi.ReleaseSelection();
        Feed("d");
        Assert.Equal(" three", Body);
        Feed("ugg0vll");
        vi.Pick(Cell(4), extend: true);
        vi.ReleaseSelection();
        Feed("d");
        Assert.Equal("wo three", Body);
        Feed("uV");
        vi.Pick(Cell(4));
        vi.DragSelection(Cell(6));
        Feed("d");
        Assert.Equal("one  three", Body);
        Assert.False(vi.Selecting);
        Assert.False(vi.DragSelection(Cell(9)));
    }

    [Fact]
    public void ClickTerminatesInsertionForDotRepeat()
    {
        Start("abcd");
        vi.Type('i');
        vi.Type('X');
        vi.Pick(new Point(18, 8));
        vi.ReleaseSelection();
        Feed(".");
        Assert.Equal("XaXbcd", Body);
    }

    [Fact]
    public void EdgeScrollUsesWrappedRowsAndNeverPansAWrappedLine()
    {
        const string text = "0123456789abcdefghijklmnopqrstuvwxyzABCD";
        Start(text);
        var pane = vi.Panes.Current;
        pane.SoftWrap = true;
        using var font = new VgaSurface(new Size(10 * 16, 4 * 32), 2);
        void Draw() => vi.Draw(font, new Rectangle(Point.Empty, font.Size), true);
        Draw();
        Assert.Equal(3, pane.Rows);
        vi.Pick(new Point(17, 1));
        Assert.False(vi.DragSelection(new Point(162, 1), scroll: true));
        Assert.Equal(0, pane.Left);
        Assert.True(vi.DragSelection(new Point(33, pane.Bounds.Bottom), scroll: true));
        Draw();
        Assert.Equal(32, pane.Caret);
        vi.ReleaseSelection();
        vi.Pick(new Point(33, pane.Bounds.Bottom - 1));
        Assert.True(vi.DragSelection(new Point(17, -1), scroll: true));
        Assert.Equal(1, pane.Caret);
        vi.ReleaseSelection();
        Feed("d");
        Assert.Equal("0" + text[33..], Body);
    }

    [Fact]
    public void HorizontalDragPansOnlyTheOriginalSplit()
    {
        Start("abcdefghijklmnopqrstuvwxyz\nx");
        var left = vi.Panes.Current;
        vi.Panes.Split(true);
        var right = vi.Panes.Current;
        using var font = new VgaSurface(new Size(21 * 8, 4 * 16), 1);
        void Draw() => vi.Draw(font, new Rectangle(Point.Empty, font.Size), true);
        Draw();
        vi.Pick(new Point(17, 1));
        Assert.True(vi.DragSelection(right.Bounds.Location, scroll: true));
        Draw();
        Assert.Same(left, vi.Panes.Current);
        Assert.Equal(1, left.Left);
        Assert.Equal(0, right.Left);
        Assert.Equal(left.WholeColumns, left.Caret);
        vi.DragSelection(new Point(1, 17));
        Draw();
        Assert.Equal(1, left.Left);
        vi.DragSelection(new Point(-1, 1), scroll: true);
        Assert.Equal(0, left.Left);
        Assert.Equal(0, left.Caret);
        vi.ReleaseSelection();
        Feed("d");
        Assert.Equal("defghijklmnopqrstuvwxyz\nx", Body);
    }

    private void Feed(string keys)
    {
        foreach (char key in keys)
            if (key == '\e') vi.Key(Keys.Escape);
            else vi.Type(key);
        Assert.Null(vi.Message);
        Assert.False(vi.Inserting);
    }

    [Theory]
    [InlineData("one\ntwo\nthree", "GyyggVp", "three\ntwo\nthree")]
    [InlineData("one\ntwo\nthree", "GyyggV2P", "three\nthree\ntwo\nthree")]
    [InlineData("one\ntwo\nthree\n", "yiwjVp", "one\none\nthree\n")]
    [InlineData("one\ntwo\nthree", "yyGVp", "one\ntwo\none")]
    [InlineData("one\ntwo\nthree\n", "yyGVp", "one\ntwo\none\n")]
    [InlineData("one\ntwo\nthree", "yyjvlp", "one\n\none\no\nthree")]
    [InlineData("one\ntwo\nthree", "GyyggvlP", "\nthree\ne\ntwo\nthree")]
    public void LinePutKeepsTheDestinationSeparator(string source, string keys, string expected)
    {
        Start(source);
        Feed(keys);
        Assert.Equal(expected, Body);
        Feed("u");
        Assert.Equal(source, Body);
    }

    [Fact]
    public void ReplacingSeveralLinesPreservesTheSeparatorOfTheLastSelectedLine()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "one\r\ntwo\nthree\r\nfour");
            vi.Open(path);
            Feed("GyyggVjp:w");
            Assert.True(vi.Key(Keys.Enter));
            Assert.Equal(path, vi.Message);
            Assert.Equal("four\nthree\r\nfour", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LiteralPasteOverLinesAndDotDoNotSwallowTheFollowingLine()
    {
        Start("one\ntwo\nthree");
        Feed("V");
        vi.Paste("X");
        Assert.Equal("X\ntwo\nthree", Body);
        Feed("j.");
        Assert.Equal("X\nX\nthree", Body);
    }

    [Theory]
    [InlineData("abcdef", "vld.", "ef")]
    [InlineData("abcdef", "2lvhd.", "af")]
    [InlineData("\U0001F680ab\U0001F680cd", "vld.", "cd")]
    [InlineData("aaa\nbbb\nccc\nddd", "vjd.", "cc\nddd")]
    [InlineData("a\nb\nc\nd\ne", "Vjd.", "e")]
    [InlineData("abc\ndef", "vlrXj0.", "XXc\nXXf")]
    [InlineData("abc\ndef", "vl~j0.", "ABc\nDEf")]
    [InlineData("abcd\nz\nuvw", "vl~j0.j0.", "ABcd\nZ\nUVw")]
    [InlineData("abcdefgh", "vld..", "gh")]
    [InlineData("abcdef", "vldx.", "ef")]
    public void DotAppliesTheLastEditToTheSameExtentAtTheNewCursor(string source, string keys, string expected)
    {
        Start(source);
        Feed(keys);
        Assert.Equal(expected, Body);
    }

    [Theory]
    [InlineData("abcdef", "vlcX\e", "l.", "Xcdef", "XXef")]
    [InlineData("a\nb\nc\nd\ne", "VjcX\e", "j.", "X\nc\nd\ne", "X\nX\ne")]
    public void EachRepeatedChangeIsOneUndoStep(string source, string keys, string again, string first, string both)
    {
        Start(source);
        Feed(keys);
        Assert.Equal(first, Body);
        Feed(again);
        Assert.Equal(both, Body);
        Feed("u");
        Assert.Equal(first, Body);
        Feed("u");
        Assert.Equal(source, Body);
    }
}
