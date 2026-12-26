using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace T80.Acoustics;

// Bump the tag when the path, material or interpolation rules change.
// The caller supplies the canonical scene and clock, never the driving audio.
internal static class StudioCache
{
    private static ReadOnlySpan<byte> Version => "T80MIST1"u8;

    internal static string Key(byte[] spec)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Version);
        hash.AppendData(spec);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static StudioTake[] Resolve(string? directory, byte[] spec, int sources, int frames,
        Func<StudioTake[]> compute, out bool reused)
    {
        reused = false;
        if (sources <= 0 || frames <= 0) throw new ArgumentException("Expected positive MIST dimensions.");
        StudioTake[] Build()
        {
            var takes = compute();
            if (takes.Length != sources || takes.Any(t => t.Left.Length != frames || t.Right.Length != frames ||
                !Finite(t.Left) || !Finite(t.Right)))
                throw new InvalidDataException("Invalid MIST transfer dimensions or non-finite response.");
            return takes;
        }

        if (directory == null) return Build();
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("MIST cache requires little-endian doubles.");
        string key = Key(spec);
        string folder = Directory.CreateDirectory(directory).FullName;
        string path = Path.Combine(folder, key + ".mist");
        var header = Header(key, sources, frames);

        if (File.Exists(path))
        {
            reused = true;
            return Read(path, header, sources, frames);
        }

        var result = Build();
        string temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                void Put(ReadOnlySpan<byte> data)
                {
                    file.Write(data);
                    hash.AppendData(data);
                }
                Put(header);
                foreach (var take in result)
                {
                    Put(MemoryMarshal.AsBytes(take.Left.AsSpan()));
                    Put(MemoryMarshal.AsBytes(take.Right.AsSpan()));
                }
                file.Write(hash.GetHashAndReset());
                file.Flush(true);
            }

            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path))
            {
                // A concurrent compiler published first. Validate its entry too.
                reused = true;
                return Read(path, header, sources, frames);
            }
            return result;
        }
        finally { File.Delete(temp); }
    }

    private static byte[] Header(string key, int sources, int frames)
    {
        var header = new byte[48];
        Version.CopyTo(header);
        Convert.FromHexString(key).CopyTo(header, 8);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), sources);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(44), frames);
        return header;
    }

    internal static bool Verified(string directory, byte[] spec, int sources, int frames)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("MIST cache requires little-endian doubles.");
        string key = Key(spec);
        string path = Path.Combine(directory, key + ".mist");
        if (!File.Exists(path)) return false;
        _ = Read(path, Header(key, sources, frames), sources, frames);
        return true;
    }

    private static bool Finite(double[] samples)
    {
        foreach (double x in samples) if (!double.IsFinite(x)) return false;
        return true;
    }

    private static StudioTake[] Read(string path, byte[] header, int sources, int frames)
    {
        InvalidDataException Corrupt() => new($"Invalid MIST cache entry. Remove to recompute: {path}");
        using var file = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Only allocate from the requested dimensions, never from the file.
        if (file.Length != checked(header.Length + 16L * sources * frames + SHA256.HashSizeInBytes)) throw Corrupt();
        Span<byte> actual = stackalloc byte[header.Length];
        file.ReadExactly(actual);
        if (!actual.SequenceEqual(header)) throw Corrupt();
        hash.AppendData(actual);
        double[] Channel()
        {
            var samples = new double[frames];
            var bytes = MemoryMarshal.AsBytes(samples.AsSpan());
            file.ReadExactly(bytes);
            hash.AppendData(bytes);
            if (!Finite(samples)) throw Corrupt();
            return samples;
        }
        var result = new StudioTake[sources];
        for (int i = 0; i < sources; i++) result[i] = new(Channel(), Channel());
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        file.ReadExactly(digest);
        if (!digest.SequenceEqual(hash.GetHashAndReset())) throw Corrupt();
        return result;
    }
}
