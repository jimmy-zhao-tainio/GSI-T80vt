using Xunit;

namespace T80.Tests;

public sealed class MdBarsTests
{
    private static string Text(MdRow row) => string.Concat(row.Cells.Select(c => c.Glyph.ToString()));
    private static MdRow[] Chart(string lines, int width = 50) =>
        new MdBlocks("```t80-bars\n" + lines + "\n```").Layout(width).ToArray();

    [Fact]
    public void OneScaleAcrossBothSignsUsesHalfCellsAndACommonZeroAxis()
    {
        var rows = Chart("-2 A\n-1 B\n0 C\n+1 D\n+2 E", 21);
        Assert.Equal([
            "A -2  ███████│       ",
            "B -1     ▐███│       ",
            "C  0         │       ",
            "D +1         │███▌   ",
            "E +2         │███████"
        ], rows.Select(Text));
        foreach (var row in rows)
        {
            Assert.Equal(MdStyle.Dim | MdStyle.Decoration, row.Cells[13].Style);
            Assert.All(row.Cells[5..], c => Assert.True(c.Style.HasFlag(MdStyle.Decoration)));
        }
    }

    [Fact]
    public void EqualOppositesKeepEqualLengthsWhenTheGridHasAnOddSpareCell()
    {
        var rows = Chart("-1 A\n+1 B", 20);
        Assert.Contains("██████│", Text(rows[0]));
        Assert.Contains("│██████", Text(rows[1]));
        Assert.DoesNotContain("▌", Text(rows[1]));
        Assert.DoesNotContain("▐", Text(rows[0]));
    }

    [Fact]
    public void RelativeDeviationsKeepSmallSignsAndExactNumbersAtFiftyCells()
    {
        var rows = Chart("0.100 North\n-0.025 South\n1.760 West");
        Assert.Equal("North  0.100   │██", Text(rows[0]).TrimEnd());
        Assert.Equal("South -0.025  ▐│", Text(rows[1]).TrimEnd());
        Assert.Equal("West   1.760   │" + new string('█', 34), Text(rows[2]));
        var tiny = Chart("-0.0000001 A\n0.00001 B\n999999 C");
        Assert.Contains("▐│", Text(tiny[0]));
        Assert.Contains("│▌", Text(tiny[1]));
    }

    [Theory]
    [InlineData("-1 A\n-2 B", "█████████████│")]
    [InlineData("1 A\n2 B", "│██████████████")]
    [InlineData("0 A\n0 B", "       │       ")]
    public void OneSidedAndZeroSeriesHaveWellDefinedOrigins(string input, string expected) =>
        Assert.EndsWith(expected, Text(Chart(input, 20)[1]));

    [Fact]
    public void ReadingAndSearchingTrackFieldsThroughIndentationAndReflow()
    {
        const string input = "intro\n\n> ```t80-bars\n>   -.75   West \U0001F311 receiver\n> +1.0\tSouth end  \n> ```";
        for (int width = 1; width <= 64; width++)
        {
            var page = new MarkdownPage(input, width);
            for (int i = 0; i < page.Count; i++)
                Assert.InRange(page[i].Cells.Length, 0, width);
            if (width < 8) continue;
            foreach (string field in new[] { "-.75", "West", "receiver", "+1.0", "South", "end" })
            {
                int at = input.IndexOf(field, StringComparison.Ordinal);
                var row = page[page.RowAt(at)];
                Assert.Contains(row.Cells, c => c.Source == at && c.Glyph.Value == field[0]);
            }
            foreach (var cell in Enumerable.Range(2, page.Count - 2).SelectMany(i => page[i].Cells))
                if (!cell.Style.HasFlag(MdStyle.Decoration))
                    Assert.Equal(input.Substring(cell.Source, cell.Glyph.Utf16SequenceLength), cell.Glyph.ToString());
        }
        var narrow = Chart("0.100 North\n-0.025 South", 12);
        Assert.Equal("North  0.100", Text(narrow[0]));
        Assert.Equal("South -0.025", Text(narrow[2]));
        Assert.All(narrow[1].Cells, c => Assert.True(c.Style.HasFlag(MdStyle.Decoration)));
    }

    [Fact]
    public void InvalidOrOversizedSeriesRemainLiteralInTheirEntirety()
    {
        string[] series = ["", "NaN foo", "∞ bar", "3,5 foo", "1e2 A", "1.1% X", "1   ",
            "1 A\nbad B", "1 A\n\n2 B", "1 " + new string('a', 255),
            new string('1', 33) + " X", string.Join('\n', Enumerable.Repeat("1 A", 129))];
        foreach (var input in series)
            Assert.Equal("┌ t80-bars", Text(Chart(input)[0]));
        var open = new MdBlocks("```t80-bars\n1 A\n2 B").Layout(60);
        Assert.Equal("┌ t80-bars", Text(open.First()));
    }
}
