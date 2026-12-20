using T80.Analysis;
using T80.Correlation;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ExpectationFieldTests
{
    [Fact]
    public async Task RuntimeOpensTheOutlierAndEnterVisitsBothRecordValues()
    {
        using var image = new LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open();
        async Task Ex(string command)
        {
            foreach (char c in ":" + command) vi.Type(c);
            vi.Key(Keys.Enter);
            await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Null(vi.Message);
        }
        await Ex("runtime expect");
        var field = Assert.IsType<ObservationField>(vi.Field);
        Assert.Contains("EXPECT   X 32   Y 39   2464/4096   PROPERTIES   1 UNEXPECTED   256 PERMITTED", field.Describe());
        Assert.Contains("1/512 FAILED", field.Describe());
        vi.Type('p');
        Assert.Contains("1 FAILED   511 PASSED", vi.Field!.Describe());
        Assert.Equal("(:RACK 39 :CHANNEL 32)  :REFERENCE", vi.Field.Selected);
        Assert.Equal(":EXTERNAL", vi.Field.Expectation!.Cells[0].Detail);
        Assert.Equal(":INTERNAL", vi.Field.Expectation!.Cells[1].Detail);
        vi.Type('p');
        Assert.Same(field, vi.Field);
        var row = Assert.IsType<Observation>(field.Expectation);
        Assert.Equal(2464, row.Cells[0].Ordinal);
        Assert.Equal(1633, row.Cells[1].Ordinal);
        Assert.Contains("EXTERNAL", row.Cells[0].Detail);
        Assert.Contains("INTERNAL", row.Cells[1].Detail);
        using var font = new VgaSurface(new Size(1200, 688), 1);
        field.Draw(font, new(0, 0, 1200, 688), null);
        var spot = field.Camera.Cursor;
        var bounds = field.Camera.Bounds;
        Assert.InRange((double)(spot.X - bounds.X) / bounds.Width, .5, .505);
        Assert.InRange((double)(spot.Y - bounds.Y) / bounds.Height, .601, .606);
        Assert.Equal(":REFERENCE", field.SelectedProperty?.Name.Label);
        Assert.Equal("unexpected", field.SelectedProperty?.Status);
        vi.Type('v');
        field.Draw(font, new(0, 0, 1200, 688), null);
        Assert.Same(row, field.Expectation);
        Assert.Contains("EXPECT   :REFERENCE", field.Describe());
        var reference = field.Camera.Cursor;
        vi.Type('.');
        Assert.Equal(":TRIM", field.SelectedProperty?.Name.Label);
        Assert.Equal("permitted", field.SelectedProperty?.Status);
        Assert.True(field.Move(reference));
        Assert.Same(row, field.Expectation);
        Assert.Equal(":REFERENCE", field.SelectedProperty?.Name.Label);
        vi.Type('v');
        Assert.Equal(spot, field.Camera.Cursor);
        vi.Key(Keys.Right);
        Assert.Equal("permitted", field.Expectation?.Detail);
        Assert.True(field.Move(spot));
        Assert.Same(row, field.Expectation);
        vi.Type('j');
        Assert.Equal("same", field.Expectation?.Detail);
        vi.Type('n');
        Assert.Same(row, field.Expectation);
        vi.Type(']');
        vi.Type('+');
        vi.Key(Keys.Enter);
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.Contains("EXTERNAL", vi.Panes.All[0].Document.Text.ToString());
        Assert.Contains("INTERNAL", vi.Panes.All[1].Document.Text.ToString());
        Assert.All(vi.Panes.All, p => Assert.Equal(5, p.Document.Text.LineAt(p.Caret)));
        await Ex("corr");
        Assert.Same(field, vi.Field);
        Assert.Same(row, field.Expectation);
        Assert.Equal(3, field.GainDb);
        Assert.Equal(2, field.Camera.Zoom);
    }

    [Fact]
    public async Task SharedCoordinatesKeepBothIdentitiesAndSortNumericAxesBeforePrinting()
    {
        using var image = new LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open();
        vi.Type('i');
        vi.Paste("""
            (vi-expect
              (expect '((:a 10 :west (:rate 1)) (:b 10 :west (:rate nil)) (:c 2 :east ()))
                      '((:c 2 :east ()) (:b 2 :east (:rate 2)) (:a 10 :west (:rate 1)))
                      :identity #'first :x #'second :y #'third :properties #'fourth))
            """);
        vi.Key(Keys.Escape);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        var field = Assert.IsType<ObservationField>(vi.Field);
        using var font = new VgaSurface(new Size(960, 544), 1);
        field.Draw(font, new(0, 0, 960, 544), null);
        Assert.Equal(":B", field.Selected);
        Assert.Equal("NIL", field.SelectedProperty?.Before);
        Assert.Contains("X 10   Y :WEST   GROUP 2/2", field.Describe());
        var spot = field.Camera.Cursor;
        Assert.True(spot.X > field.Camera.Bounds.Width / 2);
        Assert.True(spot.Y < field.Camera.Bounds.Height / 2);
        vi.Key(Keys.Tab);
        Assert.Equal(":A", field.Selected);
        Assert.False(field.Move(spot));
        vi.Key(Keys.Shift | Keys.Tab);
        Assert.Equal(":B", field.Selected);
        vi.Key(Keys.Down);
        Assert.Equal(":C", field.Selected);
        vi.Type('v');
        field.Draw(font, new(0, 0, 960, 544), null);
        Assert.Contains("EXPECT   RECORD", field.Describe());
        vi.Type('v');
        Assert.True(field.Move(spot));
        Assert.Equal(":B", field.Selected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequiredValuesOpenEvenIfNothingChangedOrBothSnapshotsAreEmpty(bool exists)
    {
        using var image = new LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open();
        vi.Type('i');
        string snapshot = exists ? "'((:a :trim 0))" : "nil";
        vi.Paste($"""
            (let ((snapshot {snapshot}))
              (vi-expect (expect snapshot snapshot :identity #'first :properties #'rest
                                 :require '((:absent :old) (:value :a :trim 3)))))
            """);
        vi.Key(Keys.Escape);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        var field = Assert.IsType<ObservationField>(vi.Field);
        Assert.Contains("REQUIRED   2/2   1 FAILED   1 PASSED", field.Describe());
        Assert.Equal(":A  :TRIM", field.Selected);
        using var font = new VgaSurface(new Size(960, 544), 1);
        field.Draw(font, new(0, 0, 960, 544), null);
        vi.Type('p');
        if (exists)
        {
            Assert.Contains("1/2 FAILED", vi.Field!.Describe());
            Assert.Equal("same", vi.Field.Expectation!.Detail);
            vi.Type('p');
        }
        Assert.Same(field, vi.Field);
        vi.Key(Keys.Enter);
        Assert.Equal(3, vi.Panes.All.Count);
        Assert.True(vi.Panes.All[0].Document.Dirty);
        Assert.Contains("(vi-expect", vi.Panes.All[0].Document.Text.ToString());
        Assert.Equal("3", vi.Panes.All[1].Document.Text.ToString());
        Assert.Equal(exists ? "0" : "[missing record]", vi.Panes.All[2].Document.Text.ToString());
    }

    [Fact]
    public void NavigationVisitsAdditionsAndRemovalsEvenWhenDisplayTextMatches()
    {
        static Cell Value(string text) => new("present", [], text, Ordinal: 1);
        var missing = new Cell("absent", []);
        var field = new ObservationField(new FieldReport(new Report("expect", ["BEFORE", "AFTER"],
        [
            new("one", [Value("NIL"), Value("NIL")], "same"),
            new("two", [Value(""), missing], "unexpected"),
            new("three", [Value("a"), Value("b")], "permitted"),
            new("four", [missing, Value("NIL")], "unexpected")
        ], [], 4), []));
        Assert.Equal("two", field.Selected);
        field.Key("n");
        Assert.Equal("four", field.Selected);
        field.Key("N");
        Assert.Equal("two", field.Selected);
        field.Key("l");
        Assert.Equal("three", field.Selected);
        field.Key("h");
        Assert.Equal("two", field.Selected);
        field.Key("k");
        Assert.Equal("one", field.Selected);
        field.Key("N");
        Assert.Equal("four", field.Selected);
    }
}
