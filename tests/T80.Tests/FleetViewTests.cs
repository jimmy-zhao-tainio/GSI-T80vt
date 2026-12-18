using T80.Dml;
using T80.Study;
using Xunit;

namespace T80.Tests;

public sealed class FleetViewTests
{
    private static Fleet FleetOf(int count)
    {
        var entries = Enumerable.Range(0, count)
            .Select(i => new Member($"q{i:D5}", 10, 0, [i % 3 == 0 ? 5 : null, null]))
            .ToArray();
        return new("qualification", "main", 7, count * 10, ["slow", "timeout"], entries);
    }

    [Fact]
    public void FullMapAndTableUseTheSameGeometryForClicksAndMovement()
    {
        var view = new FleetView(FleetOf(10_000));
        var area = new Rectangle(11, 17, 960, 608);
        using var surface = new VgaSurface(new Size(1000, 650), 1);
        view.Draw(surface, area);
        view.Move(1, 1);
        Assert.Equal("q00101", view.Selected);

        // A 100 x 100 map includes a two-pixel gutter every ten positions.
        view.Pick(area, new Point(area.X + 580, area.Y + 591), 1);
        Assert.Equal("q09999", view.Selected);
        view.Pick(area, new Point(area.X + 650, area.Y + 164), 1);
        Assert.Equal("timeout", view.Watch);
        Assert.Equal("q09999", view.Selected);
        view.Cycle(1);
        Assert.Equal("slow", view.Watch);
        view.Cycle(-1);
        Assert.Equal("timeout", view.Watch);
        view.Reset();
        Assert.Equal("slow", view.Watch);
        Assert.Equal("q00000", view.Selected);
    }

    [Fact]
    public void ConfirmedEventsTakePriorityOverPartialRecordsAndCleanMisses()
    {
        var data = FleetOf(10_000);
        var members = data.Members.ToArray();
        members[10] = members[10] with { First = [0, null], Gaps = 2, Unknown = 3 };
        members[11] = members[11] with { First = [null, null], Gaps = 1 };
        members[12] = members[12] with { First = [null, null], Unknown = 1 };
        var view = new FleetView(data with { Members = members });
        using var surface = new VgaSurface(new Size(960, 608), 1);
        view.Draw(surface, new Rectangle(Point.Empty, surface.Size));
        using var image = new Bitmap(960, 608);
        using (var graphics = Graphics.FromImage(image)) surface.Present(graphics);

        // The second group on the first row starts with a solid hit,
        // two hollow partial records and a single pixel for the clean miss.
        Assert.Equal(VgaSurface.White, image.GetPixel(119, 79).ToArgb());
        foreach (int x in new[] { 124, 129 })
        {
            Assert.Equal(VgaSurface.Black, image.GetPixel(x, 79).ToArgb());
            Assert.Equal(VgaSurface.Dim, image.GetPixel(x - 1, 79).ToArgb());
        }
        Assert.Equal(VgaSurface.Dim, image.GetPixel(134, 79).ToArgb());
        Assert.Equal(VgaSurface.Black, image.GetPixel(133, 79).ToArgb());
    }

    [Fact]
    public void LocateRequiresAnExactPairWithoutMovingOnFailure()
    {
        var view = new FleetView(FleetOf(10_000));
        Assert.Equal("main@7", view.Pin);
        view.Locate("timeout", "q09999");
        Assert.Throws<InvalidDataException>(() => view.Locate("slow", "Q09999"));
        Assert.Throws<InvalidDataException>(() => view.Locate("SLOW", "q00000"));
        Assert.Equal("timeout", view.Watch);
        Assert.Equal("q09999", view.Selected);
    }

    [Fact]
    public void PagedSelectionSurvivesResizeAndExtremeInputs()
    {
        var view = new FleetView(FleetOf(12_347));
        using var surface = new VgaSurface(new Size(360, 240), 2);
        var area = new Rectangle(Point.Empty, surface.Size);
        view.Draw(surface, area);
        view.Move(0, int.MaxValue);
        Assert.Equal("q12346", view.Selected);
        view.Draw(surface, area);
        view.Draw(surface, new Rectangle(-50, -20, 960, 608));
        Assert.Equal("q12346", view.Selected);
        view.Pick(area, new Point(-1, 0), 2);
        Assert.Equal("q12346", view.Selected);
        view.Move(int.MinValue, 0);
        Assert.Equal("q00000", view.Selected);
    }

    [Fact]
    public void SmallRosterAndEmptyFleetHandleSelection()
    {
        var area = new Rectangle(0, 0, 960, 608);
        var view = new FleetView(FleetOf(3));
        view.Pick(area, new Point(50, 115), 1);
        Assert.Equal("q00002", view.Selected);

        var empty = new FleetView(FleetOf(0));
        using var surface = new VgaSurface(area.Size, 1);
        empty.Draw(surface, area);
        empty.Move(1, 1);
        empty.Pick(area, new Point(50, 115), 1);
        Assert.Null(empty.Selected);
        Assert.Equal("slow", empty.Watch);
    }

    [Fact]
    public void OffscreenMapDoesNotWriteOutsideItsAssignedArea()
    {
        var view = new FleetView(FleetOf(10_000));
        var area = new Rectangle(-70, 7, 344, 155);
        using var surface = new VgaSurface(new Size(280, 180), 1);
        surface.Fill(new Rectangle(Point.Empty, surface.Size), Color.Red.ToArgb());
        view.Draw(surface, area);
        using var image = new Bitmap(280, 180);
        using (var graphics = Graphics.FromImage(image)) surface.Present(graphics);
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            Assert.Equal(!area.Contains(x, y), image.GetPixel(x, y).ToArgb() == Color.Red.ToArgb());
    }
}
