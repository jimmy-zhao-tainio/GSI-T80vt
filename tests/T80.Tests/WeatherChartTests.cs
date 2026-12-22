using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherChartTests
{
    private static Forecast Reading() => new(new("Oslo", "NO", 59.9, 10.7, "Europe/Oslo"),
        Enumerable.Range(0, 99).Select(i => new Hour(DateTimeOffset.UnixEpoch.AddHours(i),
            -2, 3, 270, i switch { 24 => 10, 25 => 1, 26 => 2, _ => 0 },
            i switch { 3 => 1003, 4 => 997, _ => 1000 }, 3, 100)).ToArray());

    private static void Caption(VgaSurface font, int y, string value, bool right = false)
    {
        int width = value.Length * font.CellWidth;
        using var expected = new VgaSurface(new Size(width, font.CellHeight), font.Scale);
        expected.Clear();
        expected.Print(value, 0, 0, width, right ? VgaSurface.Dim : VgaSurface.White);
        int x = right ? font.Size.Width - width : 0;
        for (int j = 0; j < font.CellHeight; j++)
            Assert.True(font.Pixels.Slice((y + j) * font.Size.Width + x, width)
                .SequenceEqual(expected.Pixels.Slice(j * width, width)), value);
    }

    [Fact]
    public void ReplacingTheProgramMovesReadingsAndOverlaysWithoutChangingTime()
    {
        var weather = Reading();
        using var chart = new ForecastChart();
        using var font = new VgaSurface(new Size(640, 504), 1);
        var rect = new Rectangle(Point.Empty, font.Size);
        var stock = WeatherProgram.Default;
        chart.Draw(font, rect, weather, 24, 24);
        Caption(font, 40, "TEMP");
        Caption(font, 152, "PRECIP");
        int index = chart.Index(320);
        // The cloud envelope covers the full height at 100% cloud cover.
        int cloud = font.Pixels[(152 + 40) * rect.Width + 21];
        Assert.NotEqual(VgaSurface.Black, cloud);

        var rain = stock.Bands[1] with { TotalHours = 2 };
        var moved = stock with { Bands = [rain, stock.Bands[2], stock.Bands[3], stock.Bands[0]] };
        chart.Draw(font, rect, weather, 24, 24, moved);
        Caption(font, 40, "PRECIP   10 mm   CLOUD 100%");
        Caption(font, 40, "+2h 3 mm", right: true);
        Caption(font, 152, "WIND   W ");
        Assert.Equal(cloud, font.Pixels[(40 + 40) * rect.Width + 21]);
        Assert.Equal(index, chart.Index(320));

        chart.Draw(font, rect, weather, 97, 24, moved);
        Caption(font, 40, "        ", right: true);
    }

    [Fact]
    public void SignedBarsStraddleZeroAndMissingHistoryHasNoMarker()
    {
        var stock = WeatherProgram.Default;
        var tendency = stock.Bands[3] with
        {
            Label = "DMSLP", Unit = "hPa", Format = "0.0", Change = 3, Signed = true, Bars = true
        };
        var program = stock with { Bands = [tendency] };
        var weather = Reading();
        using var chart = new ForecastChart();
        // x = 8 + 4 * hour. All the first three hours lack a prior comparison.
        using var font = new VgaSurface(new Size(409, 225), 1);
        var rect = new Rectangle(Point.Empty, font.Size);
        chart.Draw(font, rect, weather, 0, 0, program);
        Caption(font, 40, "DMSLP   -- hPa");
        for (int y = 60; y <= 204; y++)
            Assert.False(font.Pixels.Slice(y * rect.Width, 18).Contains(VgaSurface.White));
        int Pixel(int x, int y) => font.Pixels[y * rect.Width + x];
        Assert.Equal(VgaSurface.White, Pixel(20, 90));
        Assert.Equal(VgaSurface.Black, Pixel(20, 160));
        Assert.Equal(VgaSurface.Black, Pixel(24, 90));
        Assert.Equal(VgaSurface.White, Pixel(24, 160));
        chart.Draw(font, rect, weather, 3, 0, program);
        Caption(font, 40, $"DMSLP   +{3.0:0.0} hPa");
    }

    [Fact]
    public void MissingDataHasNoRangeAndTheFillStopsAtGapsAfterRefresh()
    {
        var program = WeatherProgram.Default with
        {
            Bands = [new WeatherBand("humidity", "RH", "%", "0", Fill: true)]
        };
        var weather = Reading();
        using var chart = new ForecastChart();
        using var font = new VgaSurface(new Size(409, 225), 1);
        var rect = new Rectangle(Point.Empty, font.Size);
        chart.Draw(font, rect, weather, 0, 0, program);
        Caption(font, 40, "RH   -- %");
        Caption(font, 40, "       ", right: true);

        var refreshed = weather with
        {
            Extras = WeatherExtras.Humidity,
            Hours = weather.Hours.Select((h, i) => h with { Humidity = i switch
            {
                0 => 20, 9 or 10 or 11 => null, _ => 40
            } }).ToArray()
        };
        chart.Draw(font, rect, refreshed, 0, 0, program);
        Caption(font, 40, "RH   20 %");
        Caption(font, 40, "20 / 40", right: true);
        int FillAt(int hour) => font.Pixels[130 * rect.Width + 8 + hour * 4];
        Assert.NotEqual(VgaSurface.Black, FillAt(7));
        Assert.Equal(VgaSurface.Black, FillAt(10));
        Assert.NotEqual(VgaSurface.Black, FillAt(13));
    }

    [Fact]
    public void NarrowReadingsRetainTheNumberAndSixBandsShareOneCursor()
    {
        var stock = WeatherProgram.Default;
        var pressure = stock.Bands[3];
        var program = stock with { Bands = [pressure, .. stock.Bands, pressure] };
        var weather = Reading();
        using var chart = new ForecastChart();
        using var font = new VgaSurface(new Size(80, 440), 1);
        chart.Draw(font, new(Point.Empty, font.Size), weather, 24, 24, program);
        Caption(font, 40, $"{1000.0:0.0} hPa");
        Caption(font, 360, $"{1000.0:0.0} hPa");
    }
}
