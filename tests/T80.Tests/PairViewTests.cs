using T80.Analysis;
using T80.Correlation;
using Xunit;

namespace T80.Tests;

public sealed class PairViewTests
{
    private static ObservationField View(params (int Line, string A, string B)[] trials)
    {
        const string file = "trials.tsv";
        var lines = trials.Select(t => new FieldLine(file, t.Line, $"sample\t{t.Line}\t{t.A}\t{t.B}")).ToArray();
        var rows = trials.Select(t => new Observation(t.Line.ToString(),
            [new("present", [new(file, t.Line, t.Line.ToString())], t.A), new("present", [], t.B)], "sample"));
        return new(new FieldReport(new("pair", ["A", "B"], rows.ToArray(), [], trials.Length), lines));
    }

    [Fact]
    public void MismatchesLeadTheSummaryAndRetainEveryPhysicalLine()
    {
        var view = View((2, "c", "c"), (4, "a", "A"), (6, "", " "), (8, "c", "c"),
            (9, "", " "), (11, "A", "a"), (20, "c", "c"));
        Assert.Contains("2/7   4 DIFFER   3 DISTINCT MISMATCHES", view.Describe());
        Assert.Equal("4", view.Selected); // First difference in the original order.
        view.Key("<S-Tab>");
        Assert.Equal("6", view.Selected); // Largest difference group, ahead of more frequent matches.
        view.Key("]");
        Assert.Equal("sample\t9\t\t ", view.Targets().First!.Text);
        Assert.Contains("2/2 IN GROUP", view.Describe());
        view.Key("]");
        Assert.Equal(6, view.Targets().First!.Line);
        view.Key("[");
        Assert.Equal(9, view.Targets().First!.Line);
        view.Key("<Tab>");
        Assert.Equal("4", view.Selected);
        view.Key("<Tab>");
        Assert.Equal("11", view.Selected); // Swapping outcomes creates a different group.
        view.Key("<Tab>");
        Assert.Equal("2", view.Selected);
        view.Key("N");
        Assert.Equal("11", view.Selected);
        view.Key("n");
        Assert.Equal("4", view.Selected);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void MarksAndTrialRowsUseTheSameOriginalInputOrder(int scale)
    {
        var view = View((2, "x", "x"), (5, "a", "b"), (7, "x", "x"), (8, "a", "b"));
        using var font = new VgaSurface(new Size(1000 * scale, 496 * scale), scale);
        var area = new Rectangle(8 * scale, 8 * scale, 960 * scale, 432 * scale);
        view.Draw(font, area, null);
        Point At(int x, int y) => new(area.X + x * scale, area.Y + y * scale);
        // Four inputs. The 34-cell strip has its last mark at 7/8 of its width.
        Assert.False(view.Move(At(34, 24))); // First input belongs to the agreement row.
        Assert.True(view.Move(At(238, 24)));
        Assert.Equal("8", view.Selected);
        Assert.True(view.Press(At(408, 40))); // Agreement group.
        Assert.Equal("2", view.Selected);
        Assert.True(view.Press(At(90, 104))); // Third trial in the physical list.
        Assert.Equal(7, view.Targets().First!.Line);
        view.Scroll(At(420, 20), false, -1);
        Assert.Equal("5", view.Selected);
        view.Scroll(At(90, 104), false, 1);
        Assert.Equal("7", view.Selected);
        Assert.False(view.Press(new Point(-1, -1)));
    }

    [Fact]
    public void LongSharedPrefixesCannotHideTheDistinguishingCharacters()
    {
        var common = new string('a', 2000);
        var view = View((9, common + "X", common + "Y"));
        using var font = new VgaSurface(new Size(960, 160), 1);
        view.Draw(font, new(Point.Empty, font.Size), null);
        // The two output cells have identical placement within the summary band.
        bool different = false;
        for (int y = 16; y < 32; y++)
        for (int x = 0; x < 38 * 8; x++)
            different |= font.Pixels[y * 960 + 42 * 8 + x] != font.Pixels[y * 960 + 81 * 8 + x];
        Assert.True(different);
        Assert.Equal($"sample\t9\t{common}X\t{common}Y", view.Targets().First!.Text);
    }

    [Fact]
    public void FullFamilyRetainsOriginalSelectionThroughResizeAndPaging()
    {
        var view = View(Enumerable.Range(2, 512).Select(i => (i, i.ToString(), i.ToString())).ToArray());
        using var font = new VgaSurface(new Size(1024, 600), 1);
        view.Key("<End>");
        foreach (var size in new[] { font.Size, new Size(160, 96), new Size(64, 32), font.Size })
        {
            view.Draw(font, new(Point.Empty, size), null);
            view.Key("n");
            Assert.Equal(513, view.Targets().First!.Line);
            Assert.Contains("512/512   0 DIFFER", view.Describe());
        }
        view.Key("<PageUp>");
        Assert.InRange(view.Index, 1, 510);
        view.Key("<PageDown>");
        Assert.Equal("513", view.Selected);
    }
}
