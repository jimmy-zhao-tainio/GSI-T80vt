using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class ListenShortcutTests
{
    [Fact]
    public void StripKeepsWholePairsAndTheWayBack()
    {
        const string full = "I Inference  W Decay view  S Spectrogram";
        const string compact = "I Inference  W Decay  S Sweep";
        foreach (bool open in new[] { false, true })
        {
            string suffix = open ? "F1 Hide  Q Back" : "F1 Help  Q Back";
            string[] choices = ["Q Back", suffix, "I Inference  " + suffix,
                "I Inference  W Decay  " + suffix, compact + "  " + suffix, full + "  " + suffix];
            for (int cols = 12; cols <= 160; cols++)
            {
                string line = ListenView.FitListenKeys(full, compact, cols, true, open);
                Assert.Equal(choices.Last(s => s.Length <= cols), line);
            }
        }
    }

    [Theory]
    [InlineData(Keys.F1)]
    [InlineData(Keys.K)]
    public void HelpCanOpenAndCloseWithoutChangingTheSelectedAudio(Keys help)
    {
        using var view = new ListenView(() => { }) { HelpKey = help };
        view.Open(ListenSource.Demo);
        using var screen = new VgaSurface(new Size(960, 480), 1);
        void Paint() => view.Draw(screen, new Rectangle(Point.Empty, screen.Size));
        Paint();
        view.Press(new Point(120, 110), false, false);
        view.Release(new Point(450, 200), false);
        var selected = view.Selection;
        Assert.NotNull(selected);
        var plot = view.Field;
        view.Key(help);
        Paint();
        Assert.True(view.Field.Height < plot.Height);
        view.Key(help);
        Paint();
        Assert.Equal(plot, view.Field);
        Assert.Equal(selected, view.Selection);

        // Text input owns the keyboard while the frequency band is open.
        view.Key(Keys.B);
        view.Key(help);
        view.Key(Keys.Escape);
        Paint();
        Assert.Equal(plot, view.Field);
        view.SetFocus(false);
        Paint();
        Assert.Equal(plot.Height + screen.CellHeight, view.Field.Height);
    }
}
