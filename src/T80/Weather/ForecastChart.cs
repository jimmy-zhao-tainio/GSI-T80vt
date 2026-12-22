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
    private int selected, present, left, right;
    private static readonly CultureInfo Clock = CultureInfo.InvariantCulture;
    private static readonly string[] Compass = ["N","NNE","NE","ENE","E","ESE","SE","SSE","S","SSW","SW","WSW","W","WNW","NW","NNW"];

    internal int Index(int x) => data == null || right <= left ? 0 :
        (int)Math.Round((data.Hours.Length - 1) * Math.Clamp((x - left) / (double)(right - left), 0, 1));

    internal void Draw(VgaSurface font, Rectangle rect, Forecast forecast, int index, int now)
    {
        if (image?.Size != rect.Size || image.Scale != font.Scale || data != forecast ||
            index != selected || now != present)
        {
            if (image?.Size != rect.Size || image.Scale != font.Scale)
            {
                image?.Dispose();
                image = new VgaSurface(rect.Size, font.Scale);
            }
            data = forecast;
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
        int count = Math.Min(4, (height - start - row) / (row * 3));
        if (count < 1) return;
        int pitch = (height - start - row) / count;
        left = w;
        right = width - w - 1;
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
        var wind = $"{Compass[(int)Math.Round(h.Direction / 22.5) & 15]} {h.Wind:0.0} m/s";
        var rain = $"{h.Precipitation:0.##} mm";
        Band(0, "TEMP", $"{h.Temperature:+0.0;-0.0;0.0} C", i => hours[i].Temperature);
        if (count >= 2) Band(1, "PRECIP", rain, i => hours[i].Precipitation);
        if (count >= 3) Band(2, "WIND", wind, i => hours[i].Wind);
        if (count >= 4) Band(3, "MSLP", $"{h.Pressure:0.0} hPa", i => hours[i].Pressure);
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

        void Band(int k, string name, string value, Func<int, double> read)
        {
            int y = start + pitch * k, top = y + row + 5 * scale;
            int bottom = y + pitch - 9 * scale;
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (int i = 0; i < hours.Length; i++) { lo = Math.Min(lo, read(i)); hi = Math.Max(hi, read(i)); }
            string range = k == 1 ? $"+24h {hours.Skip(at+1).Take(24).Sum(t => t.Precipitation):0.##} mm" :
                $"{lo:0.#} / {hi:0.#}";
            if (k == 1 && at + 24 >= hours.Length) range = "";
            string reading = $"{name}   {value}";
            if (k == 1 && cells >= 46) reading += $"   CLOUD {h.Cloud:0}%";
            Label(y, reading, reading.Length + range.Length + 2 < cells ? range : "");
            if (k is 1 or 2) lo = 0;
            if (hi - lo < 1) hi = lo + 1;
            float Y(int i) => (float)(bottom - (bottom - top) * ((read(i) - lo) / (hi - lo)));
            if (k == 2 && pitch >= 4 * row)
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

            if (k != 1)
            {
                var trace = new PointF[hours.Length + 2];
                for (int i = 0; i < hours.Length; i++) trace[i] = new(X(i), Y(i));
                trace[^2] = new(right, bottom);
                trace[^1] = new(left, bottom);
                using var shade = new LinearGradientBrush(new Rectangle(left, top, right - left, bottom - top),
                    Color.FromArgb(52,52,52), Color.FromArgb(6,6,6), LinearGradientMode.Vertical);
                g.FillPolygon(shade, trace);
            }
            else
            {
                // In the precipitation band the low grey envelope tracks cloud cover.
                for (int i = 0; i < hours.Length; i++)
                {
                    float depth = (float)(hours[i].Cloud / 100 * (bottom - top));
                    g.FillRectangle(fill, X(i) - dx / 2, bottom - depth, dx + .15f, depth);
                }
            }
            for (int i = 0; i < hours.Length; i++)
            {
                int hour = hours[i].Time.Hour;
                if (hour == 0) g.DrawLine(day, X(i), top, X(i), bottom);
                if (hour % 6 == 0) g.DrawLine(tick, X(i), bottom, X(i), bottom + 3 * scale);
                if (k == 1 && read(i) > 0)
                    g.FillRectangle(i < now ? Brushes.Gray : Brushes.White, X(i) - dx * .37f,
                        Y(i), Math.Max(1,dx*.74f), bottom - Y(i));
                else if (k != 1 && i > 0)
                    g.DrawLine(i <= now ? past : line, X(i-1), Y(i-1), X(i), Y(i));
            }
            if (lo < 0 && hi > 0)
            {
                float freezing = (float)(bottom + (bottom - top) * lo / (hi - lo));
                g.DrawLine(zero, left, freezing, right, freezing);
            }
            if (now != at) g.DrawLine(zero, X(now), top, X(now), bottom);
            g.DrawLine(pointer, X(at), top - 2*scale, X(at), bottom + 2*scale);
            int r = 3 * scale;
            g.FillEllipse(Brushes.Black, X(at)-r, Y(at)-r, r*2, r*2);
            g.DrawEllipse(line, X(at)-r, Y(at)-r, r*2, r*2);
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
