using System.Drawing.Drawing2D;
using System.Globalization;
using static T80.VgaSurface;

namespace T80.Weather;

// One cursor for every trace. The right edge is the last sample, including
// the partial days at either end of the record. The time axis is elapsed hours.
internal sealed class ForecastChart : IDisposable
{
    private VgaSurface? image;
    private Forecast? data;
    private WeatherProgram? program;
    private Series[] series = [];
    private int selected, present, left, right;
    private static readonly CultureInfo Clock = CultureInfo.InvariantCulture;
    private static readonly string[] Compass = ["N","NNE","NE","ENE","E","ESE","SE","SSE","S","SSW","SW","WSW","W","WNW","NW","NNW"];

    internal int Index(int x) => data == null || right <= left ? 0 :
        (int)Math.Round((data.Hours.Length - 1) * Math.Clamp((x - left) / (double)(right - left), 0, 1));

    // Sample the program once per forecast. Scrubbing only changes which
    // values we read from the series, and animation can reuse the bitmap.
    private sealed class Series(WeatherBand band, double?[] samples)
    {
        internal WeatherBand Band { get; } = band;
        internal double?[] Samples { get; } = samples;
        internal double? Low { get; } = samples.Min();
        internal double? High { get; } = samples.Max();

        internal string Summary(int at)
        {
            int n = Band.TotalHours;
            if (n == 0) return Low == null ? "" : $"{Low:0.#} / {High:0.#}";
            if (at + n >= Samples.Length) return "";
            // Hourly amounts end at the sample. Never total a partial interval.
            double total = 0;
            for (int i = at + 1; i <= at + n; i++)
            {
                if (Samples[i] is not double amount) return "";
                total += amount;
            }
            return $"+{n}h {total.ToString(Band.Format)} {Band.Unit}".TrimEnd();
        }
    }

    internal void Draw(VgaSurface font, Rectangle rect, Forecast forecast, int index, int now,
        WeatherProgram? program = null)
    {
        program ??= WeatherProgram.Default;
        bool changed = data != forecast || this.program != program;
        if (changed)
        {
            series = program.Bands.Select(b => new Series(b, b.Read(forecast))).ToArray();
            this.program = program;
            data = forecast;
        }
        if (image?.Size != rect.Size || image.Scale != font.Scale || changed || index != selected || now != present)
        {
            if (image?.Size != rect.Size || image.Scale != font.Scale)
            {
                image?.Dispose();
                image = new VgaSurface(rect.Size, font.Scale);
            }
            selected = index;
            present = now;
            Render(image, forecast, index, now);
        }
        font.Blit(rect, image, rect);
    }

    private void Render(VgaSurface font, Forecast forecast, int at, int now)
    {
        font.Clear();
        var hours = forecast.Hours;
        var h = hours[at];
        int w = font.CellWidth, row = font.CellHeight, scale = font.Scale;
        int width = font.Size.Width, height = font.Size.Height, cells = width / w;
        var s = forecast.Station;
        string city = (s.Name + " " + s.Country).TrimEnd().ToUpperInvariant();
        void Label(int y, string a, string b = "", int ink = White, int dim = Dim)
        {
            int room = b.Length + 4 < cells ? b.Length * w : 0;
            font.Print(a, 0, y, width - room, ink);
            if (room != 0) font.Print(b, width - room, y, room, dim);
        }
        string clock = h.Time.ToString(cells >= 40 ? "ddd dd MMM  HH:mm" : "dd MMM HH:mm", Clock).ToUpperInvariant();
        Label(0, city, clock, White, White);
        if (height < 2 * row) return;
        string report = $"{h.Temperature:+0.0;-0.0;0.0} C  {Condition(h.Code)}";
        string offset = at == now ? "NOW" : $"{at-now:+0;-0}h";
        Label(row, report, cells >= 46 ? $"{offset}   UTC{h.Time:zzz}" : offset, Dim);
        int start = row * 2 + row / 2;
        left = w;
        right = width - w - 1;
        int count = Math.Min(series.Length, (height - start - row) / (row * 3));
        if (count < 1 || right <= left) return;
        int pitch = (height - start - row) / count;
        float dx = (right - left) / (float)(hours.Length - 1);
        float X(int i) => left + i * dx;

        using var g = font.DrawingContext();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var line = new Pen(Color.White, 1.15f * scale);
        using var zero = new Pen(Color.FromArgb(95, 95, 95), scale) { DashPattern = [3, 5] };
        using var day = new Pen(Color.FromArgb(51, 51, 51), scale);
        using var tick = new Pen(Color.FromArgb(100, 100, 100), scale);
        using var past = new Pen(Color.FromArgb(130, 130, 130), scale);
        using var pointer = new Pen(Color.FromArgb(190, 190, 190), scale);
        using var fill = new SolidBrush(Color.FromArgb(42, 42, 42));
        for (int k = 0; k < count; k++) Band(k, series[k]);
        int last = -w;
        for (int i = 0; i < hours.Length; i++)
        {
            if (hours[i].Time.Hour != 0) continue;
            string label = hours[i].Time.ToString(cells >= 36 ? "ddd dd" : "dd", Clock).ToUpperInvariant();
            int x = (int)X(i) - w * label.Length / 2;
            if (x < last + w || x + label.Length * w > width) continue;
            font.Print(label, x, height - row, width - x, Dim);
            last = x + w * label.Length;
        }

        void Band(int k, Series trace)
        {
            var band = trace.Band;
            var values = trace.Samples;
            int y = start + pitch * k, top = y + row + 5 * scale;
            int bottom = y + pitch - 9 * scale;
            string fmt = band.Signed ? $"+{band.Format};-{band.Format};{band.Format}" : band.Format;
            string number = values[at]?.ToString(fmt) ?? "--";
            string value = $"{number} {band.Unit}".TrimEnd();
            if (band.Arrows) value = $"{Compass[(int)Math.Round(h.Direction / 22.5) & 15]} {value}";
            if (value.Length > cells) value = number;
            string reading = $"{band.Label}   {value}";
            if (reading.Length > cells)
            {
                int room = cells - value.Length - 1;
                reading = room > 0 ? $"{band.Label[..Math.Min(room, band.Label.Length)]} {value}" : value;
            }
            if (band.Cloud && cells >= 46 && reading.Length + 13 <= cells) reading += $"   CLOUD {h.Cloud:0}%";
            string range = trace.Summary(at);
            Label(y, reading, reading.Length + range.Length + 2 < cells ? range : "");
            bool anchored = band.Zero || band.Bars;
            double lo = trace.Low ?? 0, hi = trace.High ?? 0;
            if (anchored)
            {
                lo = Math.Min(0, lo);
                hi = Math.Max(0, hi);
            }
            if (hi - lo < 1)
            {
                if (anchored && lo < 0 && hi == 0) lo = -1;
                else hi = lo + 1;
            }
            float Y(double v) => (float)(bottom - (bottom - top) * ((v - lo) / (hi - lo)));
            if (band.Arrows && pitch >= 4 * row)
            {
                // Compass arrows point downwind. The selected bearing is the
                // meteorological direction the wind comes from.
                int gap = Math.Max(1, (int)Math.Ceiling(16 * scale / dx));
                for (int i = 0; i < hours.Length; i += gap)
                {
                    if (hours[i].Wind < .2) continue;
                    var (sn, cs) = MathF.SinCos((float)hours[i].Direction * MathF.PI / 180);
                    float u = -sn * scale, v = cs * scale, x = X(i), cy = top + scale * 4;
                    g.DrawLine(past, x - 5*u, cy - 5*v, x + 5*u, cy + 5*v);
                    g.DrawLines(past, new PointF[] { new(x + u + 2*v, cy + v - 2*u),
                        new(x + 5*u, cy + 5*v), new(x + u - 2*v, cy + v + 2*u) });
                }
                top += row;
            }

            if (band.Cloud)
            {
                for (int i = 0; i < hours.Length; i++)
                {
                    float depth = (float)(hours[i].Cloud / 100 * (bottom - top));
                    g.FillRectangle(fill, X(i) - dx / 2, bottom - depth, dx + .15f, depth);
                }
            }
            float baseline = anchored ? Y(0) : bottom;
            if (band.Fill && !band.Bars)
            {
                using var shade = new LinearGradientBrush(new Rectangle(left, top, right - left, bottom - top),
                    Color.FromArgb(52,52,52), Color.FromArgb(6,6,6), LinearGradientMode.Vertical);
                // Close each continuous span independently. A change series has
                // no value until its first complete observation interval.
                for (int i = 0; i < values.Length;)
                {
                    if (values[i] == null) { i++; continue; }
                    int first = i;
                    while (i < values.Length && values[i] != null) i++;
                    if (i - first < 2) continue;
                    var area = new PointF[i - first + 2];
                    for (int j = first; j < i; j++) area[j - first] = new(X(j), Y(values[j]!.Value));
                    area[^2] = new(X(i - 1), baseline);
                    area[^1] = new(X(first), baseline);
                    g.FillPolygon(shade, area);
                }
            }
            for (int i = 0; i < hours.Length; i++)
            {
                int hour = hours[i].Time.Hour;
                if (hour == 0) g.DrawLine(day, X(i), top, X(i), bottom);
                if (hour % 6 == 0) g.DrawLine(tick, X(i), bottom, X(i), bottom + 3 * scale);
                if (values[i] is not double sample) continue;
                if (band.Bars && sample != 0)
                    g.FillRectangle(i < now ? Brushes.Gray : Brushes.White, X(i) - dx * .37f,
                        Math.Min(Y(sample), baseline), Math.Max(1,dx*.74f), Math.Abs(baseline - Y(sample)));
                else if (!band.Bars && i > 0 && values[i - 1] is double previous)
                    g.DrawLine(i <= now ? past : line, X(i-1), Y(previous), X(i), Y(sample));
            }
            if (lo < 0 && hi > 0) g.DrawLine(zero, left, Y(0), right, Y(0));
            if (now != at) g.DrawLine(zero, X(now), top, X(now), bottom);
            g.DrawLine(pointer, X(at), top - 2*scale, X(at), bottom + 2*scale);
            if (values[at] is not double current) return;
            int r = 3 * scale;
            g.FillEllipse(Brushes.Black, X(at)-r, Y(current)-r, r*2, r*2);
            g.DrawEllipse(line, X(at)-r, Y(current)-r, r*2, r*2);
        }
    }

    private static string Condition(int code) => code switch
    {
        0 => "CLEAR", 1 => "MAINLY CLEAR", 2 => "PARTLY CLOUDY", 3 => "OVERCAST",
        45 or 48 => "FOG", 51 or 53 or 55 => "DRIZZLE", 56 or 57 => "FREEZING DRIZZLE",
        61 or 63 or 65 => "RAIN", 66 or 67 => "FREEZING RAIN", 71 or 73 or 75 => "SNOW",
        77 => "SNOW GRAINS", 80 or 81 or 82 => "SHOWERS", 85 or 86 => "SNOW SHOWERS",
        95 => "THUNDERSTORM", 96 or 99 => "THUNDERSTORM / HAIL", _ => $"WMO {code}"
    };

    public void Dispose() => image?.Dispose();
}
