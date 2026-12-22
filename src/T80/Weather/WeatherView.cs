using static T80.VgaSurface;

namespace T80.Weather;

internal enum WeatherLayer { Wind, Temperature, Pressure, Radar }

// The station forecast and the world map have independent clocks. Expose
// the actual valid time of each source, including while loading a new frame.
internal sealed class WeatherView(string place, Action redraw) : LiveView("weather", WeatherProgram.Source)
{
    private readonly WeatherMap map = new(0, 0);
    private readonly WeatherField field = new();
    private readonly ForecastChart chart = new();
    private Rectangle globe, graphs;
    private Forecast? forecast;
    private WeatherRadar? radar;
    private DateTimeOffset[] frames = [];
    private int frame, now, index;
    internal WeatherProgram Program { get; private set; } = WeatherProgram.Default;
    internal override void ApplySource(string source, string value) => Apply(WeatherProgram.Parse(value), source);
    internal override bool IsDisposed => disposed;
    private WeatherLayer layer = WeatherProgram.Default.Layers[0];
    private bool disposed, paused, scrub, focused = true;
    private Point? probe, pick;
    private int click;
    private int playback;
    private bool playing;
    private void StopPlayback() { playing = false; playback++; }
    private CancellationTokenSource? stationRequest, layerRequest;
    private string? stationError, layerError;
    private GfsGrid? wind;
    private RadarFrame? echo;
    private readonly Dictionary<DateTimeOffset, GfsGrid> cache = new();
    internal override bool Animating => focused && (!paused || field.Transitioning) && layer == WeatherLayer.Wind && wind != null;
    internal WeatherLayer Layer => layer;
    internal Hour? Selected => forecast?.Hours[index];
    internal bool Local => map.Local;
    internal double Magnification => map.Magnification;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal void Apply(WeatherProgram next, string source)
    {
        if (disposed) throw new IOException("Weather block closed");
        Program = next;
        Source = source;
        if (!next.Layers.Contains(layer))
        {
            if (forecast != null) SetLayer(next.Layers[0]);
            else layer = next.Layers[0];
        }
        // Reusing the loaded samples keeps local edits entirely offline.
        if (forecast != null && !forecast.Extras.HasFlag(next.Extras) && stationRequest == null)
            _ = Load(forecast.Station, extend: true);
        redraw();
    }

    internal async Task Load(Station? point = null, bool refresh = false, bool extend = false)
    {
        if (disposed) return;
        if (!extend) StopPlayback();
        stationRequest?.Cancel();
        using var request = new CancellationTokenSource();
        stationRequest = request;
        stationError = null;
        try
        {
            var fields = Program.Extras;
            if (extend && forecast != null) fields |= forecast.Extras;
            var reading = point == null
                ? await WeatherSource.Fetch(place, request.Token, fields)
                : await WeatherSource.Fetch(point, request.Token, fields);
            // An edit during a station request can add more fields. Each
            // pass adds at least one, even if the program changes again.
            while (!reading.Extras.HasFlag(Program.Extras))
            {
                request.Token.ThrowIfCancellationRequested();
                fields |= Program.Extras;
                reading = await WeatherSource.Fetch(reading.Station, request.Token, fields);
            }
            if (request.IsCancellationRequested) return;
            if (extend && forecast != null)
            {
                forecast = forecast.WithFields(reading);
                return;
            }
            SetForecast(reading, DateTimeOffset.UtcNow, point != null);
            if (refresh) cache.Clear();
            UpdateMap(false);
        }
        catch (IOException e) { if (!request.IsCancellationRequested) stationError = e.Message; }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (stationRequest == request) stationRequest = null;
            if (!disposed) redraw();
        }
    }

    internal void SetForecast(Forecast reading, DateTimeOffset clock, bool preserveMap = false)
    {
        // Compare instants, even when the new station uses a different time zone.
        var instant = preserveMap && index != now ? Selected?.Time : null;
        forecast = reading;
        now = Math.Max(0, Array.FindLastIndex(reading.Hours, h => h.Time <= clock));
        index = instant is { } time
            ? Math.Max(0, Array.FindLastIndex(reading.Hours, h => h.Time <= time))
            : now;
        radar = new WeatherRadar(reading.Station);
        frames = [];
        frame = -1;
        echo = null;
        if (!preserveMap) Center(false);
    }

    private void Center(bool local)
    {
        if (forecast?.Station is { } s) map.Center(s.Latitude, s.Longitude, local);
    }

    private void UpdateMap(bool debounce = true)
    {
        layerRequest?.Cancel();
        layerError = null;
        Pending = RequestMap(debounce);
    }

    private async Task RequestMap(bool debounce)
    {
        if (forecast == null || disposed) return;
        using var request = new CancellationTokenSource();
        layerRequest = request;
        try
        {
            if (layer == WeatherLayer.Radar)
            {
                echo = null;
                if (debounce) await Task.Delay(170, request.Token);
                if (frames.Length == 0)
                {
                    var times = await radar!.Times(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    frames = times;
                    frame = frames.Length - 1;
                    if (frame < 0) throw new IOException("No radar frames");
                }
                var result = await radar!.Fetch(frames[frame], request.Token);
                request.Token.ThrowIfCancellationRequested();
                echo = result;
                // Keep the hourly chart cursor at the hour enclosing this composite.
                index = Math.Max(0, Array.FindLastIndex(forecast.Hours, h => h.Time <= frames[frame]));
            }
            else
            {
                var valid = GfsGrid.Nearest(forecast.Hours[index].Time);
                if (cache.TryGetValue(valid, out var saved))
                {
                    wind = saved;
                    return;
                }
                if (debounce) await Task.Delay(370, request.Token);
                var result = await GfsGrid.Fetch(valid, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (cache.Count == 6) cache.Remove(cache.Keys.First());
                wind = cache[valid] = result;
            }
        }
        catch (IOException e) { if (!request.IsCancellationRequested) layerError = e.Message; }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (layerRequest == request) layerRequest = null;
            if (!disposed && !request.IsCancellationRequested) redraw();
        }
    }

    private void SetLayer(WeatherLayer value)
    {
        if (forecast == null) return;
        StopPlayback();
        if (value == WeatherLayer.Radar && layer != value)
        {
            Center(true);
            index = now;
            frame = frames.Length - 1;
        }
        layer = value;
        UpdateMap(false);
    }

    private void Select(int selected)
    {
        if (forecast == null) return;
        int previous = index;
        index = Math.Clamp(selected, 0, forecast.Hours.Length - 1);
        if (layer == WeatherLayer.Radar)
        {
            foreach (var available in Program.Layers)
                if (available != WeatherLayer.Radar) { SetLayer(available); break; }
        }
        else if (GfsGrid.Nearest(forecast.Hours[index].Time) != GfsGrid.Nearest(forecast.Hours[previous].Time))
            UpdateMap();
    }

    private async Task PlayRadar()
    {
        if (playing) { StopPlayback(); return; }
        if (frames.Length < 2) return;
        int run = ++playback;
        playing = true;
        while (run == playback && !disposed)
        {
            await Pending;
            if (run != playback || disposed) return;
            if (layerError != null) { StopPlayback(); return; }
            await Task.Delay(frame == frames.Length - 1 ? 1100 : 430);
            if (run != playback || disposed) return;
            frame = (frame + 1) % frames.Length;
            UpdateMap(false);
        }
    }

    private void Step(int offset)
    {
        StopPlayback();
        if (layer != WeatherLayer.Radar) { Select(index + offset); return; }
        if (frames.Length == 0) return;
        frame = Math.Clamp(frame + offset, 0, frames.Length - 1);
        UpdateMap();
    }

    internal override void SetFocus(bool active)
    {
        focused = active;
        if (active) return;
        StopPlayback();
        click++;
        pick = probe = null;
        cache.Clear();
        if (wind != null) cache[wind.Valid] = wind;
    }

    internal override void Key(Keys key)
    {
        if (key is >= Keys.D1 and <= Keys.D4)
        {
            int slot = key - Keys.D1;
            if (slot < Program.Layers.Length) SetLayer(Program.Layers[slot]);
            return;
        }
        string name = key switch
        {
            Keys.PageUp => "PageUp",
            Keys.PageDown => "PageDown",
            Keys.D0 => "0",
            Keys.Add or Keys.Oemplus => "+",
            Keys.Subtract or Keys.OemMinus => "-",
            _ => key.ToString()
        };
        switch (Program.Keys.GetValueOrDefault(name))
        {
            case "pause" when layer == WeatherLayer.Radar: _ = PlayRadar(); break;
            case "pause" when layer == WeatherLayer.Wind: paused = !paused; break;
            case "local": Center(true); break;
            case "globe": Center(false); break;
            case "refresh": click++; _ = Load(forecast?.Station, refresh: true); break;
            case "previous-hour": Step(-1); break;
            case "next-hour": Step(1); break;
            case "previous-day": Step(-24); break;
            case "next-day": Step(24); break;
            case "now": Select(now); break;
            case "end": Step(1000); break;
            case "zoom-in": map.Zoom(1, Centre); break;
            case "zoom-out": map.Zoom(-1, Centre); break;
        }
    }

    private PointF Centre => new(globe.Width * .5f, globe.Height * .5f);
    private PointF Relative(Point point) => new(point.X - globe.X, point.Y - globe.Y);

    internal bool Press(Point point, bool right, bool twice)
    {
        click++;
        pick = !twice && globe.Contains(point) ? point : null;
        scrub = graphs.Contains(point);
        if (scrub && !right) Select(chart.Index(point.X - graphs.X));
        if (twice && !right && globe.Contains(point))
        {
            if (map.Local) Center(false);
            else Center(true);
        }
        return globe.Contains(point);
    }

    internal void Drag(Point point, Point last, bool right)
    {
        if (pick is { } down)
        {
            if (Near(down, point)) return;
            pick = null;
            last = down;
        }
        if (right) return;
        if (scrub) Select(chart.Index(point.X - graphs.X));
        else map.Drag(point.X - last.X, point.Y - last.Y);
    }

    internal void Wheel(Point point, double steps)
    {
        click++;
        pick = null;
        if (globe.Contains(point)) map.Zoom(steps, Relative(point));
        else if (graphs.Contains(point)) Step(-Math.Sign(steps));
    }

    private static bool Near(Point a, Point b) => Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2;

    internal async Task Release(Point point, bool right)
    {
        var origin = pick;
        pick = null;
        if (origin is not Point down || !Near(down, point) || !globe.Contains(down)) return;
        var local = Relative(down);
        if (!map.TryPlace(local, out var station))
        {
            if (!map.Locate(local, out double lat, out double lon)) return;
            station = new(FormattableString.Invariant($"{lat:F2}, {lon:F2}"), "", lat, lon, "");
        }

        // Let a double-click change projection without sending its first click
        // to the forecast service. A drag never reaches this point.
        int ticket = click;
        if (!right) await Task.Delay(SystemInformation.DoubleClickTime);
        if (disposed || !focused || ticket != click) return;
        var load = Load(station);
        redraw();
        await load;
    }

    internal bool Probe(Point? at)
    {
        var next = at is Point p && globe.Contains(p) ? at : null;
        if (next == probe) return false;
        probe = next;
        return true;
    }

    private string Readout()
    {
        if (probe is not Point p || !globe.Contains(p)) return "";
        var local = Relative(p);
        double lat, lon;
        if (map.TryPlace(local, out var town)) (lat, lon) = (town.Latitude, town.Longitude);
        else if (!map.Locate(local, out lat, out lon)) return "";
        string position = $"   {Math.Abs(lat):0.00}{(lat < 0 ? 'S' : 'N')} {Math.Abs(lon):0.00}{(lon < 0 ? 'W' : 'E')}";
        if (layer == WeatherLayer.Radar)
        {
            if (echo == null) return position;
            float intensity = echo.Sample(lat, lon);
            return position + (intensity < 0 ? "   NO COVERAGE" : intensity == 0 ? "   NO ECHO" : $"   ECHO {intensity:P0}");
        }
        if (wind == null) return position;
        wind.Sample(lat, lon, out float u, out float v, out float temp, out float pressure);
        double speed = Math.Sqrt(u*u + v*v);
        int from = ((int)Math.Round(Math.Atan2(-u, -v) * 180 / Math.PI) + 360) % 360;
        return position + $"   {temp:0.0} C   {from:000} {speed:0.0} m/s   {pressure:0.0} hPa";
    }

    internal override void Draw(VgaSurface font, Rectangle area)
    {
        int w = font.CellWidth, h = font.CellHeight;
        if (area.Width < 8 * w || area.Height < h) return;
        font.Fill(area, Black);
        if (forecast == null)
        {
            font.Print(stationError ?? $"{place}   ...", area.X, area.Y, area.Width, White);
            return;
        }
        var s = forecast.Station;
        var hour = forecast.Hours[index];
        int footer = area.Bottom - h;
        int height = area.Height - h;
        bool stacked = area.Width < 66 * w && height > area.Width;
        int width = Math.Min((area.Width / w + 1) / 2 * w, Math.Max(height + 4 * w, area.Width * 4 / 10));
        if (area.Width < 46 * w && !stacked) width = 0;
        globe = new(area.X, area.Y, stacked ? area.Width : width, stacked ? height * 2 / 5 : height);
        graphs = stacked ? Rectangle.FromLTRB(area.X, globe.Bottom, area.Right, footer) :
            Rectangle.FromLTRB(width == 0 ? area.X : globe.Right + w, area.Y, area.Right, footer);
        if (globe.Width > 0 && globe.Height >= h)
        {
            map.Place(globe.Width, globe.Height);
            field.Draw(font, globe, map, layer, wind, echo, paused || !focused);
            map.DrawPlaces(font, globe, s.Latitude, s.Longitude, s.Name);
            if (map.Project(s.Latitude, s.Longitude, out var p))
            {
                int x = globe.Left + (int)Math.Round(p.X), y = globe.Top + (int)Math.Round(p.Y);
                using var g = font.DrawingContext();
                g.SetClip(globe);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int r = 5 * font.Scale;
                using var halo = new Pen(Color.Black, 3 * font.Scale);
                using var ring = new Pen(Color.White, font.Scale);
                g.DrawEllipse(halo, x - r, y - r, 2 * r, 2 * r);
                g.DrawEllipse(ring, x - r, y - r, 2 * r, 2 * r);
                g.FillEllipse(Brushes.White, x - font.Scale, y - font.Scale, font.Scale * 2, font.Scale * 2);
            }
        }
        if (graphs.Height >= h && graphs.Width >= 10 * w)
            chart.Draw(font, graphs, forecast, index, now, Program);
        string reading = layer switch
        {
            WeatherLayer.Temperature => "2m TEMP",
            WeatherLayer.Pressure => "MSLP",
            WeatherLayer.Radar => playing ? "RADAR  PLAY" : "RADAR",
            _ => paused ? "10m WIND  HOLD" : "10m WIND"
        };
        bool observed = layer == WeatherLayer.Radar;
        string time = observed ? frame < 0 ? "" : $"{frames[frame].UtcDateTime:HH:mm}Z" :
            $"GFS  {(wind?.Valid ?? GfsGrid.Nearest(hour.Time)).UtcDateTime:dd MMM HH}Z";
        string text = stationError ?? layerError ?? (stationRequest != null ? "..." :
            $"{reading}   {time}   {map.Magnification:F1}x{(layerRequest != null || field.Transitioning ? "   ..." : "")}{Readout()}");
        string source = (observed ? "RainViewer.com   " : "") + "Open-Meteo.com ";
        font.Fill(new(area.X, footer, area.Width, h), White);
        int right = source.Length * w;
        if (area.Width < right + 26 * w) right = 0;
        font.Print(" " + text, area.X, footer, area.Width - right, Black, White);
        if (right > 0) font.Print(source, area.Right - right, footer, right, Black, White);
    }

    public override void Dispose()
    {
        StopPlayback();
        disposed = true;
        layerRequest?.Cancel();
        stationRequest?.Cancel();
        chart.Dispose();
    }
}
