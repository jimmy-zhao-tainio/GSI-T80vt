using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenShortcutTests
{
    [Fact]
    public void StatusUsesOnlyWholeShortcutsAndLeavesTheFullPlotInPlace()
    {
        using var view = new ListenView(() => { });
        view.Open(ListenSource.Demo);
        using var screen = new VgaSurface(new Size(960, 480), 1);
        void Paint() => view.Draw(screen, new Rectangle(Point.Empty, screen.Size));
        Paint();
        string[] choices = ["", "Space Play", "Space Play  B Band"];
        for (int n = 0; n <= 120; n++)
            Assert.Equal(choices.Last(x => x.Length <= n), view.StatusKeys(n));

        view.Press(new Point(120, 110), false, false);
        view.Release(new Point(450, 200), false);
        var selected = view.Selection;
        Assert.NotNull(selected);
        var plot = view.Field;
        Assert.Equal(screen.Size.Height - 2 * screen.CellHeight, plot.Height);
        foreach (var key in new[] { Keys.F1, Keys.K })
        {
            view.Key(key);
            Paint();
            Assert.Equal(plot, view.Field);
            Assert.Equal(selected, view.Selection);
        }
        view.Key(Keys.B);
        Assert.Empty(view.StatusKeys(120));
        view.Key(Keys.Escape);
        view.SetFocus(false);
        Paint();
        Assert.Empty(view.StatusKeys(120));
        Assert.Equal(plot, view.Field);
    }
}
