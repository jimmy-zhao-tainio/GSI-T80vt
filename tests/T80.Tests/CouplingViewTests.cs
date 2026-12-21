using T80.Analysis;
using T80.Correlation;
using Xunit;

namespace T80.Tests;

public sealed class CouplingViewTests
{
    private static CouplingView Reading(int length = 6)
    {
        var timeline = Enumerable.Range(0, length).Select(i =>
            new CouplingColumn(i.ToString("x40"), "2026-12-01", "parent", i % 2 == 0, true, $"Edit {i}")).ToArray();
        string Eligible(string mask) => mask.PadRight(length, '1');
        string Hits(string mask) => mask.PadRight(length, '0');
        return new(new("folder/A.cs", timeline[^1].Id, 20, 22, timeline,
            [new("B.cs", Eligible("10111?"), Hits("101100"), 2, length / 2, 1, length / 2 - 2),
             new("C.cs", Eligible("111111"), Hits("000110"), 1, length / 2, 1, length / 2)], ["Coverage"]));
    }

    [Fact]
    public void OnePositionMeansOneCommitAcrossAllFiles()
    {
        var view = Reading();
        using var font = new VgaSurface(new Size(1200, 480), 1);
        view.Draw(font, new(Point.Empty, font.Size), null);
        Assert.Equal("B.cs", view.Selected);
        Assert.Contains("21/22", view.Describe());
        Assert.Equal(new[] { "A + B", "absent", "A + B", "B only", "A only", "unknown" },
            Enumerable.Range(0, 6).Select(view.State));
        var plot = view.Plot;
        Assert.True(view.Press(new(plot.Left + plot.Width / 4, plot.Top + 1)));
        Assert.Equal("Edit 1", view.Commit.Subject);
        Assert.True(view.Move(new(plot.Left + plot.Width / 4, plot.Bottom - 1)));
        Assert.Equal("C.cs", view.Selected);
        Assert.Equal("Edit 1", view.Commit.Subject);
        Assert.Equal("neither", view.State(view.Column));
        view.Key(" ");
        view.Key("<End>");
        Assert.Equal(5, view.Column);
        view.Key("N");
        view.Draw(font, new(Point.Empty, font.Size), null);
        Assert.False(view.Press(new(plot.Left + 1, plot.Top + 1)));
        view.Key("N");
        view.Key("<BS>");
        view.Key("<Home>");
        Assert.Equal("B.cs", view.Selected);
        Assert.Equal(5, view.Column);
    }

    [Fact]
    public void LongHistoriesCanInspectEachCommitAtNarrowWidths()
    {
        var view = Reading(5000);
        using var font = new VgaSurface(new Size(816, 336), 1);
        view.Key("<CR>");
        view.Key("<End>");
        view.Key("<CR>");
        view.Draw(font, new(Point.Empty, font.Size), null);
        Assert.True(view.Press(new(view.Plot.Right - 1, view.Plot.Top + 1)));
        Assert.Equal(4999, view.Column);
        view.Key("<Left>");
        Assert.Equal("Edit 4998", view.Commit.Subject);
        view.Draw(font, new(0, 0, 96, 48), null);
        Assert.True(view.Plot.IsEmpty);
        view.Key(" ");
        view.Draw(font, new(0, 0, 96, 48), null);
        Assert.Equal("Edit 4998", view.Commit.Subject);
    }
}
