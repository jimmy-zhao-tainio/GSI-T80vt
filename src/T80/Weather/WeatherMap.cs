using System.Numerics;

namespace T80.Weather;

// Pixel coordinates are local to the map pane. Keep the centre and the
// ground scale fixed as the orthographic globe becomes a flat local chart.
internal sealed class WeatherMap
{
    private const double Radians = Math.PI / 180;
    private const double MaxZoom = 160;
    private int width, height;
    private double lat, lon, radius, flat;
    private Vector3 east, north, normal;
    private int[] pixels = [];
    private long painted = -1;
    internal double Magnification { get; private set; } = 1;
    internal bool Local => flat == 1;
    internal long Version { get; private set; }

    internal WeatherMap(double lat, double lon) => Center(lat, lon, false);

    internal void Center(double lat, double lon, bool local)
    {
        Magnification = local ? 28 : 1;
        Orient(lat * Radians, lon * Radians);
    }

    internal void Place(int width, int height)
    {
        if (width == this.width && height == this.height) return;
        this.width = width;
        this.height = height;
        pixels = new int[checked(width * height)];
        Orient(lat, lon);
    }

    private void Orient(double latitude, double longitude)
    {
        lat = Math.Clamp(latitude, -Math.PI / 2, Math.PI / 2);
        lon = Math.IEEERemainder(longitude, 2 * Math.PI);
        var (s, c) = Math.SinCos(lon);
        east = new((float)-s, (float)c, 0);
        normal = Sphere(lat, lon);
        north = Vector3.Cross(normal, east);
        radius = .472 * Math.Min(width, height) * Magnification;
        double t = Math.Clamp((Magnification - 2) / 2, 0, 1);
        flat = t * t * (3 - 2 * t);
        Version++;
    }

    internal static Vector3 Sphere(double latitude, double longitude)
    {
        var (y, r) = Math.SinCos(latitude);
        var (s, c) = Math.SinCos(longitude);
        return new((float)(c * r), (float)(s * r), (float)y);
    }

    private PointF Project(Vector3 v, float z)
    {
        double x = Vector3.Dot(v, east), y = Vector3.Dot(v, north);
        double r = Math.Sqrt(x * x + y * y);
        double scale = radius;
        if (r > 1e-8)
        {
            if (z < 0) scale *= (1 + flat * (Math.PI / 2 - 1)) / r;
            else if (flat > 0) scale *= 1 + flat * (Math.Atan2(r, z) / r - 1);
        }
        return new((float)(width * .5 + scale * x), (float)(height * .5 - scale * y));
    }

    internal bool Project(double latitude, double longitude, out PointF p)
    {
        var v = Sphere(latitude * Radians, longitude * Radians);
        float z = Vector3.Dot(v, normal);
        p = Project(v, z);
        return z >= 0 && p.X >= 0 && p.X < width && p.Y >= 0 && p.Y < height;
    }

    // A trace can enter the viewport even when its head is just off screen.
    internal double Radius => radius;
    internal float ProjectVector(Vector3 point, out PointF p)
    {
        float z = Vector3.Dot(point, normal);
        p = Project(point, z);
        return z;
    }

    private bool Direction(PointF p, out double x, out double y, out double z)
    {
        x = (p.X - width * .5) / radius;
        y = (height * .5 - p.Y) / radius;
        double r = Math.Sqrt(x * x + y * y);
        z = 0;
        if (radius <= 0 || r > 1 + flat * (Math.PI / 2 - 1)) return false;
        // Solve r = (1 - flat) sin(theta) + flat theta in the blend.
        if (flat > 0 && r > 0)
        {
            double theta = r;
            if (flat < 1)
                for (int i = 0; i < 6; i++)
                {
                    var (s, c) = Math.SinCos(theta);
                    theta -= ((1 - flat) * s + flat * theta - r) / ((1 - flat) * c + flat);
                }
            double factor = Math.Sin(theta) / r;
            x *= factor;
            y *= factor;
        }
        z = Math.Sqrt(Math.Max(0, 1 - x * x - y * y));
        return true;
    }

    internal bool Locate(PointF p, out double latitude, out double longitude)
    {
        latitude = longitude = 0;
        if (p.X < 0 || p.X >= width || p.Y < 0 || p.Y >= height ||
            !Direction(p, out double x, out double y, out double z)) return false;
        var (s, c) = Math.SinCos(lat);
        latitude = Math.Asin(Math.Clamp(y * c + z * s, -1, 1)) / Radians;
        longitude = Math.IEEERemainder(lon + Math.Atan2(x, z * c - y * s), 2 * Math.PI) / Radians;
        return true;
    }

    internal void Drag(int dx, int dy)
    {
        if (radius == 0 || dx == 0 && dy == 0) return;
        Orient(lat + dy / radius, lon - dx / (radius * Math.Max(.05, Math.Cos(lat))));
    }

    internal void Zoom(double notches, PointF focus)
    {
        double next = Math.Clamp(Magnification * Math.Pow(2, notches / 3), 1, MaxZoom);
        if (next == Magnification) return;
        bool anchor = Locate(focus, out double latitude, out double longitude);
        Magnification = next;
        Orient(lat, lon);
        if (!anchor || !Direction(focus, out double x, out double y, out double z)) return;

        // Solve for a north-up camera that projects the old surface point
        // onto the new focus ray. The second solution looks across a pole.
        double pitch = Math.Atan2(y, z);
        double angle = Math.Asin(Math.Clamp(Math.Sin(latitude * Radians) / Math.Max(1e-12, Math.Sqrt(y * y + z * z)), -1, 1));
        double a = angle - pitch, b = Math.CopySign(Math.PI, angle) - angle - pitch;
        double center = Math.Abs(b) <= Math.PI / 2 && Math.Abs(b - lat) < Math.Abs(a - lat) ? b : a;
        Orient(center, longitude * Radians - Math.Atan2(x, z * Math.Cos(center) - y * Math.Sin(center)));
    }

    internal int[] BasePixels()
    {
        if (painted == Version) return pixels;
        Array.Fill(pixels, unchecked((int)0xff000000));
        if (radius > 0) Draw();
        painted = Version;
        return pixels;
    }

    // The operator's station always has priority. Keep context labels
    // anchored to the map while the weather field advances.
    private readonly List<GeoTile.Town> nearby = [];
    private readonly record struct PlaceLabel(Point Dot, Rectangle Text, Station Place, bool Selected);
    private readonly List<PlaceLabel> labels = [];
    private (long View, int Scale, double Latitude, double Longitude, string? Station) labelKey;

    internal bool TryPlace(PointF point, out Station station)
    {
        if (Local && labelKey.View == Version)
        {
            foreach (var label in labels)
            {
                float dx = point.X - label.Dot.X, dy = point.Y - label.Dot.Y;
                int margin = labelKey.Scale * (label.Selected ? 7 : 5);
                if (((RectangleF)label.Text).Contains(point) || dx * dx + dy * dy <= margin * margin)
                {
                    station = label.Place;
                    return true;
                }
            }
        }
        station = null!;
        return false;
    }

    internal void DrawPlaces(VgaSurface font, Rectangle area, double stationLat, double stationLon, string? name = null)
    {
        if (!Local) return;
        int s = font.Scale;
        var key = (Version, s, stationLat, stationLon, name);
        if (key != labelKey)
        {
            PlaceNames(font, stationLat, stationLon, name);
            labelKey = key;
        }
        foreach (var (dot, text, place, selected) in labels)
        {
            if (!selected)
            {
                font.Fill(new(area.X + dot.X - 2 * s, area.Y + dot.Y - 2 * s, 4 * s, 4 * s), VgaSurface.Black);
                font.Fill(new(area.X + dot.X - s, area.Y + dot.Y - s, 2 * s, 2 * s), VgaSurface.White);
            }
            font.Print(place.Name, area.X + text.X, area.Y + text.Y, text.Width,
                selected ? VgaSurface.White : VgaSurface.Dim);
        }
    }

    private void PlaceNames(VgaSurface font, double stationLat, double stationLon, string? name)
    {
        labels.Clear();
        int w = font.CellWidth, h = font.CellHeight;
        var pane = new RectangleF(w, h / 2f, width - 2 * w, height - h);
        var occupied = new List<RectangleF>();
        float spacing = (float)Math.Clamp(55 / Magnification, 1.4, 3.5);
        if (Project(stationLat, stationLon, out var station))
        {
            if (string.IsNullOrEmpty(name) || name.Contains(',') || !Label(station, name, stationLat, stationLon, true))
                occupied.Add(new(station.X - 2 * w, station.Y - h, 4 * w, 2 * h));
        }
        if (Magnification < 8)
        {
            int limit = Math.Clamp(width / (10 * w), 2, 8);
            foreach (var place in GeoTile.Places)
            {
                Add(place);
                if (labels.Count >= limit) break;
            }
        }
        else
        {
            double extent = .5 * Math.Sqrt((double)width * width + (double)height * height) / radius;
            int minimum = 72 + Math.Max(0, (int)Math.Ceiling(15 * Math.Log2(80 / Magnification)));
            GeoTile.LocalPlaces(normal, extent, minimum, nearby);
            foreach (var place in nearby) Add(place);
        }

        void Add(GeoTile.Town place)
        {
            if (Project(place.Latitude, place.Longitude, out var location)) Label(location, place.Name, place.Latitude, place.Longitude, false);
        }

        bool Label(PointF point, string title, double latitude, double longitude, bool selected)
        {
            int length = w * title.Length;
            int gap = selected ? 2 * w : w;
            // Test the continuous footprint before snapping to bitmap pixels.
            // Rounding each endpoint first can flip a label on a one-pixel pan.
            for (int side = 0; side < 2; side++)
            {
                var text = new PointF(point.X + (side == 0 ? gap : -gap - length), point.Y - h / 2f);
                var shape = new RectangleF(Math.Min(text.X, point.X - gap / 2f), text.Y, length + 1.5f * gap, h);
                if (!pane.Contains(shape)) continue;
                bool collision = false;
                foreach (var block in occupied)
                    if (block.IntersectsWith(shape)) { collision = true; break; }
                if (collision) continue;
                shape.Inflate(2 * w * spacing, h * spacing);
                occupied.Add(shape);
                var place = new Station(title, "", latitude, longitude, "");
                labels.Add(new(Point.Round(point), new Rectangle(Point.Round(text), new(length, h)), place, selected));
                return true;
            }
            return false;
        }
    }

    // Each closed coastline or lake contributes crossings to the row
    // fill. The high bit of the green channel is scratch until compositing.
    private const int Crossing = 1 << 15;

    private void Draw()
    {
        double extent = Math.Asin(Math.Min(1, .5 * Math.Sqrt((double)width * width + (double)height * height) / radius));
        double visible = Math.Cos(extent + 8 * Radians);
        Grid(extent);
        foreach (var tile in GeoTile.ForScale(radius))
        {
            if (Vector3.Dot(tile.Center, normal) < visible) continue;
            foreach (var path in tile.Paths)
            {
                if (path.Kind == GeoTile.Layer.Region && Magnification < 8) continue;
                bool closed = path.Kind <= GeoTile.Layer.Lake;
                int intensity = path.Kind switch
                {
                    GeoTile.Layer.Coast => 188,
                    GeoTile.Layer.Lake => 110,
                    GeoTile.Layer.Border => 71,
                    GeoTile.Layer.Region => 37,
                    _ => 56
                };
                var p = path.Points[0].Position;
                float z = Vector3.Dot(p, normal);
                PointF a = Project(p, z);
                for (int i = 1; i < path.Points.Length; i++)
                {
                    var v = path.Points[i];
                    float depth = Vector3.Dot(v.Position, normal);
                    PointF b = Project(v.Position, depth);
                    if (closed) Crossings(a, b);
                    if (v.Draw && z + depth > 0) Stroke(a, b, intensity);
                    z = depth;
                    a = b;
                }
            }
        }
        // A map beyond the horizon is clipped. At a local scale every
        // visible pixel is on the map, so the limb pass drops out.
        double limb = radius * (1 + flat * (Math.PI / 2 - 1));
        bool disc = limb <= .5 * Math.Sqrt((double)width * width + (double)height * height) + 1;
        for (int y = 0, index = 0; y < height; y++)
        {
            bool land = false;
            double sy = y - height * .5;
            for (int x = 0; x < width; x++, index++)
            {
                int value = pixels[index];
                land ^= (value & Crossing) != 0;
                int tone = value & 255;
                if (land) tone += (255 - tone) * 22 / 255;
                if (disc)
                {
                    double sx = x - width * .5;
                    double distance = limb - Math.Sqrt(sx * sx + sy * sy);
                    if (distance < -1) tone = 0;
                    else if (distance < 1) tone = Math.Max(distance < 0 ? 0 : tone,
                        (int)(138 * (1 - Math.Abs(distance))));
                }
                pixels[index] = unchecked((int)0xff000000) | tone * 0x10101;
            }
        }
    }

    private void Crossings(PointF a, PointF b)
    {
        if (b.Y < a.Y) (a, b) = (b, a);
        int start = Math.Max(0, (int)Math.Ceiling(a.Y)), end = Math.Min(height, (int)Math.Ceiling(b.Y));
        if (start >= end) return;
        double slope = ((double)b.X - a.X) / ((double)b.Y - a.Y);
        for (int y = start; y < end; y++)
        {
            int x = (int)Math.Ceiling(a.X + slope * (y - a.Y));
            if (x < width) pixels[y * width + Math.Max(0, x)] ^= Crossing;
        }
    }

    // One-pixel antialiased line. Lighten at intersections instead of
    // accumulating excess brightness in densely sampled coastlines.
    private void Stroke(PointF a, PointF b, int light)
    {
        if (a.X < -1 && b.X < -1 || a.Y < -1 && b.Y < -1 ||
            a.X >= width && b.X >= width || a.Y >= height && b.Y >= height) return;
        bool vertical = Math.Abs(a.Y - b.Y) > Math.Abs(a.X - b.X);
        if (vertical) { (a.X, a.Y) = (a.Y, a.X); (b.X, b.Y) = (b.Y, b.X); }
        if (a.X > b.X) (a, b) = (b, a);
        float slope = b.X > a.X ? (b.Y - a.Y) / (b.X - a.X) : 0;
        int from = Math.Max(0, (int)MathF.Round(a.X)), to = Math.Min((vertical ? height : width) - 1, (int)MathF.Round(b.X));
        for (int x = from; x <= to; x++)
        {
            float yy = a.Y + (Math.Clamp(x, a.X, b.X) - a.X) * slope;
            int y = (int)MathF.Floor(yy);
            float f = yy - y;
            Illuminate(x, y, (int)(light * (1 - f)));
            Illuminate(x, y + 1, (int)(light * f));
        }

        void Illuminate(int x, int y, int value)
        {
            if (vertical) (x, y) = (y, x);
            if ((uint)x >= width || (uint)y >= height) return;
            ref int v = ref pixels[y * width + x];
            if (value > (v & 255)) v = (v & ~255) | value;
        }
    }

    private void Grid(double extent)
    {
        double step = 52 / radius / Radians;
        static double Spacing(double target)
        {
            ReadOnlySpan<double> choices = [.05, .1, .25, .5, 1, 2, 5, 10, 15, 30];
            foreach (double value in choices) if (value >= target * .8) return value;
            return 30;
        }
        double dy = Spacing(step), dx = Spacing(step / Math.Max(.05, Math.Cos(lat)));
        int low = (int)Math.Max(Math.Ceiling(-90 / dy), Math.Floor((lat - extent) / (Radians * dy)));
        int high = (int)Math.Min(Math.Floor(90 / dy), Math.Ceiling((lat + extent) / (Radians * dy)));
        double span = Math.Abs(lat) + extent >= Math.PI / 2 ? Math.PI : Math.Asin(Math.Sin(extent) / Math.Cos(lat));
        int left = (int)Math.Floor((lon - span) / (Radians * dx));
        int right = (int)Math.Ceiling((lon + span) / (Radians * dx));
        for (int i = low; i <= high; i++)
            Line(i * dy, left * dx, 0, dx, right - left);
        for (int j = left; j <= right; j++)
            Line(low * dy, j * dx, dy, 0, high - low);

        void Line(double y, double x, double stepY, double stepX, int count)
        {
            int n = count * 14;
            PointF previous = default;
            bool front = false;
            for (int i = 0; i <= n; i++)
            {
                var point = Sphere((y + i * stepY / 14) * Radians, (x + i * stepX / 14) * Radians);
                float z = Vector3.Dot(point, normal);
                PointF p = Project(point, z);
                if (front && z >= 0) Stroke(previous, p, 33);
                previous = p;
                front = z >= 0;
            }
        }
    }
}
