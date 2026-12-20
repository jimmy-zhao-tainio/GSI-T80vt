using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViPromptTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;

    public ViPromptTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }

    private void Type(string text)
    {
        foreach (char ch in text) vi.Type(ch);
    }

    private void KeysIn(params Keys[] keys)
    {
        foreach (var key in keys) Assert.True(vi.Key(key));
    }

    private void Submit(string input)
    {
        Type(input);
        KeysIn(Keys.Enter);
        Assert.Null(vi.Message);
    }

    private void Start(string contents)
    {
        vi.Paste(contents);
        Type("gg0");
    }

    [Fact]
    public void EditingACommandProtectsThePrefixAndHasNoEffectUntilEnter()
    {
        Type(":xset wrpaY");
        KeysIn(Keys.Home, Keys.Left, Keys.Back, Keys.Delete);
        KeysIn(Keys.End, Keys.Right, Keys.Back, Keys.Left, Keys.Left, Keys.Delete);
        KeysIn(Keys.End);
        Type("p");
        Assert.False(Pane.SoftWrap);
        Submit("");
        Assert.True(Pane.SoftWrap);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void ControlUAndControlWEraseBeforeTheCaretAndLeaveTheSuffix()
    {
        Start("x left-right");
        Type("/junk-right");
        KeysIn(Keys.Home, Keys.Right, Keys.Right, Keys.Right, Keys.Right, Keys.Control | Keys.U);
        Type("left_bad   ");
        KeysIn(Keys.Control | Keys.W);
        Submit("left");
        Assert.Equal(2, Pane.Caret);
    }

    [Fact]
    public void PromptEditingTreatsAPairAsOneGlyphAndPastedKeysAsLiteralText()
    {
        const string text = "a X😀<CR><Left>.*Z z";
        Start(text);
        Type("/X😀🚀Z");
        KeysIn(Keys.Left, Keys.Back, Keys.Left, Keys.Right);
        vi.Paste("<CR>\r\n<Left>.*");
        Type("🦊");
        KeysIn(Keys.Left, Keys.Delete);
        Assert.Equal(0, Pane.Caret);
        Submit("");
        Assert.Equal(2, Pane.Caret);
        Assert.Equal(text, Pane.Document.Text.ToString());
    }

    [Theory]
    [InlineData(1, "/")]
    [InlineData(2, "/")]
    [InlineData(1, ":")]
    [InlineData(2, ":")]
    [InlineData(3, ":")]
    public void PromptCaretFollowsTheGlyphBoundaryInsideTheDisplayedText(int scale, string prefix)
    {
        Type(prefix + "🚀 X");
        KeysIn(Keys.Left, Keys.Left);
        using var font = new VgaSurface(new Size(8 * 8 * scale, 3 * 16 * scale), scale);
        using var image = new Bitmap(font.Size.Width, font.Size.Height);
        using var graphics = Graphics.FromImage(image);
        int x = 2 * font.CellWidth, y = 2 * font.CellHeight;
        foreach (bool on in new[] { true, false })
        {
            font.Clear();
            vi.Draw(font, new Rectangle(Point.Empty, font.Size), on);
            font.Present(graphics);
            for (int dy = 0; dy < font.CellHeight; dy++)
            for (int dx = 0; dx < font.CellWidth; dx++)
            {
                int expected = on && dx < 2 * scale ? VgaSurface.White : VgaSurface.Black;
                Assert.Equal(expected, image.GetPixel(x + dx, y + dy).ToArgb());
                Assert.Equal(VgaSurface.Black, image.GetPixel(4 * font.CellWidth + dx, y + dy).ToArgb());
            }
        }
    }

    [Fact]
    public void ClippedPromptShowsWholeGlyphsAtBothEndsAndStopsAtThePaneBoundary()
    {
        Type(":😀  A    B🚀C");
        using var font = new VgaSurface(new Size(52, 64), 1);
        using var image = new Bitmap(52, 64);
        using var graphics = Graphics.FromImage(image);
        var area = new Rectangle(8, 8, 4 * 8, 3 * 16);
        int y = area.Bottom - font.CellHeight;
        void Check(string visible, int column)
        {
            font.Clear();
            vi.Draw(font, area, true);
            font.Present(graphics);
            using var expected = new Bitmap(52, 64);
            using var expectedGraphics = Graphics.FromImage(expected);
            font.Clear();
            font.Print(visible, area.X, y, area.Width, VgaSurface.White);
            font.Fill(new Rectangle(area.X + column * 8, y, 2, 16), VgaSurface.White);
            font.Present(expectedGraphics);
            for (int row = y; row < image.Height; row++)
            for (int x = 0; x < image.Width; x++)
                Assert.Equal(expected.GetPixel(x, row), image.GetPixel(x, row));
        }
        Check("B🚀C", 3);
        KeysIn(Keys.Home, Keys.Right);
        Check(":😀  ", 2);
        KeysIn(Keys.End);
        Check("B🚀C", 3);
    }

    [Fact]
    public void HistoryFiltersByPrefixKeepsTheSearchDirectionAndSeparatesCommands()
    {
        const string text = "a foo1 m foo2 z bar foo1 foo2";
        Start(text);
        Submit("/foo1");
        Submit("/bar");
        Submit("/foo2");
        Submit(":set wrap");
        Type("gg0?fo");
        KeysIn(Keys.Up, Keys.Up);
        Submit("");
        Assert.Equal(text.LastIndexOf("foo1", StringComparison.Ordinal), Pane.Caret);
        KeysIn(Keys.Alt | Keys.Z);
        Assert.False(Pane.SoftWrap);
        Type(":");
        KeysIn(Keys.Up);
        Submit("");
        Assert.True(Pane.SoftWrap);
        Type("gg0/f");
        KeysIn(Keys.Up, Keys.Up, Keys.Down);
        Submit("");
        Assert.Equal(2, Pane.Caret);
    }

    [Fact]
    public void DownPastNewestRestoresBothDraftTextAndItsInsertionPoint()
    {
        const string text = "a 🛶one b 🛶joinX z";
        Start(text);
        Submit("/🛶one");
        Type("/🛶X");
        KeysIn(Keys.Left, Keys.Up, Keys.Down, Keys.Down);
        Submit("join");
        Assert.Equal(text.IndexOf("🛶join", StringComparison.Ordinal), Pane.Caret);
    }

    [Fact]
    public void EscapeAndEmptyBackspaceCancelWithoutRememberingOrApplying()
    {
        Start("a hit b fail");
        Submit("/hit");
        Type("/fail");
        KeysIn(Keys.Escape);
        Type("d/");
        KeysIn(Keys.Back);
        Type("gg0/");
        KeysIn(Keys.Up);
        Submit("");
        Assert.Equal(2, Pane.Caret);
        Assert.Equal("a hit b fail", Pane.Document.Text.ToString());
    }

    [Fact]
    public void HistoryIsBoundedAndBelongsToOneDesk()
    {
        Submit(":set wrap");
        using var other = new ViDesk(image, () => { });
        other.Open();
        other.Type(':');
        other.Key(Keys.Up);
        other.Key(Keys.Enter);
        Assert.False(other.Panes.Current.SoftWrap);
        for (int i = 1; i <= 100; i++) Submit($":{i}");
        KeysIn(Keys.Alt | Keys.Z);
        Type(":set ");
        KeysIn(Keys.Up);
        Submit("nowrap");
        Assert.False(Pane.SoftWrap);
    }

    [Fact]
    public void LargePastedCommandExecutesInFullWithoutEvictingTheLastRecallableCommand()
    {
        Submit(":set nowrap");
        Type(":");
        vi.Paste(new string(' ', 4096) + "set wrap");
        Submit("");
        Assert.True(Pane.SoftWrap);
        Type(":");
        KeysIn(Keys.Up);
        Submit("");
        Assert.False(Pane.SoftWrap);
    }

    [Fact]
    public void RepeatAndMacroUseTheAcceptedTextEvenAfterHistoryChanges()
    {
        Start("a MARK b BREAK c MARK d BREAK");
        Submit("/MARK");
        Type("gg0d/");
        KeysIn(Keys.Up);
        Submit("");
        Assert.Equal("MARK b BREAK c MARK d BREAK", Pane.Document.Text.ToString());
        Submit("/BREAK");
        Type(".");
        Assert.Equal("MARK b MARK d BREAK", Pane.Document.Text.ToString());

        Submit(":set wrap");
        Type("qa:");
        KeysIn(Keys.Up, Keys.Enter);
        Type("q");
        Submit(":set nowrap");
        Type("@a");
        Assert.True(Pane.SoftWrap);
    }
}
