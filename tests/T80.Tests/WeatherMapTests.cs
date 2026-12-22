using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherMapTests
{
    [Fact]
    public void GlobeUsesOrthographicDistancesAndClipsFarSide()
    {
        var map = new WeatherMap(0, 0);
        map.Place(800, 600);
        Assert.True(map.Project(0, 0, out var center));
        Assert.Equal(new PointF(400, 300), center);
        Assert.True(map.Project(0, 30, out var thirty));
        Assert.True(map.Project(0, 90, out var east));
        Assert.Equal((east.X - center.X) / 2, thirty.X - center.X, .001f);
        Assert.False(map.Project(0, 135, out _));
        Assert.False(map.Locate(new(0, 1), out _, out _));
        Assert.False(map.Locate(new(801, 300), out _, out _));
    }

    [Theory]
    [InlineData(0, 179, 0, -173)]
    [InlineData(59.3, 18.1, 62, 16)]
    [InlineData(-60, -71, -64, -72)]
    public void ZoomKeepsSelectedLocationThroughTheFlatMapTransition(
        double latitude, double longitude, double targetLat, double targetLon)
    {
        var map = new WeatherMap(latitude, longitude);
        map.Place(530, 420);
        Assert.True(map.Project(targetLat, targetLon, out var anchor));
        for (int i = 0; i < 9; i++)
        {
            map.Zoom(1, anchor);
            Assert.True(map.Project(targetLat, targetLon, out var current));
            Assert.Equal(anchor.X, current.X, .005f);
            Assert.Equal(anchor.Y, current.Y, .005f);
            Assert.True(map.Locate(current, out double lat, out double lon));
            Assert.Equal(targetLat, lat, .0001);
            Assert.Equal(targetLon, lon, .0001);
        }
        Assert.True(map.Local);
        map.Zoom(-50, anchor);
        Assert.False(map.Local);
        Assert.Equal(1, map.Magnification);
    }

    [Fact]
    public void LocalChartPreservesRadialDistanceAndWrapsTheDateLine()
    {
        var map = new WeatherMap(0, 0);
        map.Center(0, 179.5, true);
        map.Place(600, 540);
        Assert.True(map.Project(0, -179.5, out var east));
        Assert.True(map.Project(1, 179.5, out var north));
        Assert.Equal(east.X - 300, 270 - north.Y, .002f);
        Assert.True(map.Locate(east, out _, out double lon));
        Assert.Equal(-179.5, lon, .0001);
        map.Drag(-100, 0);
        Assert.True(map.Project(0, -179.5, out var moved));
        Assert.Equal(east.X - 100, moved.X, .002f);
    }

    [Fact]
    public void RealCoastlinesStayCachedAndContextLabelsRespectThePane()
    {
        var map = new WeatherMap(59.33, 18.07);
        map.Place(560, 480);
        int[] pixels = map.BasePixels();
        long first = map.Version;
        Assert.Equal(VgaSurface.Black, pixels[0]);
        Assert.True(map.Project(56, 3, out var northSea));
        Assert.True(map.Project(23, 11, out var sahara));
        int Luminance(PointF p) => pixels[(int)p.Y * 560 + (int)p.X] & 255;
        Assert.Equal(0, Luminance(northSea));
        Assert.True(Luminance(sahara) > 0);
        map.Place(560, 480);
        Assert.Same(pixels, map.BasePixels());
        Assert.Equal(first, map.Version);
        var pane = new Rectangle(24, 16, 560, 480);
        using var font = new VgaSurface(new Size(608, 512), 1);
        font.Clear();
        map.DrawPlaces(font, pane, 59.33, 18.07);
        Assert.DoesNotContain(VgaSurface.White, font.Pixels.ToArray());
        map.Center(59.33, 18.07, true);
        Assert.True(map.Version > first);
        map.DrawPlaces(font, pane, 59.33, 18.07);
        Assert.Contains(VgaSurface.White, font.Pixels.ToArray());
        for (int i = 0; i < font.Pixels.Length; i++)
            if (!pane.Contains(i % font.Size.Width, i / font.Size.Width))
                Assert.Equal(VgaSurface.Black, font.Pixels[i]);
    }

    [Theory]
    [InlineData(90, 1)]
    [InlineData(160, 1)]
    [InlineData(160, 2)]
    public void TownDotAndLabelResolveTheSameSettlementAfterPanning(int zoom, int scale)
    {
        const double lat = 58.83333, lon = 15.91667; // GeoNames 2682821
        var pane = new Rectangle(8, 24, 472 * scale, 560 * scale);
        var map = new WeatherMap(58.71, 16.04);
        map.Place(pane.Width, pane.Height);
        map.Zoom(3 * Math.Log2(zoom), new PointF(pane.Width / 2f, pane.Height / 2f));
        using var font = new VgaSurface(new Size(pane.Right, pane.Bottom), scale);

        for (int step = 0; step < 3; step++)
        {
            map.DrawPlaces(font, pane, 58.588, 16.193, "Norrköping");
            Assert.True(map.Project(lat, lon, out var dot));
            Assert.True(map.TryPlace(dot, out var town));
            Assert.Equal("Rejmyre", town.Name);
            Assert.Equal(lat, town.Latitude, .00003);
            Assert.Equal(lon, town.Longitude, .00003);
            Assert.True(map.TryPlace(new(dot.X + 3 * font.CellWidth, dot.Y), out var label));
            Assert.Equal(town, label);
            Assert.False(map.TryPlace(new(dot.X, dot.Y - font.CellHeight), out _));
            map.Drag(1, -1);
            Assert.False(map.TryPlace(dot, out _));
        }
    }

    [Fact]
    public void SelectedPlaceHasPriorityAndLabelsEndAtTheGlobe()
    {
        var map = new WeatherMap(59.33, 18.07);
        var pane = new Rectangle(0, 0, 472, 560);
        map.Place(pane.Width, pane.Height);
        using var font = new VgaSurface(pane.Size, 1);
        map.Center(59.33, 18.07, true);
        map.DrawPlaces(font, pane, 59.33, 18.07, "Stockholm");
        Assert.True(map.TryPlace(new(260, 280), out var selected));
        Assert.Equal("Stockholm", selected.Name);
        Assert.Equal(59.33, selected.Latitude);
        map.Center(59.33, 18.07, false);
        map.DrawPlaces(font, pane, 59.33, 18.07, "Stockholm");
        Assert.False(map.TryPlace(new(260, 280), out _));
    }
}
