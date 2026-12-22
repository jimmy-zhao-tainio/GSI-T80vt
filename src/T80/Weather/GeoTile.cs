using System.IO.Compression;
using System.Numerics;

namespace T80.Weather;

// Public domain Natural Earth vectors. See tools/weather-map.py. The
// embedded file contains three independent simplifications in 10° tiles.
internal sealed class GeoTile
{
    internal enum Layer : byte { Coast, Lake, Border, River, Region }
    internal readonly record struct Town(float Latitude, float Longitude, string Name, byte Rank = 0);
    internal readonly record struct Vertex(Vector3 Position, bool Draw);
    internal sealed record Path(Layer Kind, Vertex[] Points);

    private const double Radians = Math.PI / 180;
    internal readonly Vector3 Center;
    private readonly Lazy<Path[]> paths;
    internal Path[] Paths => paths.Value;

    private GeoTile(BinaryReader reader)
    {
        int lon = reader.ReadInt16(), lat = reader.ReadInt16();
        Center = WeatherMap.Sphere((lat + 5) * Radians, (lon + 5) * Radians);
        int count = reader.ReadUInt16();
        var packed = reader.ReadBytes(reader.ReadInt32());
        paths = new(() => Decode(lon, lat, count, packed));
    }

    private static Path[] Decode(int lon, int lat, int count, byte[] packed)
    {
        using var reader = new BinaryReader(new MemoryStream(packed, writable: false));
        var paths = new Path[count];
        for (int i = 0; i < count; i++)
        {
            var kind = (Layer)reader.ReadByte();
            var points = new Vertex[reader.ReadUInt16()];
            int x = 0, y = 0;
            for (int j = 0; j < points.Length; j++)
            {
                int dx = reader.ReadInt16(), dy = reader.ReadInt16();
                x += dx;
                y += dy;
                bool edge = dx == 0 && x is 0 or 20000 || dy == 0 && y is 0 or 20000;
                var point = WeatherMap.Sphere((lat + y / 2000d) * Radians, (lon + x / 2000d) * Radians);
                points[j] = new(point, !edge || kind >= Layer.Border);
            }
            paths[i] = new(kind, points);
        }
        return paths;
    }

    private static readonly Lazy<(GeoTile[][] Levels, Town[] Places)> World = new(Read);
    internal static GeoTile[] ForScale(double radius) =>
        World.Value.Levels[radius < 820 ? 0 : radius < 3600 ? 1 : 2];

    internal static ReadOnlySpan<Town> Places => World.Value.Places;

    private static (GeoTile[][], Town[]) Read()
    {
        using var stream = typeof(GeoTile).Assembly.GetManifestResourceStream("Weather.geo.gz")!;
        using var reader = new BinaryReader(new GZipStream(stream, CompressionMode.Decompress));
        var places = new Town[reader.ReadUInt16()];
        for (int i = 0; i < places.Length; i++)
            places[i] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadString());
        var levels = new GeoTile[3][];
        for (int k = 0; k < levels.Length; k++)
        {
            var tiles = levels[k] = new GeoTile[reader.ReadUInt16()];
            for (int i = 0; i < tiles.Length; i++) tiles[i] = new GeoTile(reader);
        }
        return (levels, places);
    }

    // GeoNames cities500, CC BY 4.0, processed by tools/weather-places.py.
    // Decode the 2-degree tiles on demand. A tile's entries are in descending
    // population rank, so regional views can skip all the small settlements.
    private sealed record SettlementTile(Vector3 Center, Lazy<Town[]> Points);
    private static readonly Lazy<SettlementTile[]> Settlements = new(ReadPlaces);

    private static SettlementTile[] ReadPlaces()
    {
        using var stream = typeof(GeoTile).Assembly.GetManifestResourceStream("Weather.places.gz")!;
        using var reader = new BinaryReader(new GZipStream(stream, CompressionMode.Decompress));
        var tiles = new SettlementTile[reader.ReadUInt16()];
        for (int i = 0; i < tiles.Length; i++)
        {
            int lon = reader.ReadSByte() * 2, lat = reader.ReadSByte() * 2;
            var center = WeatherMap.Sphere((lat + 1) * Radians, (lon + 1) * Radians);
            byte[] data = reader.ReadBytes(reader.ReadInt32());
            tiles[i] = new(center, new(() => DecodePlaces(lat, lon, data)));
        }
        return tiles;
    }

    private static Town[] DecodePlaces(int lat, int lon, byte[] data)
    {
        using var reader = new BinaryReader(new MemoryStream(data, writable: false),
            System.Text.CodePagesEncodingProvider.Instance.GetEncoding(437)!);
        var towns = new List<Town>();
        while (reader.BaseStream.Position < data.Length)
        {
            float x = lon + reader.ReadUInt16() / 32767f, y = lat + reader.ReadUInt16() / 32767f;
            byte rank = reader.ReadByte();
            towns.Add(new(y, x, reader.ReadString(), rank));
        }
        return [.. towns];
    }

    internal static void LocalPlaces(Vector3 center, double extent, int minimumRank, List<Town> result)
    {
        result.Clear();
        double edge = Math.Cos(Math.Min(Math.PI, extent + 1.5 * Radians));
        foreach (var tile in Settlements.Value)
        {
            if (Vector3.Dot(center, tile.Center) < edge) continue;
            foreach (var point in tile.Points.Value)
            {
                if (point.Rank < minimumRank) break;
                result.Add(point);
            }
        }
        // Keep tie breaks geographic, independent of the current pixel grid.
        result.Sort(static (a, b) =>
        {
            int byRank = b.Rank.CompareTo(a.Rank);
            if (byRank != 0) return byRank;
            int byLat = a.Latitude.CompareTo(b.Latitude);
            return byLat != 0 ? byLat : a.Longitude.CompareTo(b.Longitude);
        });
    }
}
