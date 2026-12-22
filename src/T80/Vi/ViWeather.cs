using T80.Weather;

namespace T80.Vi;

internal sealed partial class Document
{
    // A source buffer can outlive its transcript entry. Do not retain the map
    // and its field cache, or silently redirect an edit to a newer station.
    private WeakReference<WeatherView>? weather;
    internal bool IsWeather => weather != null;
    internal WeatherView? WeatherTarget => weather?.TryGetTarget(out var view) == true ? view : null;

    internal void WeatherApplied()
    {
        // The block now owns this source. An explicit :w to a file gives
        // the buffer a separate on-disk revision that F5 must never advance.
        if (Path == null) saved = current;
    }

    internal static Document ForWeather(WeatherView view)
    {
        var doc = new Document { weather = new(view) };
        doc.current = doc.saved = new State(Rope.From(Normalize(view.Source)));
        return doc;
    }
}

internal sealed partial class ViDesk
{
    internal Func<WeatherView, bool>? FocusWeather { get; set; }
    internal bool EditingWeather(WeatherView view) => Doc.WeatherTarget == view;

    private Document WeatherBuffer(WeatherView view, string root)
    {
        image.Prepare();
        return buffers.FirstOrDefault(b => b.WeatherTarget == view) ?? Add(Document.ForWeather(view), root);
    }

    private void ApplyWeather(string source, string value)
    {
        try
        {
            var program = WeatherProgram.Parse(value);
            if (Doc.WeatherTarget is not { IsDisposed: false } target || FocusWeather?.Invoke(target) == false)
                throw new IOException("Weather block closed");
            target.Apply(program, source);
            Doc.WeatherApplied();
            Visible = false;
        }
        catch (IOException e) { Message = e.Message; }
    }
}
