using Xunit;

namespace T80.Tests;

public sealed class CellLineTests
{
    [Theory]
    [InlineData("", 1, "")]
    [InlineData("one two three", 8, "one two |three")]
    [InlineData("abc def ghi", 6, "abc |def |ghi")]
    [InlineData("ab    cd", 5, "ab   | cd")]
    [InlineData("abcdef", 3, "abc|def")]
    [InlineData("a\U0001f600cd", 2, "a\U0001f600|cd")]
    [InlineData("a\tb", 6, "a|\t|b")]
    [InlineData("a\tb", 0, "a\tb")]
    public void RowsAreSlicesOfTheOriginalText(string source, int width, string expected)
    {
        var line = new CellLine(source, width);
        Assert.Equal(expected, string.Join('|', Enumerable.Range(0, line.Count)
            .Select(i => source[line[i].Start..line[i].End])));
        Assert.Equal(line.Count - 1, line.RowAt(source.Length));
    }

    [Fact]
    public void AClippedTabStillOccupiesAllOfItsLogicalColumns()
    {
        var line = new CellLine("\t", 3);
        Assert.Equal(new CellRow(0, 1, 0, 3), line[0]);
        Assert.Equal(8, line.Columns);
        Assert.Equal(0, line.Position(0, 2));
        Assert.Equal(1, line.Position(0, 3));
        Assert.Equal(0, line.IndexAt(7));
        Assert.Equal(1, line.IndexAt(8));
    }

    [Fact]
    public void EveryCellHitsItsScalarAcrossReflowAndTabStops()
    {
        const string text = "a\t\U0001f603\tq  wx\t yz\U0001f600abcdefgh";
        for (int width = 1; width <= 30; width++)
        {
            var line = new CellLine(text, width);
            int index = 0, column = 0;
            for (int n = 0; n < line.Count; n++)
            {
                var row = line[n];
                Assert.Equal((index, column), (row.Start, row.Column));
                Assert.InRange(row.Width, 1, width);
                while (index < row.End)
                {
                    Assert.Equal(n, line.RowAt(index));
                    Assert.Equal(column, line.ColumnAt(index));
                    int cells = text[index] == '\t' ? 8 - column % 8 : 1;
                    for (int c = column; c < column + cells; c++)
                    {
                        Assert.Equal(index, line.IndexAt(c));
                        if (c - row.Column < width) Assert.Equal(index, line.Position(n, c - row.Column));
                    }
                    column += cells;
                    index += char.IsSurrogatePair(text, index) ? 2 : 1;
                }
                Assert.Equal(index, row.End);
                Assert.Equal(Math.Min(width, column - row.Column), row.Width);
            }
            Assert.Equal(text.Length, index);
            Assert.Equal(column, line.Columns);
        }
    }
}
