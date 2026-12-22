using System.Net;
using System.Net.Http;
using System.Text.Json;
using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherSourceTests
{
    private sealed class Reply(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(respond(request.RequestUri!));
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

    private static HttpResponseMessage Data(int month, int day, int windCount = 99,
        double?[]? humidity = null, double?[]? dewPoint = null, double?[]? gusts = null)
    {
        var start = new DateTimeOffset(2026, month, day, 0, 0, 0, TimeSpan.Zero).AddDays(-1);
        static double[] All(double value) => Enumerable.Repeat(value, 99).ToArray();
        return Json(new
        {
            timezone = "Europe/Stockholm",
            hourly = new
            {
                time = Enumerable.Range(0, 99).Select(i => start.AddHours(i).ToUnixTimeSeconds()),
                temperature_2m = All(-3.5), wind_speed_10m = All(7.5).Take(windCount),
                wind_direction_10m = All(312), precipitation = All(0.7), pressure_msl = All(1004.9),
                weather_code = All(71), cloud_cover = All(91),
                relative_humidity_2m = humidity, dew_point_2m = dewPoint, wind_gusts_10m = gusts
            }
        });
    }

    [Fact]
    public async Task NamedTownUsesItsOwnZoneAndSkipsTheMissingLocalHour()
    {
        using var client = new HttpClient(new Reply(uri =>
        {
            if (uri.Host == "geocoding-api.open-meteo.com")
            {
                Assert.Contains("name=%C3%96rebro", uri.Query);
                Assert.Contains("countryCode=SE", uri.Query);
                return Json(new { results = new[] { new { name = "Orebro", country_code = "SE",
                    timezone = "Europe/Stockholm", latitude = 59.27, longitude = 15.21 } } });
            }
            Assert.Contains("latitude=59.27&longitude=15.21", uri.Query);
            Assert.Contains("weather_code,cloud_cover&wind_speed_unit=ms", uri.Query);
            Assert.Contains("timeformat=unixtime", uri.Query);
            return Data(3, 29);
        }));
        var wx = await WeatherSource.Fetch("Örebro, se", default, client);
        Assert.Equal(new Station("Orebro", "SE", 59.27, 15.21, "Europe/Stockholm"), wx.Station);
        Assert.Equal(WeatherExtras.None, wx.Extras);
        Assert.Equal(99, wx.Hours.Length);
        Assert.Equal(new Hour(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.FromHours(1)),
            -3.5, 7.5, 312, 0.7, 1004.9, 71, 91), wx.Hours[24]);
        Assert.Equal(3, wx.Hours[25].Time.Hour);
        Assert.Equal(TimeSpan.FromHours(2), wx.Hours[25].Time.Offset);
    }

    [Fact]
    public async Task ExtraSeriesFollowThePanelAndPreserveGapsAndZeroReadings()
    {
        var humidity = Enumerable.Repeat<double?>(84, 99).ToArray();
        var dewPoint = Enumerable.Repeat<double?>(-6.25, 99).ToArray();
        var gusts = Enumerable.Repeat<double?>(12.75, 99).ToArray();
        humidity[23] = dewPoint[23] = gusts[23] = null;
        humidity[25] = dewPoint[25] = gusts[25] = 0;
        using var client = new HttpClient(new Reply(uri =>
        {
            Assert.Contains("cloud_cover,relative_humidity_2m,dew_point_2m,wind_gusts_10m&wind_speed_unit=ms", uri.Query);
            return Data(3, 29, humidity: humidity, dewPoint: dewPoint, gusts: gusts);
        }));
        const WeatherExtras all = WeatherExtras.Humidity | WeatherExtras.DewPoint | WeatherExtras.Gusts;
        var wx = await WeatherSource.Fetch("59.3,18", default, client, all);
        Assert.Equal(all, wx.Extras);
        Assert.Null(wx.Hours[23].Humidity);
        Assert.Null(wx.Hours[23].DewPoint);
        Assert.Null(wx.Hours[23].Gusts);
        Assert.Equal(84d, wx.Hours[24].Humidity);
        Assert.Equal(-6.25, wx.Hours[24].DewPoint);
        Assert.Equal(12.75, wx.Hours[24].Gusts);
        Assert.Equal(0d, wx.Hours[25].Humidity);
        Assert.Equal(0d, wx.Hours[25].DewPoint);
        Assert.Equal(0d, wx.Hours[25].Gusts);

        using var single = new HttpClient(new Reply(uri =>
        {
            Assert.Contains("cloud_cover,dew_point_2m&wind_speed_unit=ms", uri.Query);
            return Data(3, 29, humidity: humidity, dewPoint: dewPoint);
        }));
        var dew = await WeatherSource.Fetch(wx.Station, default, single, WeatherExtras.DewPoint);
        Assert.Equal(WeatherExtras.DewPoint, dew.Extras);
        Assert.Equal(-6.25, dew.Hours[24].DewPoint);
        Assert.Null(dew.Hours[24].Humidity);
    }

    [Fact]
    public async Task InvalidOrIncompleteExtraSeriesAreRejected()
    {
        using var client = new HttpClient(new Reply(_ => Data(3, 29,
            humidity: Enumerable.Repeat<double?>(101, 99).ToArray(), dewPoint: [1, 2],
            gusts: Enumerable.Repeat<double?>(-1, 99).ToArray())));
        foreach (var extra in new[] { WeatherExtras.Humidity, WeatherExtras.DewPoint, WeatherExtras.Gusts })
            await Assert.ThrowsAsync<IOException>(() => WeatherSource.Fetch("59.3,18", default, client, extra));
    }

    [Fact]
    public async Task CoordinatesSkipGeocodingAndKeepTheRepeatedLocalHour()
    {
        using var client = new HttpClient(new Reply(uri =>
        {
            Assert.Equal("api.open-meteo.com", uri.Host);
            Assert.Contains("timezone=auto", uri.Query);
            return Data(10, 25);
        }));
        var wx = await WeatherSource.Fetch("59.3, 18", default, client);
        Assert.Equal("Europe/Stockholm", wx.Station.TimeZone);
        Assert.Equal((2, 2), (wx.Hours[24].Time.Hour, wx.Hours[25].Time.Hour));
        Assert.Equal(TimeSpan.FromHours(1), wx.Hours[25].Time - wx.Hours[24].Time);
    }

    [Fact]
    public async Task InvalidCoordinatesAndCancellationStayLocal()
    {
        using var client = new HttpClient(new Reply(_ => throw new Exception("Unexpected network request")));
        foreach (string input in new[] { "90.1, 1", "1, -181", "NaN, 20", " ,FR", "1,2,3" })
            await Assert.ThrowsAsync<IOException>(() => WeatherSource.Fetch(input, default, client));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WeatherSource.Fetch("Paris", new CancellationToken(true), client));
    }

    [Fact]
    public async Task MissingDataNeverGivesAnInventedForecast()
    {
        using var absent = new HttpClient(new Reply(_ => Json(new { })));
        var missing = await Assert.ThrowsAsync<IOException>(() => WeatherSource.Fetch("No such town", default, absent));
        Assert.Contains("Town not found", missing.Message);
        using var partial = new HttpClient(new Reply(_ => Data(1, 1, windCount: 96)));
        await Assert.ThrowsAsync<IOException>(() => WeatherSource.Fetch("10,50", default, partial));
        using var limited = new HttpClient(new Reply(_ => new(HttpStatusCode.TooManyRequests)));
        var failure = await Assert.ThrowsAsync<IOException>(() => WeatherSource.Fetch("10,50", default, limited));
        Assert.Contains("limit", failure.Message);
    }
}
