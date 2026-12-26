using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace T80.Acoustics;

internal static class StudioAudio
{
    // One selected channel, in original sample order. Bound allocations before
    // trusting a data chunk in a user-supplied recording.
    private const int MaxFrames = 1 << 24;

    internal static int Clock(string path) => ReadCore(path,0,true,out _).Rate;
    internal static (double[] Samples, int Rate) Read(string path, int channel = 0) => ReadCore(path,channel,false,out _);

    // Earlier MIST files use the original 20 Hz reference and have no tag.
    internal static (double[] Samples, int Rate, int StartHz) ReadSweep(string path)
    {
        var (samples, rate) = ReadCore(path, 0, false, out int? startHz);
        return (samples, rate, startHz ?? 20);
    }

    private static (double[] Samples, int Rate) ReadCore(string path,int channel,bool headerOnly,out int? sweepStartHz)
    {
        sweepStartHz = null;
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        string Tag() => Encoding.ASCII.GetString(reader.ReadBytes(4));
        if (file.Length < 12 || Tag() != "RIFF" || reader.ReadUInt32() != file.Length - 8 || Tag() != "WAVE")
            throw new InvalidDataException("Expected a complete RIFF WAVE file.");

        int format = 0, rate = 0, channels = 0, bits = 0, stride = 0, count = 0;
        long offset = 0;
        while (file.Position < file.Length)
        {
            if (file.Length - file.Position < 8) throw new InvalidDataException("Truncated WAV chunk header.");
            string tag = Tag();
            uint size = reader.ReadUInt32();
            long next = file.Position + size + (size & 1);
            if (next > file.Length) throw new InvalidDataException("Truncated WAV chunk.");
            if (tag == "fmt ")
            {
                if (format != 0 || size is not (16 or 18 or 40))
                    throw new InvalidDataException("Expected one WAV format.");
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                uint bytesPerSecond = reader.ReadUInt32();
                stride = reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (channels is not (1 or 2)) throw new InvalidDataException("Expected mono or stereo WAV.");
                if (size > 16 && reader.ReadUInt16() != size - 18)
                    throw new InvalidDataException("Invalid WAV format extension.");
                if (size == 40)
                {
                    int validBits = reader.ReadUInt16();
                    uint mask = reader.ReadUInt32();
                    if (format != 0xfffe || validBits <= 0 || validBits > bits ||
                        (mask != 0 && BitOperations.PopCount(mask) != channels))
                        throw new InvalidDataException("Invalid extensible WAV format.");
                    // PCM with fewer valid bits uses the high bits of the container.
                    var subtype = new Guid(reader.ReadBytes(16));
                    format = subtype == new Guid("00000001-0000-0010-8000-00aa00389b71") ? 1 :
                             subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") && validBits == 32 ? 3 : 0;
                }
                if ((format, bits) is not ((1, 16 or 24 or 32) or (3, 32)))
                    throw new InvalidDataException("Expected PCM16/24/32 or float32 WAV.");
                if (rate <= 0 || stride != channels * (bits / 8) || bytesPerSecond != (long)rate * stride)
                    throw new InvalidDataException("Inconsistent WAV sample clock or alignment.");
            }
            else if (tag == "T80S")
            {
                if (sweepStartHz != null || size != 8 || reader.ReadInt32() != 1)
                    throw new InvalidDataException("Invalid T80 sweep reference.");
                sweepStartHz = reader.ReadInt32();
                if (sweepStartHz is not (10 or 20))
                    throw new InvalidDataException("Unknown T80 sweep start frequency.");
            }
            else if (tag == "data")
            {
                if (stride == 0 || offset != 0 || size == 0 || size % stride != 0)
                    throw new InvalidDataException("Expected one complete WAV data chunk after the format.");
                if (size / stride > MaxFrames) throw new InvalidDataException($"WAV exceeds {MaxFrames} frames.");
                offset = file.Position;
                count = (int)(size / stride);
            }
            file.Position = next;
        }
        if (offset == 0) throw new InvalidDataException("Missing WAV data.");
        if ((uint)channel >= channels) throw new ArgumentOutOfRangeException(nameof(channel));

        if (headerOnly) return ([],rate);
        file.Position = offset;
        var samples = new double[count];
        Span<byte> block = stackalloc byte[4096];
        for (int first = 0; first < count;)
        {
            int frames = Math.Min(block.Length / stride, count - first);
            file.ReadExactly(block[..(frames * stride)]);
            for (int i = 0; i < frames; i++)
            {
                var value = block[(i * stride + channel * (bits / 8))..];
                double sample = bits switch
                {
                    16 => BinaryPrimitives.ReadInt16LittleEndian(value) / 32768d,
                    24 => (BinaryPrimitives.ReadUInt16LittleEndian(value) + ((sbyte)value[2] << 16)) / 8388608d,
                    32 when format == 3 => BinaryPrimitives.ReadSingleLittleEndian(value),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(value) / 2147483648d
                };
                if (!double.IsFinite(sample)) throw new InvalidDataException($"Non-finite WAV sample at frame {first + i}.");
                samples[first + i] = sample;
            }
            first += frames;
        }
        return (samples, rate);
    }

    internal static void Save(string path, int rate, double[] left, double[]? right = null, int? sweepStartHz = null)
    {
        if (sweepStartHz is not (null or 10 or 20)) throw new ArgumentOutOfRangeException(nameof(sweepStartHz));
        short channels = (short)(right == null ? 1 : 2);
        short stride = (short)(4 * channels);
        if (rate <= 0 || rate > int.MaxValue / stride) throw new ArgumentOutOfRangeException(nameof(rate));
        if (left.Length == 0 || (right != null && left.Length != right.Length) || left.Length > MaxFrames)
            throw new ArgumentException($"Expected one or two equal channels of 1 to {MaxFrames} frames.");
        for (int i = 0; i < left.Length; i++)
            if (!float.IsFinite((float)left[i]) || (right != null && !float.IsFinite((float)right[i])))
                throw new InvalidDataException($"Pressure outside float32 range at frame {i}.");

        // WAVEFORMATEX, IEEE float. The fact chunk counts frames, not scalars.
        // Leave signed pressure in the caller's units, including magnitudes > 1.
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8);
        writer.Write(50 + stride * left.Length + (sweepStartHz.HasValue ? 16 : 0));
        writer.Write("WAVEfmt "u8);
        writer.Write(18);
        writer.Write((short)3);
        writer.Write(channels);
        writer.Write(rate);
        writer.Write(rate * stride);
        writer.Write(stride);
        writer.Write((short)32);
        writer.Write((short)0);
        writer.Write("fact"u8);
        writer.Write(4);
        writer.Write(left.Length);
        if (sweepStartHz is int startHz)
        {
            writer.Write("T80S"u8);
            writer.Write(8);
            writer.Write(1); // six-second logarithmic sweep, version 1
            writer.Write(startHz);
        }
        writer.Write("data"u8);
        writer.Write(stride * left.Length);
        for (int i = 0; i < left.Length; i++)
        {
            writer.Write((float)left[i]);
            if (right != null) writer.Write((float)right[i]);
        }
    }

    // Discrete causal convolution. Kernel index zero is time zero. No window,
    // circular wrap, resampling, or additional sample-interval multiplier.
    internal static double[] Convolve(double[] samples, double[] kernel, int length, CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var output = new double[length];
        if (kernel.Length > samples.Length) (samples, kernel) = (kernel, samples);
        var x = samples.AsSpan(0, Math.Min(length, samples.Length)).TrimStart(0d);
        var h = kernel.AsSpan(0, Math.Min(length, kernel.Length)).TrimStart(0d);
        int start = Math.Min(length, samples.Length) - x.Length + (Math.Min(length, kernel.Length) - h.Length);
        if (start >= length || x.IsEmpty || h.IsEmpty) return output;
        x = x[..Math.Min(length - start, x.Length)].TrimEnd(0d);
        h = h[..Math.Min(length - start, h.Length)].TrimEnd(0d);
        if (x.IsEmpty || h.IsEmpty) return output;

        // Limit scratch even for long recordings. A ten-second 48 kHz kernel
        // fits in a single partition.
        const int partition = 1 << 19;
        for (int i = 0; i < h.Length; i += partition)
            Add(x, h.Slice(i, Math.Min(partition, h.Length - i)), output.AsSpan(start + i), token);
        return output;
    }

    private static void Add(ReadOnlySpan<double> x, ReadOnlySpan<double> h, Span<double> output, CancellationToken token)
    {
        if (h.Length <= 64)
        {
            for (int j = 0; j < h.Length; j++)
            {
                token.ThrowIfCancellationRequested();
                if (h[j] == 0) continue;
                int count = Math.Min(x.Length, output.Length - j);
                for (int i = 0; i < count; i++) output[j + i] += x[i] * h[j];
            }
            return;
        }

        // Overlap-add. Every block and its entire tail fit the transform.
        int n = (int)BitOperations.RoundUpToPowerOf2((uint)(2 * h.Length));
        var roots = new Complex[n / 2];
        for (int i = 0; i < roots.Length; i++)
            roots[i] = Complex.FromPolarCoordinates(1, -Math.Tau * i / n);
        var filter = new Complex[n];
        for (int i = 0; i < h.Length; i++) filter[i] = h[i];
        Forward(filter, roots);
        var block = new Complex[n];
        int hop = n - h.Length + 1;
        for (int start = 0; start < Math.Min(x.Length, output.Length); start += hop)
        {
            token.ThrowIfCancellationRequested();
            int frames = Math.Min(hop, Math.Min(x.Length, output.Length) - start);
            for (int i = 0; i < frames; i++) block[i] = x[start + i];
            Array.Clear(block, frames, n - frames);
            Forward(block, roots);
            for (int i = 0; i < n; i++) block[i] = Complex.Conjugate(block[i] * filter[i]);
            Forward(block, roots);
            int count = Math.Min(output.Length - start, frames + h.Length - 1);
            for (int i = 0; i < count; i++) output[start + i] += block[i].Real / n;
        }
    }

    private static void Forward(Complex[] data, Complex[] roots)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int half = 1; half < n; half *= 2)
        {
            int stride = n / (2 * half);
            for (int start = 0; start < n; start += 2 * half)
                for (int j = 0; j < half; j++)
                {
                    int i = start + j;
                    Complex even = data[i], odd = data[i + half] * roots[j * stride];
                    data[i] = even + odd;
                    data[i + half] = even - odd;
                }
        }
    }
}
