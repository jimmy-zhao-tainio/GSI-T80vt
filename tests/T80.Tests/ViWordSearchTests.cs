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

    [Theory]
    [InlineData("ygnP", "<p>documentdocumentary.</p>")]
    [InlineData("gnyP", "<p>documentdocumentary.</p>")]
    [InlineData("2lygNP", "<p>documentdocumentary.</p>")]
    [InlineData("\"aygn\"aP", "<p>documentdocumentary.</p>")]
    [InlineData("yiwP", "<p>documentarydocumentary.</p>")]
    [InlineData("yyP", "<p>documentary.</p>\n<p>documentary.</p>")]
    public void SearchYanksOnlyTheRequestedRange(string keys, string expected)
    {
        vi.Paste("<p>documentary.</p>");
        Feed("0/document\n" + keys);
        Assert.Equal(expected, vi.Panes.Current.Document.Text.ToString());
    }

    [Fact]
    public void ASearchHighlightDoesNotTurnYIntoALineOrSelectionYank()
    {
        vi.Paste("keep <p>document</p>");
        Feed("0yiw/document\ny");
        vi.Key(Keys.Escape);
        Feed("P");
        Assert.Equal("keep <p>keepdocument</p>", vi.Panes.Current.Document.Text.ToString());
    }

    [Theory]
    [InlineData("/doc\n02ygnP", "doc: DocDocX : DOC")]
    [InlineData("?doc\n0ygNP", "docdoc: DocX : DOC")]
    [InlineData("?doc\n$y2gNP", "doc: DocDocX : DOC")]
    [InlineData("?doc\n0gngnyP", "doc: Docdoc: DocX : DOC")]
    [InlineData("/doc\n$dgn", "doc: DocX : ")]
    public void MatchSelectionsKeepSourceCaseAndFollowTheirOwnDirection(string keys, string expected)
    {
        vi.Paste("doc: DocX : DOC");
        Feed(":set ic\n0" + keys);
        Assert.Equal(expected, vi.Panes.Current.Document.Text.ToString());
    }

    [Fact]
    public void ChangeMatchRepeatsOnTheNextWholeWord()
    {
        vi.Paste("cat scatter cat cat");
        Feed("0*cgnfox");
        vi.Key(Keys.Escape);
        Feed(".");
        Assert.Equal("cat scatter fox fox", vi.Panes.Current.Document.Text.ToString());
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
