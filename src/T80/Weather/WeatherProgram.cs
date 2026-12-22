using System.Text.Json;
using System.Text.Json.Serialization;

namespace T80.Weather;

// Both the stock Lisp program and a live Vi evaluation use this contract.
// The renderer samples the program once per forecast, never per wind frame.
internal sealed record WeatherProgram(WeatherLayer[] Layers, Dictionary<string, string> Keys, WeatherBand[] Bands)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<WeatherLayer>(allowIntegerValues: false) }
    };

    internal static WeatherProgram Default { get; } = Parse(Resource("weather.plan"));
    internal static string Source { get; } = Resource("weather.lisp");

    private static string Resource(string name)
    {
        using var stream = typeof(WeatherProgram).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    internal WeatherExtras Extras => Bands.Aggregate(WeatherExtras.None, (fields, band) =>
        fields | (band.Source switch
        {
            "humidity" => WeatherExtras.Humidity,
            "dew-point" => WeatherExtras.DewPoint,
            "gusts" => WeatherExtras.Gusts,
            _ => WeatherExtras.None
        }));

    internal static WeatherProgram Parse(string json)
    {
        WeatherProgram? program;
        try { program = JsonSerializer.Deserialize<WeatherProgram>(json, Options); }
        catch (JsonException) { throw new IOException("Expected a WX:WEATHER program"); }
        if (program?.Layers is not { Length: >= 1 and <= 4 } layers ||
            layers.Any(l => !Enum.IsDefined(l)) || layers.Distinct().Count() != layers.Length)
            throw new IOException("Expected distinct weather layers");
        if (program.Bands is not { Length: >= 1 and <= 6 } || program.Bands.Any(b => b == null || !b.Valid))
            throw new IOException("Invalid forecast band");
        if (program.Keys == null) throw new IOException("Expected weather keys");
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, action) in program.Keys)
        {
            if (!ValidKey(key) || !keys.TryAdd(key, action) ||
                action is not ("local" or "globe" or "previous-hour" or "next-hour" or
                    "previous-day" or "next-day" or "now" or "end" or "pause" or
                    "refresh" or "zoom-in" or "zoom-out"))
                throw new IOException($"Invalid weather binding {key}");
        }
        return program with { Keys = keys };
    }

    private static bool ValidKey(string key) => key.ToUpperInvariant() is
        "LEFT" or "RIGHT" or "PAGEUP" or "PAGEDOWN" or "HOME" or "END" or "SPACE" or "0" or "+" or "-" or
        "F1" or "F2" or "F3" or "F4" or "F5" or "F7" or "F8" or "F9" or "F10" or "F11" or "F12" ||
        key.Length == 1 && char.IsAsciiLetter(key[0]) && char.ToUpperInvariant(key[0]) != 'Q';
}

internal sealed record WeatherBand(string Source, string Label, string Unit, string Format,
    bool Fill = false, bool Bars = false, bool Cloud = false, bool Arrows = false, bool Zero = false,
    bool Signed = false, int TotalHours = 0, int Change = 0, int Average = 0)
{
    internal bool Valid =>
        Source is "temperature" or "precipitation" or "wind-speed" or "pressure" or "cloud" or
            "wind-direction" or "humidity" or "dew-point" or "gusts" &&
        Label is { Length: > 0 and <= 32 } && Unit is { Length: <= 16 } &&
        Label.All(ch => ch is >= ' ' and <= '~') && Unit.All(ch => ch is >= ' ' and <= '~') &&
        Format is "0" or "0.0" or "0.##" or "0.00" &&
        Change is >= 0 and <= 96 && Average is >= 0 and <= 96 && TotalHours is >= 0 and <= 96 &&
        (Change == 0 || Average == 0) && (Change + Average == 0 || Source != "wind-direction") &&
        (TotalHours == 0 || (Source == "precipitation" && Change + Average == 0)) &&
        (!Arrows || Source is "wind-speed" or "gusts");

    internal double?[] Read(Forecast forecast)
    {
        double? Sample(Hour h) => Source switch
        {
            "temperature" => h.Temperature,
            "precipitation" => h.Precipitation,
            "wind-speed" => h.Wind,
            "wind-direction" => h.Direction,
            "pressure" => h.Pressure,
            "cloud" => h.Cloud,
            "humidity" => h.Humidity,
            "dew-point" => h.DewPoint,
            "gusts" => h.Gusts,
            _ => throw new InvalidDataException("Unknown forecast measurement")
        };

        // Consecutive samples span one elapsed hour, even at a clock change.
        // Work backwards so every calculation still reads the original series.
        var values = forecast.Hours.Select(Sample).ToArray();
        if (Change > 0)
        {
            for (int i = values.Length - 1; i >= 0; i--)
                values[i] = i < Change ? null : values[i] - values[i - Change];
        }
        else if (Average > 1)
        {
            for (int i = values.Length - 1; i >= 0; i--)
            {
                double? sum = 0;
                for (int j = 0; j < Average && j <= i; j++) sum += values[i - j];
                values[i] = i + 1 < Average ? null : sum / Average;
            }
        }
        return values;
    }
}
