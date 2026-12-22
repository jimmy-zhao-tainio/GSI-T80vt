using System.Drawing.Imaging;
using System.Text.Json;
using T80.Weather;
using Xunit;

namespace T80.Tests;

public sealed class WeatherRadarTests
{
    [Fact]
    public void OnlyRainViewerFrameIdentifiersReachTheTileCache()
    {
        static byte[] Index(string host, string path) => JsonSerializer.SerializeToUtf8Bytes(
            new { host, radar = new { past = new[] { new { time = 1797918000, path } } } });
        const string host = "https://tilecache.rainviewer.com", path = "/v2/radar/213c6c9df99b";
        var frames = WeatherRadar.Index(Index(host, path));
        Assert.Equal(path, frames[DateTimeOffset.FromUnixTimeSeconds(1797918000)]);
        Assert.Throws<IOException>(() => WeatherRadar.Index(Index("https://example.com", path)));
        Assert.Throws<IOException>(() => WeatherRadar.Index(Index(host, path + "/../test")));
        Assert.Throws<IOException>(() => WeatherRadar.Index(Index(host, path + "?other")));
    }

    [Fact]
    public void TransparentCoverageDistinguishesDryFromMissingAndPreservesReflectivityOrder()
    {
        static byte[] MakeTile(params uint[] colors)
        {
            using var png = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
            for (int i = 0; i < colors.Length; i++) png.SetPixel(i, 0, Color.FromArgb((int)colors[i]));
            using var stream = new MemoryStream();
            png.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        var mask = WeatherRadar.Decode(MakeTile(0xff000000, 0), null);
        // Dry twice, then -10, 5, 14, 15, 34, 35, 54, 65 and 75 dBZ.
        var levels = WeatherRadar.Decode(MakeTile(0, 0, 0x14636159, 0x64928871, 0xbeded097, 0xff88ddee,
            0xff004768, 0xffffee00, 0xff5d0000, 0xffffffff, 0xff00ff00), mask);
        Assert.Equal(new byte[] { 255, 0, 1, 16, 25, 26, 45, 46, 65, 76, 76 }, levels[..11]);
        Assert.Throws<IOException>(() => WeatherRadar.Decode([137, 80, 78, 71], null));
    }

    [Fact]
    public void GeographicSamplingWrapsLongitudeAndUsesMercatorLatitude()
    {
        byte[] image = new byte[512 * 512];
        image[256 * 512 + 256] = 76;
        image[256 * 512 + 384] = 38;
        image[128 * 512 + 256] = 255;
        var frame = new RadarFrame(new Station("Test", "", 0, 179, "UTC"), 5, image);
        Assert.Equal(1, frame.Sample(0, 179));
        Assert.Equal(.5f, frame.Sample(0, -178.1875));
        Assert.Equal(-1, frame.Sample(2.806, 179));
        Assert.Equal(0, frame.Sample(-2.806, 179));
        Assert.Equal(-1, frame.Sample(0, 170));
        Assert.Equal(-1, frame.Sample(90, 179));
    }
}
