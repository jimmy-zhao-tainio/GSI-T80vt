using System.Text;
using T80.Layout;
using T80.Screen;
using T80.Terminal;
using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherViewTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static Forecast Reading() => new(new("Stockholm", "SE", 59.33, 18.07, "Europe/Stockholm"),
        Enumerable.Range(-24, 99).Select(t => new Hour(Noon.AddHours(t), -2, 0, 0, 0, 1000, 0, 0)).ToArray());

    [Fact]
    public void WeatherIsItsOwnTranscriptBlockAndReturnsFocusToThePrompt()
    {
        using var transcript = new Transcript(new TerminalScreen(120, 35));
        var weather = new WeatherView("Stockholm", () => { });
        var reading = Reading();
        weather.SetForecast(reading, Noon.AddMinutes(47));
        transcript.InsertWeather(weather);
        Assert.Same(weather, transcript.Focus!.Weather);
        Assert.Equal(Noon, weather.Selected!.Time);
        Assert.False(transcript.Inspecting);
        using var font = new VgaSurface(new Size(960, 496), 1);
        var area = new Rectangle(8, 8, 944, 480);
        weather.Draw(font, area);
        weather.Key(Keys.Right);
        Assert.Equal(Noon.AddHours(1), weather.Selected.Time);
        weather.Key(Keys.Home);
        Assert.Equal(Noon, weather.Selected.Time);
        Assert.True(weather.Press(new(224, 120), false, true));
        Assert.True(weather.Local);
        weather.Key(Keys.D0);
        Assert.False(weather.Local);
        Assert.True(transcript.TryLeaveViewer(Keys.Q));
        Assert.Null(transcript.Focus);
    }

    [Fact]
    public void ChangingStationKeepsTheViewedInstantAndZoom()
    {
        using var weather = new WeatherView("Stockholm", () => { });
        var reading = Reading();
        weather.SetForecast(reading, Noon);
        weather.Key(Keys.L);
        weather.Key(Keys.Right);
        var hours = reading.Hours.Skip(1).Select(h => h with { Time = h.Time.ToOffset(TimeSpan.FromHours(-5)) }).ToArray();
        weather.SetForecast(new(new("New York", "US", 40.7, -74, "America/New_York"), hours),
            Noon.AddMinutes(2), preserveMap: true);
        Assert.True(weather.Local);
        Assert.Equal(Noon.AddHours(1), weather.Selected!.Time);
        Assert.Equal(8, weather.Selected.Time.Hour);
        weather.Key(Keys.Home);
        Assert.Equal(Noon, weather.Selected.Time);
    }

    [Fact]
    public async Task HoverDragAndDoubleClickDoNotRequestAStation()
    {
        int redraws = 0;
        using var weather = new WeatherView("Stockholm", () => redraws++);
        weather.SetForecast(Reading(), Noon);
        using var font = new VgaSurface(new Size(960, 496), 1);
        weather.Draw(font, new(8, 8, 944, 480));
        Point start = new(224, 120), moved = new(227, 140);
        weather.Probe(start);
        weather.Probe(moved);
        weather.Press(start, false, false);
        weather.Drag(moved, start, false);
        weather.Drag(start, moved, false);
        await weather.Release(start, false);
        weather.Press(start, false, false);
        Task first = weather.Release(start, false);
        weather.Press(start, false, true);
        await weather.Release(start, false);
        await first;
        Assert.True(weather.Local);
        Assert.Equal(0, redraws);
    }

    [Theory]
    [InlineData(1200, 608, 1)]
    [InlineData(816, 416, 1)]
    [InlineData(380, 660, 1)]
    [InlineData(720, 324, 2)]
    public void ChartPreservesTimeThroughFlatReadingsAndResize(int width, int height, int scale)
    {
        using var chart = new ForecastChart();
        using var font = new VgaSurface(new(width, height), scale);
        var reading = Reading();
        var area = new Rectangle(0, 0, width, height);
        chart.Draw(font, area, reading, 24, 24);
        Assert.Equal(0, chart.Index(-100));
        Assert.Equal(49, chart.Index(width / 2));
        Assert.Equal(98, chart.Index(width + 10));
        chart.Draw(font, area, reading, 98, 24);
        Assert.True(font.Pixels.Contains(VgaSurface.White));
    }

    [Fact]
    public void StationaryWindDoesNotAddAnyTrailsAndRadarDistinguishesDryFromMissing()
    {
        using var font = new VgaSurface(new Size(256, 256), 1);
        var rect = new Rectangle(Point.Empty, font.Size);
        var map = new WeatherMap(0, 0);
        map.Place(256, 256);
        map.Center(0, 0, true);
        var field = new WeatherField();
        var zero = new float[GfsGrid.Count];
        var grid = new GfsGrid(Noon, Noon.AddHours(-6), zero, zero, zero, zero);
        field.Draw(font, rect, map, WeatherLayer.Wind, grid, null, false);
        Assert.True(font.Pixels.SequenceEqual(map.BasePixels()));
        var station = new Station("Test", "", 0, 0, "UTC");
        var dry = new RadarFrame(station, 4, new byte[512 * 512]);
        field.Draw(font, rect, map, WeatherLayer.Radar, grid, dry, false);
        Assert.True(font.Pixels.SequenceEqual(map.BasePixels()));
        var missing = new RadarFrame(station, 4, Enumerable.Repeat(byte.MaxValue, 512 * 512).ToArray());
        field.Draw(font, rect, map, WeatherLayer.Radar, grid, missing, false);
        Assert.False(font.Pixels.SequenceEqual(map.BasePixels()));
    }

    [Theory]
    [InlineData(2, "Oslo")]
    [InlineData(1, " ")]
    [InlineData(1, "Town\nname")]
    public async Task WeatherWireAcceptsOnlyOnePlainLocation(int count, string place)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, true);
        writer.Write((byte)'W');
        writer.Write(count);
        writer.Write(Encoding.UTF8.GetByteCount(place));
        writer.Write(Encoding.UTF8.GetBytes(place));
        buffer.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => ViewPipe.ReadRequest(buffer, default));
    }
}
