using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Xunit;

namespace T80.Tests;

public sealed class MdTableTests
{
    private const string Places = "Intro\n\n| Place | Axis | Value |\n|:--|:-:|--:|\n| Ada | x | 123 |\n| Bert | yz | 8 |";

    private static Table Parse(string source)
    {
        var parser = new MarkdownPipelineBuilder().UsePreciseSourceLocation().UsePipeTables()
            .UseTaskLists().UseEmphasisExtras().DisableHtml().Build();
        return Assert.Single(Markdown.Parse(source, parser).Descendants<Table>());
    }

    private static string Text(IEnumerable<MdCell> cells) => string.Concat(cells.Select(c => c.Glyph.ToString()));

    private static string[] Lines(MdRow[] rows) => rows.Select(r => Text(r.Cells)).ToArray();

    [Fact]
    public void NaturalWidthAlignsEachColumnAndUsesStrongHeadersWithDimRules()
    {
        var rows = MdTable.Layout(Parse(Places), 80, Places).ToArray();
        Assert.Equal([
            "┌───────┬──────┬───────┐",
            "│ Place │ Axis │ Value │",
            "├───────┼──────┼───────┤",
            "│ Ada   │  x   │   123 │",
            "│ Bert  │  yz  │     8 │",
            "└───────┴──────┴───────┘"
        ], Lines(rows));
        Assert.Equal(rows[1].Source, rows[0].Source);
        Assert.Equal(rows[1].Source, rows[2].Source);
        Assert.Equal(rows[^2].Source, rows[^1].Source);
        for (int i = 0; i < rows.Length; i++)
        foreach (var cell in rows[i].Cells)
        {
            if (char.IsAsciiLetterOrDigit((char)cell.Glyph.Value))
                Assert.Equal(i == 1 ? MdStyle.Strong : MdStyle.None, cell.Style);
            else
            {
                Assert.True(cell.Style.HasFlag(MdStyle.Decoration));
                if (cell.Glyph.Value != ' ') Assert.True(cell.Style.HasFlag(MdStyle.Dim));
            }
        }
    }

    [Fact]
    public void NarrowColumnWrapsByWordWithoutDisplacingNumbersOrLosingTheContinuationOffset()
    {
        const string source = "| Id | Note | n |\n|:---|:---|---:|\n| 12 | Near once blue lake | 8 |\n| 2 | Land | 900 |";
        var rows = MdTable.Layout(Parse(source), 24, source).ToArray();
        Assert.Equal([
            "┌────┬───────────┬─────┐",
            "│ Id │ Note      │   n │",
            "├────┼───────────┼─────┤",
            "│ 12 │ Near once │   8 │",
            "│    │ blue lake │     │",
            "├────┼───────────┼─────┤",
            "│ 2  │ Land      │ 900 │",
            "└────┴───────────┴─────┘"
        ], Lines(rows));
        Assert.Equal(source.IndexOf("blue", StringComparison.Ordinal), rows[4].Source);
        Assert.Equal(rows[4].Source, rows[5].Source);
    }

    [Fact]
    public void NarrowSplitsKeepEveryFieldInSourceOrderEvenAtOneColumn()
    {
        var table = Parse(Places);
        Assert.Empty(MdTable.Layout(table, 0, Places));
        for (int width = 1; width <= 30; width++)
        {
            var rows = MdTable.Layout(table, width, Places).ToArray();
            Assert.All(rows, r => Assert.InRange(r.Cells.Length, 1, width));
            Assert.True(rows.Select(r => r.Source).SequenceEqual(rows.Select(r => r.Source).Order()));
            var body = rows.SelectMany(r => r.Cells).Where(c => !c.Style.HasFlag(MdStyle.Decoration));
            Assert.Equal("PlaceAxisValueAdax123Bertyz8", Text(body.OrderBy(c => c.Source)));
        }
        Assert.Equal([
            "┌──────────┐", "│ Place    │", "│   Axis   │", "│    Value │", "├──────────┤",
            "│ Ada      │", "│    x     │", "│      123 │", "├──────────┤",
            "│ Bert     │", "│    yz    │", "│        8 │", "└──────────┘"
        ], Lines(MdTable.Layout(table, 12, Places).ToArray()));
    }

    [Fact]
    public void NestedStylesLinksSurrogatesAndEscapesKeepOriginalUtf16OffsetsAcrossReflow()
    {
        const string source = "\U0001F311\n\n|  *name*  | target |\n|:---|--:|\n| \U0001F680x | [link](a.md) |\n|a\\|b| 99 |";
        var table = Parse(source);
        foreach (int width in new[] { 1, 8, 14, 80 })
        {
            var cells = MdTable.Layout(table, width, source).SelectMany(r => r.Cells)
                .Where(c => !c.Style.HasFlag(MdStyle.Decoration)).OrderBy(c => c.Source).ToArray();
            Assert.Equal("nametarget\U0001F680xlinka|b99", Text(cells));
            foreach (var c in cells) Assert.Equal(c.Glyph.ToString(), source.Substring(c.Source, c.Glyph.Utf16SequenceLength));
            Assert.Equal(MdStyle.Strong | MdStyle.Emphasis, cells[0].Style);
            Assert.Equal("link", Text(cells.Where(c => c.Link == "a.md")));
        }
    }

    [Fact]
    public void SparseInputCannotForceAnOversizedRectangularAllocation()
    {
        var first = new TableRow();
        for (int i = 0; i < 1024; i++) first.Add(new TableCell());
        var table = new Table { first };
        for (int i = 0; i < 1024; i++) table.Add(new TableRow());
        Assert.Throws<InvalidDataException>(() => MdTable.Layout(table, 80).First());
    }

    [Fact]
    public void MissingCellsAndExtraUndeclaredColumnsStayInTheGrid()
    {
        const string source = "intro\n\n|A|B|\n|--|--|\n|||z|t|\n|x|\n";
        var rows = MdTable.Layout(Parse(source), 40, source).ToArray();
        Assert.Equal("│ A │ B │   │   │", Text(rows[1].Cells));
        Assert.Equal("│   │   │ z │ t │", Text(rows[3].Cells));
        Assert.Equal("│ x │   │   │   │", Text(rows[4].Cells));
        Assert.All(rows.SelectMany(r => r.Cells), c => Assert.InRange(c.Source, source.IndexOf('|'), source.Length - 1));
    }
}
