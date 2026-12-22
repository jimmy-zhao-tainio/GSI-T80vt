namespace T80.Weather;

internal sealed class WeatherField
{
    private int width, height;
    private long version = -1;
    private GfsGrid? model;
    private RadarFrame? radar;
    private WeatherLayer layer;
    private int[] image = [];
    private readonly WindTrails trails = new();
    internal bool Transitioning => layer == WeatherLayer.Wind && trails.Transitioning;

    internal void Draw(VgaSurface font, Rectangle rect, WeatherMap map, WeatherLayer mode,
        GfsGrid? grid, RadarFrame? echo, bool paused, long? ticks = null)
    {
        int[] land = map.BasePixels();
        if (mode == WeatherLayer.Radar ? echo == null : grid == null) { font.Blit(rect, land); return; }
        if (version != map.Version || mode != layer || grid != model || echo != radar)
        {
            version = map.Version;
            model = grid;
            radar = echo;
            layer = mode;
            width = rect.Width;
            height = rect.Height;
            if (image.Length != land.Length) image = new int[land.Length];
            if (mode != WeatherLayer.Wind) Shade(map, land, font.Scale);
        }
        if (mode == WeatherLayer.Wind)
        {
            land.CopyTo(image, 0);
            trails.Draw(image, rect.Size, map, grid!, font.Scale, paused, ticks ?? Environment.TickCount64);
        }
        font.Blit(rect, image);
    }

    private static int Gray(int value) => VgaSurface.Black | value * 0x010101;

    private float[] values = [];

    private void Shade(WeatherMap map, int[] land, int scale)
    {
        bool rain = layer == WeatherLayer.Radar;
        bool thermal = layer == WeatherLayer.Temperature;
        int step = rain ? 2 : 3;
        int columns = width / step + 2, rows = height / step + 2;
        if (values.Length != columns * rows) values = new float[columns * rows];
        for (int j = 0; j < rows; j++)
        for (int i = 0; i < columns; i++)
        {
            float value = float.NaN;
            if (map.Locate(new(Math.Min(i * step, width-1), Math.Min(j * step, height-1)), out double lat, out double lon))
            {
                if (rain) value = radar!.Sample(lat, lon);
                else
                {
                    model!.Sample(lat, lon, out _, out _, out float temp, out float pressure);
                    value = thermal ? temp : pressure;
                }
            }
            values[j * columns + i] = value;
        }
        // Interpolate outside the data provider only on the visible surface.
        // Set contour thickness in pixels from the local scalar gradient.
        float interval = thermal ? 5 : 4;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int p = y * width + x;
            int k = y / step * columns + x / step;
            float a = values[k], b = values[k + 1], c = values[k + columns], d = values[k + columns + 1];
            float u = (x % step) / (float)step, v = (y % step) / (float)step;
            float upper = a + (b-a)*u, lower = c + (d-c)*u;
            float val = upper + (lower-upper)*v;
            if (!float.IsFinite(val))
            {
                // Refine only pixels intersecting the limb. A missing grid
                // corner must not make a staircase around the temperature field.
                image[p] = land[p];
                if (!rain && (float.IsFinite(a) || float.IsFinite(b) || float.IsFinite(c) || float.IsFinite(d)) &&
                    map.Locate(new(x, y), out double latitude, out double longitude))
                {
                    model!.Sample(latitude, longitude, out _, out _, out float t, out float hPa);
                    val = thermal ? t : hPa;
                    a = b = c = d = upper = lower = val;
                }
                else continue;
            }
            int baseTone = land[p] & 255;
            if (rain)
            {
                bool missing = a < 0 || b < 0 || c < 0 || d < 0;
                int mark = missing ? ((x+y) % (9*scale) < scale ? 44 : 0) :
                    val > 0 ? (int)(38 + MathF.Sqrt(val)*217) : 0;
                image[p] = Gray(Math.Max(mark, baseTone));
                continue;
            }

            float gx = (b-a)*(1-v)+(d-c)*v, gy = lower - upper;
            float slope = Math.Max(.0001f, MathF.Sqrt(gx*gx+gy*gy)/step);
            float line = interval * MathF.Round(val / interval);
            float alpha = Math.Clamp(.5f + .54f * scale - Math.Abs(val - line)/slope, 0, 1);
            float shade = thermal ? Math.Clamp((val + 42)*1.38f, 0, 124) : 0;
            image[p] = Gray((int)Math.Min(255, baseTone + shade + alpha *
                (line % (interval*5) == 0 ? 205 : thermal ? 96 : 160)));
        }
    }
}
