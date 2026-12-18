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
