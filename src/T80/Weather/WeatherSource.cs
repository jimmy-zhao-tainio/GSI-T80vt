using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace T80.Weather;

internal sealed record Station(string Name, string Country, double Latitude, double Longitude, string TimeZone);

// Model data throughout. Wind is m/s from Direction degrees at 10 m. Rain and
// snow contribute to the water equivalent (mm) in the hour ending at Time.
internal sealed record Hour(DateTimeOffset Time, double Temperature, double Wind, double Direction,
    double Precipitation, double Pressure, int Code, double Cloud);
internal sealed record Forecast(Station Station, Hour[] Hours);

internal static class WeatherSource
{
    // Include the current hour and two guard samples for partial-hour offsets.
    private const int Past = 24, Future = 75;
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 512 * 1024
    };

    internal static Task<Forecast> Fetch(string place, CancellationToken token) => Fetch(place, token, Client);
    internal static Task<Forecast> Fetch(Station station, CancellationToken token) => Fetch(station, token, Client);

    internal static async Task<Forecast> Fetch(string place, CancellationToken token, HttpClient client)
    {
        token.ThrowIfCancellationRequested();
        string[] fields = place.Split(',', StringSplitOptions.TrimEntries);
        if (place.Length > 160 || place.Any(char.IsControl) || fields.Length > 2 || fields[0].Length == 0)
            throw new IOException("Invalid location");
        Station station;
        if (fields.Length == 2 && double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
            && double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
        {
            station = new(FormattableString.Invariant($"{lat:0.####}, {lon:0.####}"), "", lat, lon, "");
        }
        else
        {
            string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(fields[0]);
            if (fields.Length == 2)
            {
                if (fields[1].Length != 2 || !fields[1].All(char.IsAsciiLetter))
                    throw new IOException("Expected a two-letter country code or latitude, longitude");
                url += "&countryCode=" + fields[1].ToUpperInvariant();
            }
            station = await Read(client, url, token, Location).ConfigureAwait(false);
        }
        return await Fetch(station, token, client).ConfigureAwait(false);
    }

    private static Station Location(JsonElement data)
    {
        if (!data.TryGetProperty("results", out var matches) || matches.GetArrayLength() == 0)
            throw new IOException("Town not found");
        var first = matches[0];
        return new(first.GetProperty("name").GetString() ?? throw new IOException("Missing town name"),
            first.TryGetProperty("country_code", out var code) ? code.GetString() ?? "" : "",
            first.GetProperty("latitude").GetDouble(), first.GetProperty("longitude").GetDouble(),
            first.TryGetProperty("timezone", out var zone) ? zone.GetString() ?? "" : "");
    }

    private static Task<Forecast> Fetch(Station station, CancellationToken token, HttpClient client)
    {
        if (!(station.Latitude is >= -90 and <= 90 && station.Longitude is >= -180 and <= 180))
            throw new IOException("Coordinates out of range");
        string url = "https://api.open-meteo.com/v1/forecast?" +
            FormattableString.Invariant($"latitude={station.Latitude:0.######}&longitude={station.Longitude:0.######}") +
            "&hourly=temperature_2m,wind_speed_10m,wind_direction_10m,precipitation,pressure_msl,weather_code,cloud_cover" +
            $"&wind_speed_unit=ms&timeformat=unixtime&timezone=auto&past_hours={Past}&forecast_hours={Future}";
        return Read(client, url, token, data => Decode(station, data));
    }

    private static Forecast Decode(Station station, JsonElement data)
    {
        // The API's utc_offset_seconds is fixed at request time. Convert each
        // instant separately so repeated and skipped local hours survive DST.
        string id = station.TimeZone.Length != 0 ? station.TimeZone : data.GetProperty("timezone").GetString() ?? "";
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) throw new IOException("Unknown forecast time zone");
        var values = data.GetProperty("hourly");
        JsonElement Series(string name)
        {
            var array = values.GetProperty(name);
            if (array.GetArrayLength() != Past + Future) throw new IOException("Incomplete hourly forecast");
            return array;
        }
        var time = Series("time");
        var temperature = Series("temperature_2m");
        var wind = Series("wind_speed_10m");
        var direction = Series("wind_direction_10m");
        var precipitation = Series("precipitation");
        var pressure = Series("pressure_msl");
        var code = Series("weather_code");
        var cloud = Series("cloud_cover");
        var hours = new Hour[time.GetArrayLength()];
        for (int i = 0; i < hours.Length; i++)
        {
            var utc = DateTimeOffset.FromUnixTimeSeconds(time[i].GetInt64());
            if (i > 0 && utc - hours[i - 1].Time != TimeSpan.FromHours(1)) throw new IOException("Non-hourly forecast");
            hours[i] = new(TimeZoneInfo.ConvertTime(utc, zone), temperature[i].GetDouble(), wind[i].GetDouble(),
                direction[i].GetDouble(), precipitation[i].GetDouble(), pressure[i].GetDouble(), code[i].GetInt32(), cloud[i].GetDouble());
            var h = hours[i];
            if (!double.IsFinite(h.Temperature) || !double.IsFinite(h.Wind) || !double.IsFinite(h.Precipitation) ||
                !double.IsFinite(h.Pressure) || h.Wind < 0 || h.Precipitation < 0 || h.Pressure <= 0 ||
                h.Direction is < 0 or > 360 || h.Cloud is < 0 or > 100 || h.Code is < 0 or > 99)
                throw new IOException("Invalid hourly reading");
        }
        return new(station with { TimeZone = id }, hours);
    }

    private static async Task<T> Read<T>(HttpClient client, string url, CancellationToken token, Func<JsonElement, T> decode)
    {
        try
        {
            var bytes = await client.GetByteArrayAsync(url, token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(bytes);
            return decode(json.RootElement);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new IOException("Weather request timed out", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new IOException(ex.StatusCode == HttpStatusCode.TooManyRequests
                ? "Open-Meteo request limit reached" : "Open-Meteo unavailable", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentOutOfRangeException)
        {
            throw new IOException("Invalid Open-Meteo response", ex);
        }
    }
}
