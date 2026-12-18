using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Xunit;

namespace T80.Tests;

public sealed class MdInlineTests
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePreciseSourceLocation().UsePipeTables().UseTaskLists().UseEmphasisExtras().DisableHtml().Build();

    private static List<MdCell> Read(string source, MdStyle style = MdStyle.None)
    {
        var paragraph = Assert.Single(Markdown.Parse(source, Pipeline).Descendants<ParagraphBlock>());
        return MdInline.Read(paragraph.Inline, style, source);
    }

    private static string Text(IEnumerable<MdCell> cells) => string.Concat(cells.Select(c => c.Glyph.ToString()));

    [Fact]
    public void NestedStylesKeepTheirInheritedInkAndAbsoluteScalarPositions()
    {
        const string source = "# heading\n\n[***A💺B***](local) _c_ ~~d~~ ==e==";
        var cells = Read(source, MdStyle.Dim);
        Assert.Equal("A💺B c d e", Text(cells));
        int a = source.IndexOf('A');
        Assert.Equal([a, a + 1, a + 3], cells.Take(3).Select(c => c.Source));
        Assert.All(cells.Take(3), cell =>
        {
            Assert.Equal("local", cell.Link);
            Assert.Equal(MdStyle.Dim | MdStyle.Link | MdStyle.Strong | MdStyle.Emphasis, cell.Style);
        });
        Assert.Equal(MdStyle.Dim | MdStyle.Emphasis, cells[4].Style);
        Assert.Equal(MdStyle.Dim | MdStyle.Strike, cells[6].Style);
        Assert.Equal(MdStyle.Dim | MdStyle.Inverse, cells[8].Style);
        Assert.Null(cells[4].Link);
        Assert.Empty(MdInline.Read(null));
    }

    [Fact]
    public void EscapesPointAtTheVisibleCharacterAndEntitiesAtTheAmpersand()
    {
        const string source = @"\*ab\\c\&amp; &amp; &#x1F4BA; &NotEqualTilde; <b>";
        var cells = Read(source);
        Assert.Equal("*ab\\c&amp; & 💺 ≂\u0338 <b>", Text(cells));
        Assert.Equal([1, 2, 3, 5, 6, 8], cells.Take(6).Select(c => c.Source));
        Assert.Equal(source.IndexOf(" &amp;", StringComparison.Ordinal) + 1, cells[11].Source);
        Assert.Equal(source.IndexOf("&#", StringComparison.Ordinal), cells[13].Source);
        Assert.Equal(source.LastIndexOf('&'), cells[15].Source);
        Assert.Equal(cells[15].Source, cells[16].Source);
        Assert.Equal(source.LastIndexOf('>'), cells[^1].Source);
    }

    [Fact]
    public void HardAndSoftBreaksPointAtTheOriginalLineFeeds()
    {
        const string source = "> A  \n> B\\\n> C\n>   D";
        var cells = Read(source);
        Assert.Equal("A\nB\nC D", Text(cells));
        Assert.Equal([2, 5, 8, 10, 13, 14, 19], cells.Select(c => c.Source));
    }

    [Fact]
    public void CodeRetainsLiteralSyntaxAndFindsTextPastContinuationPrefixes()
    {
        const string source = "> `` a ` b\n>   end `` `**not bold**`";
        var cells = Read(source);
        Assert.Equal("a ` b end **not bold**", Text(cells));
        Assert.Equal(source.IndexOf('a'), cells[0].Source);
        Assert.Equal(source.IndexOf('\n'), cells[5].Source);
        Assert.Equal(source.IndexOf("end", StringComparison.Ordinal), cells[6].Source);
        Assert.Equal(source.IndexOf('*'), cells[10].Source);
        Assert.Equal(MdStyle.None, cells[9].Style);
        Assert.All(cells.Where((_, i) => i != 9), cell => Assert.Equal(MdStyle.Code, cell.Style));
    }

    [Fact]
    public void ImageAltAndLinkLabelsStayVisibleWithoutResolvingDestinations()
    {
        const string source = "![*alt*](asset.png) [![icon](icon.png)](open) [ref][id]\n\n[id]: ../a?b&amp;c";
        var paragraph = Assert.Single(Markdown.Parse(source, Pipeline).Descendants<ParagraphBlock>());
        foreach (var link in paragraph.Inline!.Descendants<LinkInline>())
            link.GetDynamicUrl = () => throw new InvalidOperationException("Never resolve a destination during layout.");
        var cells = MdInline.Read(paragraph.Inline, source: source);
        Assert.Equal("alt icon ref", Text(cells));
        Assert.Equal("asset.png", cells[0].Link);
        Assert.Equal(MdStyle.Emphasis | MdStyle.Link, cells[0].Style);
        Assert.Equal("open", cells[4].Link);
        Assert.Equal("../a?b&c", cells[9].Link);
        Assert.Equal(source.IndexOf("ref", StringComparison.Ordinal), cells[9].Source);
        Assert.Null(cells[8].Link);
    }

    [Fact]
    public void AutolinksAndEmptyLabelsHaveVisibleDestinations()
    {
        const string source = "<a@b.test> <https://example.test> ![](<image one.png>)";
        var cells = Read(source);
        Assert.Equal("a@b.test https://example.test image one.png", Text(cells));
        Assert.Equal("mailto:a@b.test", cells[0].Link);
        Assert.Equal(1, cells[0].Source);
        Assert.Equal("https://example.test", cells[9].Link);
        Assert.Equal("image one.png", cells[^1].Link);
        Assert.Equal(source.LastIndexOf('g'), cells[^1].Source);
    }

    [Fact]
    public void TaskBoxesUseThreeSeparateSourcePositionsEvenWhenNested()
    {
        const string source = "> - [ ] one\n>   - [X] two";
        var items = Markdown.Parse(source, Pipeline).Descendants<ParagraphBlock>().ToArray();
        Assert.Equal(2, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            var cells = MdInline.Read(items[i].Inline);
            Assert.Equal(i == 0 ? "[ ] one" : "[x] two", Text(cells));
            int bracket = i == 0 ? source.IndexOf('[') : source.LastIndexOf('[');
            Assert.Equal(Enumerable.Range(bracket, 3), cells.Take(3).Select(c => c.Source));
            Assert.All(cells.Take(3), cell => Assert.Equal(MdStyle.Task, cell.Style));
            Assert.Equal(MdStyle.None, cells[3].Style);
        }
    }

    [Fact]
    public void PipeTablePaddingAndEscapedPipeDoNotShiftClicks()
    {
        const string source = "# preface\n\n> |  A  |   B |\n> |-----|-----|\n> |   ab\\|cd  | other |";
        var blocks = Markdown.Parse(source, Pipeline).Descendants<ParagraphBlock>().ToArray();
        var cells = MdInline.Read(blocks[2].Inline);
        Assert.Equal("ab|cd", Text(cells));
        int at = source.IndexOf("ab", StringComparison.Ordinal);
        Assert.Equal([at, at + 1, at + 3, at + 4, at + 5], cells.Select(c => c.Source));
        Assert.Equal(source.IndexOf('A'), MdInline.Read(blocks[0].Inline).Single().Source);
    }
}
