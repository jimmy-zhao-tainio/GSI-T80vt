using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViWordSearchTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private int At => vi.Panes.Current.Caret;

    public ViWordSearchTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
    }

    private void Feed(string input)
    {
        foreach (char ch in input)
            if (ch == '\n') Assert.True(vi.Key(Keys.Enter));
            else vi.Type(ch);
        Assert.Null(vi.Message);
    }

    [Fact]
    public void HashFromInsideAWordStartsBeforeThatWordAndRepeatsBackwards()
    {
        vi.Paste("foo foo foo");
        Feed("05l");
        Assert.Equal(5, At);
        Feed("#");
        Assert.Equal(0, At);
        Feed("n");
        Assert.Equal(8, At);
        Feed("N");
        Assert.Equal(0, At);
        Feed("2#");
        Assert.Equal(4, At);
    }

    [Fact]
    public void StarAndRepeatsSkipEmbeddedMatchesIncludingDigitsAndUnderscores()
    {
        const string text = "cat scatter cat_1 2cat _cat cat2 (cat) cat";
        vi.Paste(text);
        Feed("0*");
        Assert.Equal(text.IndexOf('(') + 1, At);
        Feed("n");
        Assert.Equal(text.Length - 3, At);
        Feed("n");
        Assert.Equal(0, At);
        Feed("N");
        Assert.Equal(text.Length - 3, At);
        Feed("2N");
        Assert.Equal(0, At);
    }

    [Theory]
    [InlineData("räv räven åRÄV RÄV", "0:set ic\n*", "RÄV")]
    [InlineData("a++b a+++b c++d", "0l*", "++")]
    public void BoundariesFollowTheEditorsWordMotions(string text, string keys, string expected)
    {
        vi.Paste(text);
        Feed(keys);
        Assert.Equal(text.LastIndexOf(expected, StringComparison.Ordinal), At);
    }

    [Fact]
    public void ExplicitSearchAndSubstitutionRestoreLiteralMatching()
    {
        vi.Paste("cat cat1 cat");
        Feed("0*/cat\nn");
        Assert.Equal(4, At);
        Feed("0*?cat\n");
        Assert.Equal(4, At);
        Feed("0*:s/cat/z/\nn");
        Assert.Equal("z cat1 cat", vi.Panes.Current.Document.Text.ToString());
        Assert.Equal(2, At);
    }

    [Fact]
    public void DenseRejectedMatchesAcrossBlocksDoNotHideTheOnlyOtherWord()
    {
        string text = "cat " + string.Concat(Enumerable.Repeat("cat_", 32768)) + " cat";
        vi.Paste(text);
        Feed("0*");
        Assert.Equal(text.Length - 3, At);
        Feed("#");
        Assert.Equal(0, At);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
