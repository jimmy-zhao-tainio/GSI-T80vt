using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using T80.Weather;
using Xunit;
using static System.Buffers.Binary.BinaryPrimitives;

namespace T80.Tests;

public sealed class GfsGridTests
{
    [Fact]
    public void SpatialDifferencesRespectPaddingBetweenBlocksButNotInsideTheValues()
    {
        // Three groups of lengths 2,3,3. Group references 0,0,3 and widths 0,3,3.
        // Initial values 27,32 and second differences 2,-1,-3,0,1,4.
        byte[] meta = new byte[49];
        meta[10] = 3;
        WriteSingleBigEndian(meta.AsSpan(11), 3.5f);
        meta[15] = 128; meta[16] = 1; // Binary exponent -1.
        meta[18] = 1;
        meta[19] = 2;
        meta[21] = 1;
        meta[34] = 3;
        meta[36] = 2;
        meta[40] = 2;
        meta[41] = 1;
        meta[45] = 3;
        meta[46] = 1;
        meta[47] = 2; meta[48] = 1;
        byte[] packed = [27, 32, 0x83, 0x0c, 0x3c, 0x40, 0xa8, 0x03, 0];
        Assert.Equal([1.7f, 1.95f, 2.3f, 2.6f, 2.75f, 2.9f, 3.1f, 3.5f], GfsPacking.Unpack(meta, packed, 8));
        Assert.Throws<IOException>(() => GfsPacking.Unpack(meta, packed[..^1], 8));
        meta[45] = 4;
        Assert.Throws<IOException>(() => GfsPacking.Unpack(meta, packed, 8));
    }

    [Fact]
    public void LatitudeRunsSouthAndTheLastLongitudeInterpolatesIntoTheFirst()
    {
        var east = new float[GfsGrid.Count];
        east[359] = 4;
        east[360] = 8;
        east[^1] = -12;
        var grid = new GfsGrid(default, default, east, east, east, east);
        grid.Sample(89.5, -.5, out var u, out _, out _, out _);
        Assert.Equal(3, u);
        grid.Sample(89.5, 359.5, out u, out _, out _, out _);
        Assert.Equal(3, u);
        grid.Sample(-90, -1, out u, out _, out _, out _);
        Assert.Equal(-12, u);
    }

    // Four single-group, constant fields with an unrelated message in between.
    private sealed class Archive(bool fullResponse = false, bool wrongTime = false) : HttpMessageHandler
    {
        private const string Index = """
            1:0:d=2026122118:PRMSL:mean sea level:12 hour fcst:
            2:209:d=2026122118:TMP:2 m above ground:12 hour fcst:
            3:418:d=2026122118:UGRD:80 m above ground:12 hour fcst:
            4:1000:d=2026122118:UGRD:10 m above ground:12 hour fcst:
            5:1209:d=2026122118:VGRD:10 m above ground:12 hour fcst:
            6:1418:d=2026122118:END
            """;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsolutePath;
            const string path = "/gfs.20261221/18/atmos/gfs.t18z.pgrb2.1p00.f012";
            if (url == path + ".idx") return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Index) });
            Assert.Equal(path, url);
            long start = Assert.Single(request.Headers.Range!.Ranges).From!.Value;
            Assert.Equal(start + 208, request.Headers.Range.Ranges.Single().To);
            byte[] data = start switch
            {
                0 => Constant(3, 1, 0, 100450),
                209 => Constant(0, 0, 2, 276.15f),
                1000 => Constant(2, 2, 10, -5),
                1209 => Constant(2, 3, 10, 7),
                _ => throw new InvalidDataException()
            };
            var content = new ByteArrayContent(data);
            content.Headers.ContentRange = new ContentRangeHeaderValue(start, start + 208, 1610);
            return Task.FromResult(new HttpResponseMessage(fullResponse ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content = content });
        }

        private byte[] Constant(byte category, byte parameter, byte level, float value)
        {
            byte[] data = new byte[209];
            "GRIB"u8.CopyTo(data);
            data[7] = 2;
            data[15] = 209;
            int at = 16;
            Span<byte> Section(byte tag, byte length)
            {
                var s = data.AsSpan(at, length);
                at += length;
                s[3] = length;
                s[4] = tag;
                return s;
            }
            var run = Section(1, 21);
            WriteUInt16BigEndian(run[12..], 2026);
            run[14] = 12; run[15] = 21; run[16] = 18;
            var grid = Section(3, 72);
            WriteInt32BigEndian(grid[6..], 65160);
            WriteInt32BigEndian(grid[30..], 360);
            WriteInt32BigEndian(grid[34..], 181);
            WriteInt32BigEndian(grid[46..], 90_000_000);
            WriteInt32BigEndian(grid[63..], 1_000_000);
            WriteInt32BigEndian(grid[67..], 1_000_000);
            var field = Section(4, 34);
            field[9] = category; field[10] = parameter;
            field[17] = 1; field[21] = wrongTime ? (byte)9 : (byte)12;
            field[22] = level == 0 ? (byte)101 : (byte)103;
            field[27] = level;
            var meta = Section(5, 49);
            WriteInt32BigEndian(meta[5..], 65160);
            meta[10] = 3;
            WriteSingleBigEndian(meta[11..], value);
            meta[21] = meta[34] = meta[47] = meta[48] = 1;
            WriteInt32BigEndian(meta[42..], 65160);
            Section(6, 6)[5] = 255;
            Section(7, 7);
            "7777"u8.CopyTo(data.AsSpan(at));
            return data;
        }
    }

    [Fact]
    public async Task RequestedLocalHourUsesUtcCycleAndConvertsUnits()
    {
        var now = new DateTimeOffset(2026, 12, 22, 7, 00, 0, TimeSpan.FromHours(2));
        using var client = new HttpClient(new Archive());
        var grid = await GfsGrid.Fetch(now, default, client, now);
        Assert.Equal(now.AddHours(1), grid.Valid);
        Assert.Equal(grid.Valid.AddHours(-12), grid.Run);
        grid.Sample(59, 18, out var u, out var v, out var c, out var hPa);
        Assert.Equal((-5f, 7f, 3f, 1004.5f), (u, v, c, hPa));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RejectsIgnoredRangesAndWrongLeadTime(bool full, bool wrongTime)
    {
        var now = new DateTimeOffset(2026, 12, 22, 5, 0, 0, TimeSpan.Zero);
        using var client = new HttpClient(new Archive(full, wrongTime));
        await Assert.ThrowsAsync<IOException>(() => GfsGrid.Fetch(now, default, client, now));
    }
}
