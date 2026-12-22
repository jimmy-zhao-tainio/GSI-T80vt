using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Numerics;

namespace T80.Weather;

// NOAA GFS one-degree surface fields. Rows run from north to south, beginning
// at Greenwich. The extra longitude is implicit: column 360 is column zero.
internal sealed class GfsGrid
{
    internal const int Width = 360, Height = 181, Count = Width * Height;
    private static readonly HttpClient Client = new()
    {
        MaxResponseContentBufferSize = 512 * 1024,
        Timeout = TimeSpan.FromSeconds(15)
    };

    internal DateTimeOffset Valid { get; }
    internal DateTimeOffset Run { get; }
    private readonly Vector4[] samples = new Vector4[Count];
    internal ReadOnlySpan<Vector4> Cells => samples;

    internal GfsGrid(DateTimeOffset valid, DateTimeOffset run, float[] u, float[] v, float[] kelvin, float[] pascals)
    {
        Valid = valid;
        Run = run;
        for (int i = 0; i < Count; ++i)
            samples[i] = new(u[i], v[i], kelvin[i] - 273.15f, pascals[i] * .01f);
    }

    internal void Sample(double latitude, double longitude, out float east, out float north,
        out float celsius, out float hPa)
    {
        Vector4 value = Interpolate(samples, latitude, longitude);
        (east, north, celsius, hPa) = (value.X, value.Y, value.Z, value.W);
    }

    internal static Vector4 Interpolate(ReadOnlySpan<Vector4> samples, double latitude, double longitude)
    {
        double x = longitude % Width;
        if (x < 0) x += Width;
        double y = Math.Clamp(90 - latitude, 0, Height - 1);
        int left = Math.Min((int)x, Width - 1), right = left == Width - 1 ? 0 : left + 1;
        int top = (int)y * Width, bottom = Math.Min(top + Width, Count - Width);
        float dx = (float)(x - left);
        return Vector4.Lerp(Vector4.Lerp(samples[top + left], samples[top + right], dx),
            Vector4.Lerp(samples[bottom + left], samples[bottom + right], dx), (float)(y - (int)y));
    }

    private static DateTimeOffset Floor(DateTimeOffset t, int hours) =>
        new(t.UtcTicks - t.UtcTicks % (hours * TimeSpan.TicksPerHour), TimeSpan.Zero);

    internal static DateTimeOffset Nearest(DateTimeOffset time) => Floor(time.AddMinutes(90), 3);

    internal static Task<GfsGrid> Fetch(DateTimeOffset valid, CancellationToken token) =>
        Fetch(valid, token, Client, DateTimeOffset.UtcNow);

    internal static async Task<GfsGrid> Fetch(DateTimeOffset valid, CancellationToken token, HttpClient client,
        DateTimeOffset now)
    {
        token.ThrowIfCancellationRequested();
        valid = Nearest(valid);
        // Keep six hours clear of the publication window. Past frames use a
        // run preceding their valid time, never a negative forecast offset.
        var run = Floor((valid < now ? valid : now).AddHours(-6), 6);
        int lead = (int)(valid - run).TotalHours;
        string url = FormattableString.Invariant(
            $"https://noaa-gfs-bdp-pds.s3.amazonaws.com/gfs.{run:yyyyMMdd}/{run:HH}/atmos/gfs.t{run:HH}z.pgrb2.1p00.f{lead:000}");
        try
        {
            string index = await client.GetStringAsync(url + ".idx", token).ConfigureAwait(false);
            var requests = Inventory(index).Select(Load).ToArray();
            float[][] data = await Task.WhenAll(requests).ConfigureAwait(false);
            return new(valid, run, data[0], data[1], data[2], data[3]);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new IOException("GFS request timed out.", ex);
        }
        catch (HttpRequestException ex) { throw new IOException("GFS forecast unavailable.", ex); }

        async Task<float[]> Load(Field f)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(f.Start, f.End);
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != f.Start || range.To != f.End)
                throw new IOException("GFS field range unavailable.");
            byte[] data = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            if (data.Length != f.End - f.Start + 1) throw new IOException("Incomplete GFS field.");
            return GfsPacking.Decode(data, run, lead, f.Category, f.Parameter, f.Level);
        }
    }

    internal readonly record struct Field(long Start, long End, byte Category, byte Parameter, int Level);

    internal static Field[] Inventory(string index)
    {
        var lines = index.Split('\n');
        return [Find(":UGRD:10 m above ground:", 2, 2, 10), Find(":VGRD:10 m above ground:", 2, 3, 10),
                Find(":TMP:2 m above ground:", 0, 0, 2), Find(":PRMSL:mean sea level:", 3, 1, 0)];

        Field Find(string key, byte category, byte parameter, int level)
        {
            int i = Array.FindIndex(lines, line => line.Contains(key, StringComparison.Ordinal));
            if (i < 0 || i + 1 >= lines.Length || !Offset(lines[i], out long a) ||
                !Offset(lines[i + 1], out long b) || b <= a || b - a > 512 * 1024)
                throw new IOException("Incomplete GFS inventory.");
            return new(a, b - 1, category, parameter, level);
        }

        static bool Offset(string line, out long value)
        {
            value = 0;
            int first = line.IndexOf(':') + 1, end = line.IndexOf(':', first);
            return first > 0 && end > first &&
                long.TryParse(line.AsSpan(first, end - first), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
    }
}
