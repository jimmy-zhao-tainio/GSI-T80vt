using System.Drawing.Imaging;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace T80.Weather;

// One centred Web Mercator tile per frame. A pixel holds a relative echo
// level, with distinct dry (0) and unavailable (255) values.
internal sealed class RadarFrame
{
    internal const int Size = 512;
    private readonly double longitude, centerY, scale;
    private readonly byte[] levels;

    internal RadarFrame(Station station, int zoom, byte[] levels)
    {
        longitude = station.Longitude;
        centerY = Mercator(station.Latitude);
        scale = Size * (1 << zoom) / 360.0;
        this.levels = levels;
    }

    private static double Mercator(double lat) => Math.Asinh(Math.Tan(lat * (Math.PI / 180))) * (180 / Math.PI);

    internal float Sample(double latitude, double longitude)
    {
        if (Math.Abs(latitude) > 85.05112878) return -1;
        double x = Size / 2 + Math.IEEERemainder(longitude - this.longitude, 360) * scale;
        double y = Size / 2 + (centerY - Mercator(latitude)) * scale;
        if (!(x >= 0 && x < Size && y >= 0 && y < Size)) return -1;
        byte v = levels[(int)y * Size + (int)x];
        return v == 255 ? -1 : v / 76f;
    }
}

internal sealed class WeatherRadar(Station station)
{
    private const string Host = "https://tilecache.rainviewer.com";
    private const string Prefix = "/v2/radar/";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    // At zoom z the local width is 40,075 km * cos(latitude) / 2^z. Aim for 1,000 km.
    private readonly int zoom = Math.Clamp((int)Math.Round(Math.Log2(40.075 * Math.Cos(station.Latitude * Math.PI / 180))), 0, 7);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<DateTimeOffset, RadarFrame> frames = [];
    private Dictionary<DateTimeOffset, string> paths = [];
    private DateTimeOffset expires;
    private byte[]? mask;

    // Times identify composite generation, not the scans of individual radars.
    internal async Task<DateTimeOffset[]> Times(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Math.Abs(station.Latitude) > 85.05112878) return [];
            if (DateTimeOffset.UtcNow >= expires)
            {
                var bytes = await Download("https://api.rainviewer.com/public/weather-maps.json", token).ConfigureAwait(false);
                var next = Index(bytes);
                foreach (var (time, path) in paths)
                    if (next.GetValueOrDefault(time) != path) frames.Remove(time);
                paths = next;
                expires = DateTimeOffset.UtcNow.AddMinutes(5);
            }
            return paths.Keys.Order().ToArray();
        }
        finally { gate.Release(); }
    }

    internal static Dictionary<DateTimeOffset, string> Index(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.GetProperty("host").GetString() != Host) throw new IOException("Unknown radar tile host");
            var past = root.GetProperty("radar").GetProperty("past");
            if (past.GetArrayLength() > 13) throw new IOException("Unexpected radar history length");
            var result = new Dictionary<DateTimeOffset, string>();
            foreach (var item in past.EnumerateArray())
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(item.GetProperty("time").GetInt64());
                string path = item.GetProperty("path").GetString() ?? "";
                if (!path.StartsWith(Prefix, StringComparison.Ordinal) || path.Length <= Prefix.Length ||
                    path.Length > 80 || !path[Prefix.Length..].All(char.IsAsciiLetterOrDigit))
                    throw new IOException("Invalid radar tile path");
                result[time] = path;
            }
            return result;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or JsonException or InvalidOperationException
            or FormatException or ArgumentOutOfRangeException)
        {
            throw new IOException("Invalid radar frame index", ex);
        }
    }

    internal async Task<RadarFrame> Fetch(DateTimeOffset frame, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (frames.TryGetValue(frame, out var saved)) return saved;
            if (!paths.TryGetValue(frame, out string? path)) throw new IOException("Unavailable radar frame");
            // A decimal point distinguishes geographic coordinates from integer tile indices.
            string tile = FormattableString.Invariant($"/512/{zoom}/{station.Latitude:F5}/{station.Longitude:F5}");
            mask ??= Decode(await Download(Host + "/v2/coverage/0" + tile + "/0/0_0.png", token).ConfigureAwait(false), null);
            // A fully opaque mask already answers every frame in an uncovered region.
            byte[] levels = mask.AsSpan().ContainsAnyExcept(byte.MaxValue)
                ? Decode(await Download(Host + path + tile + "/2/1_0.png", token).ConfigureAwait(false), mask)
                : mask;
            return frames[frame] = new(station, zoom, levels);
        }
        finally { gate.Release(); }
    }

    private static async Task<byte[]> Download(string url, CancellationToken token)
    {
        try { return await Client.GetByteArrayAsync(url, token).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new IOException("RainViewer unavailable", ex); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new IOException("Radar request timed out", ex); }
    }

    internal static byte[] Decode(byte[] png, byte[]? coverage)
    {
        const int size = RadarFrame.Size;
        // Check the signature, IHDR and dimensions before invoking GDI+.
        ReadOnlySpan<byte> header = [137,80,78,71,13,10,26,10, 0,0,0,13, 73,72,68,82, 0,0,2,0, 0,0,2,0];
        if (!png.AsSpan().StartsWith(header)) throw new IOException("Invalid radar tile");
        try
        {
            using var stream = new MemoryStream(png);
            using var image = new Bitmap(stream);
            var data = image.LockBits(new(0, 0, size, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] levels = new byte[size * size];
            try
            {
                int[] row = new int[size];
                for (int y = 0; y < size; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, size);
                    for (int x = 0; x < size; x++)
                    {
                        int i = y * size + x;
                        levels[i] = coverage == null ? (byte)(row[x] >>> 24)
                            : coverage[i] != 0 ? (byte)255 : Echo(row[x]);
                    }
                }
            }
            finally { image.UnlockBits(data); }
            return levels;
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
        { throw new IOException("Unreadable radar tile", ex); }
    }

    // RainViewer Universal Blue, snow off. -10 to 14 dBZ have unique alpha.
    // Opaque colours are indexed by dBZ starting at 15. Saturate at 65.
    // https://www.rainviewer.com/api/color-schemes.html
    private static readonly Dictionary<int, byte> Opaque = new int[]
    {
        0x88ddee, 0x6cd1eb, 0x51c5e8, 0x36bae5, 0x1baee2,
        0x00a3e0, 0x009ad5, 0x0091ca, 0x0088bf, 0x007fb4,
        0x0077aa, 0x0070a3, 0x00699c, 0x006295, 0x005b8e,
        0x005588, 0x005180, 0x004e78, 0x004a70, 0x004768,
        0xffee00, 0xffe000, 0xffd200, 0xffc500, 0xffb700,
        0xffaa00, 0xff9f00, 0xff9500, 0xff8b00, 0xff8100,
        0xff4400, 0xf23600, 0xe62800, 0xd91b00, 0xcd0d00,
        0xc10000, 0xa80000, 0x8f0000, 0x760000, 0x5d0000,
        0xffaaff, 0xff9fff, 0xff95ff, 0xff8bff, 0xff81ff,
        0xff77ff, 0xff6cff, 0xff62ff, 0xff58ff, 0xff4eff,
        0xffffff, 0x00ff00
    }.Select((rgb, i) => (rgb, level: (byte)Math.Min(76, i + 26))).ToDictionary(t => t.rgb, t => t.level);

    private static byte Echo(int argb)
    {
        int alpha = argb >>> 24;
        return alpha switch
        {
            0 => 0,
            >= 20 and <= 100 => (byte)(1 + (alpha - 20) * 3 / 16.0 + .5),
            > 100 and <= 190 => (byte)(16 + (alpha - 100) / 10),
            255 => Opaque.GetValueOrDefault(argb & 0xffffff, (byte)255),
            _ => 255
        };
    }
}
