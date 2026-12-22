using T80.Layout;
using T80.Lisp;
using T80.Screen;
using T80.Vi;
using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherProgramTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static Forecast Reading() => new(new("Stockholm", "SE", 59.33, 18.07, "Europe/Stockholm"),
        Enumerable.Range(-24, 99).Select(t => new Hour(Noon.AddHours(t), -2, 0, 0, 0, 1000 + t * 2, 0, 0,
            Humidity: t == 0 ? null : 64 + t)).ToArray(), WeatherExtras.Humidity);

    private static async Task Run(ViDesk vi, string source)
    {
        var doc = vi.Panes.Current.Document;
        doc.Replace(0, doc.Text.Length, source, 0, 0);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task BuiltInProgramAgreesWithLiveCommonLisp()
    {
        using var image = new LispSession();
        var result = await image.Ask(new Request("weather", WeatherProgram.Source));
        Assert.Null(result.Error);
        var live = WeatherProgram.Parse(result.Value);
        var stock = WeatherProgram.Default;
        Assert.Equal(stock.Layers, live.Layers);
        Assert.Equal(stock.Keys.OrderBy(p => p.Key), live.Keys.OrderBy(p => p.Key));
        Assert.Equal(stock.Bands, live.Bands);
        Assert.Equal(WeatherExtras.None, live.Extras);
        Assert.Equal(["temperature", "precipitation", "wind-speed", "pressure"], live.Bands.Select(b => b.Source));
        Assert.Equal("refresh", live.Keys["f5"]);
        Assert.False(live.Keys.ContainsKey("F6"));
    }

    [Fact]
    public async Task F5ReprogramsOnlyTheOriginalBlockAndKeepsItsCursorAndMap()
    {
        using var image = new LispSession();
        using var transcript = new Transcript(new TerminalScreen(120, 35));
        using var vi = new ViDesk(image, () => { }) { FocusWeather = transcript.FocusWeather };
        var first = new WeatherView("Stockholm", () => { });
        var reading = Reading();
        first.SetForecast(reading, Noon);
        transcript.InsertWeather(first);
        first.Key(Keys.L);
        first.Key(Keys.Oemplus);
        first.Key(Keys.Right);
        var zoom = first.Magnification;
        Assert.True(zoom > 28);
        Assert.Equal(Noon.AddHours(1), first.Selected!.Time);
        vi.Open(weather: first);
        var doc = vi.Panes.Current.Document;
        Assert.False(doc.Dirty);
        Assert.Equal(first.Source, doc.Text.ToString());

        var second = new WeatherView("Oslo", () => { });
        transcript.InsertWeather(second);
        vi.Open(weather: second);
        Assert.NotSame(doc, vi.Panes.Current.Document);
        vi.Open(weather: first);
        Assert.Same(doc, vi.Panes.Current.Document);
        var source = "(let ((n (+ 1 2)))\n" + first.Source
            .Replace("trace :pressure", "trace (wx:change :pressure n)")
            .Replace("\"Left\"", "\"K\"")
            .Replace(":wind :temperature", ":temperature :wind") + ")";
        await Run(vi, source);
        Assert.False(vi.Visible, vi.Message);
        Assert.False(vi.Dirty);
        Assert.Same(first, transcript.Focus!.Weather);
        Assert.Same(WeatherProgram.Default, second.Program);
        Assert.Equal(source, first.Source);
        Assert.Same(reading.Hours[25], first.Selected);
        Assert.Equal(zoom, first.Magnification);
        Assert.Equal(WeatherLayer.Wind, first.Layer);
        Assert.Equal(WeatherLayer.Temperature, first.Program.Layers[0]);
        Assert.Equal(6d, first.Program.Bands[3].Read(reading)[25]);
        first.Key(Keys.Left);
        Assert.Equal(Noon.AddHours(1), first.Selected!.Time);
        first.Key(Keys.K);
        Assert.Equal(Noon, first.Selected.Time);

        vi.Open(weather: first);
        Assert.Same(doc, vi.Panes.Current.Document);
        var installed = first.Program;
        await Run(vi, source.Replace(":pressure n", ":wind-direction n"));
        Assert.True(vi.Visible);
        Assert.True(doc.Dirty);
        Assert.Contains("circular", vi.Message);
        Assert.Same(installed, first.Program);
        Assert.Equal(source, first.Source);
        await Run(vi, "123");
        Assert.Contains("WX:WEATHER", vi.Message);
        Assert.Same(installed, first.Program);
        first.Dispose();
        await Run(vi, WeatherProgram.Source);
        Assert.Equal("Weather block closed", vi.Message);
        Assert.True(vi.Visible);
        Assert.Same(WeatherProgram.Default, second.Program);
    }

    [Fact]
    public void AdditionalChannelsJoinTheExistingForecastByInstant()
    {
        var original = Reading();
        var later = new Forecast(original.Station, original.Hours.Skip(1).Select((h, i) => h with
        {
            Time = h.Time.ToOffset(TimeSpan.FromHours(-5)),
            Pressure = 999, Humidity = 100, Gusts = i + 1
        }).ToArray(), WeatherExtras.Humidity | WeatherExtras.Gusts);
        var combined = original.WithFields(later);
        Assert.Equal(later.Extras, combined.Extras);
        Assert.Equal(original.Hours[0], combined.Hours[0]);
        Assert.Equal(original.Hours[24] with { Gusts = 24 }, combined.Hours[24]);
        Assert.Equal(original.Hours[^1].Time.Offset, combined.Hours[^1].Time.Offset);
    }

    [Fact]
    public void MissingValuesAndIncompleteIntervalsStayMissing()
    {
        var data = Reading();
        var band = new WeatherBand("humidity", "RH", "%", "0", Average: 3);
        var means = band.Read(data);
        Assert.Null(means[1]);
        Assert.Equal(62d, means[23]);
        Assert.Null(means[24]);
        Assert.Null(means[26]);
        Assert.Equal(66d, means[27]);
        var delta = (band with { Average = 0, Change = 3 }).Read(data);
        Assert.Null(delta[2]);
        Assert.Null(delta[24]);
        Assert.Null(delta[27]);
        Assert.Equal(3d, delta[28]);
        var program = WeatherProgram.Default with
        {
            Bands = [band, band with { Source = "dew-point" }, band with { Source = "gusts" }]
        };
        Assert.Equal(WeatherExtras.Humidity | WeatherExtras.DewPoint | WeatherExtras.Gusts, program.Extras);
    }
}
