using System.Text;
using DotCL;

namespace T80.Lisp;

// Keep the original sample clock, leading silence and gain for impulse comparisons.
internal static class WaveInput
{
    internal static LispVector Read(string path)
    {
        using var file = File.OpenRead(path);
        using var wave = new BinaryReader(file);
        string Tag() => Encoding.ASCII.GetString(wave.ReadBytes(4));
        if (file.Length < 12 || Tag() != "RIFF" || wave.ReadUInt32() != file.Length - 8 || Tag() != "WAVE")
            throw new InvalidDataException("Expected a complete RIFF WAVE file.");

        int format = 0, rate = 0, bits = 0;
        long offset = 0;
        uint length = 0;
        while (file.Position < file.Length)
        {
            if (file.Length - file.Position < 8) throw new InvalidDataException("Truncated WAV chunk header.");
            string tag = Tag();
            uint size = wave.ReadUInt32();
            long next = file.Position + size + (size & 1);
            if (next > file.Length) throw new InvalidDataException("Truncated WAV chunk.");
            if (tag == "fmt ")
            {
                if (format != 0 || size is not (16 or 18 or 40))
                    throw new InvalidDataException("Expected one WAV format.");
                format = wave.ReadUInt16();
                if (wave.ReadUInt16() != 1) throw new InvalidDataException("Expected a mono WAV file.");
                rate = wave.ReadInt32();
                uint bytesPerSecond = wave.ReadUInt32();
                int stride = wave.ReadUInt16();
                bits = wave.ReadUInt16();
                // WAVEFORMATEX.cbSize counts bytes after the field itself.
                if (size > 16 && wave.ReadUInt16() != size - 18)
                    throw new InvalidDataException("Invalid WAV format extension.");
                if (size == 40)
                {
                    if (format != 0xfffe || wave.ReadUInt16() != bits ||
                        System.Numerics.BitOperations.PopCount(wave.ReadUInt32()) > 1)
                        throw new InvalidDataException("Expected one full-precision WAV channel.");
                    var subtype = new Guid(wave.ReadBytes(16));
                    format = subtype == new Guid("00000001-0000-0010-8000-00aa00389b71") ? 1 :
                             subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") ? 3 : 0;
                }
                if ((format, bits) is not ((1, 16 or 24 or 32) or (3, 32)))
                    throw new InvalidDataException("Expected PCM16/24/32 or float32 WAV.");
                if (rate < 1 || stride != bits / 8 || bytesPerSecond != (long)rate * stride)
                    throw new InvalidDataException("Inconsistent WAV sample clock or alignment.");
            }
            else if (tag == "data")
            {
                if (format == 0 || offset != 0 || size == 0 || size % (bits / 8) != 0)
                    throw new InvalidDataException("Expected one complete WAV data chunk after the format.");
                offset = file.Position;
                length = size;
            }
            file.Position = next;
        }
        if (offset == 0) throw new InvalidDataException("Missing WAV data.");
        int count = (int)(length / (bits / 8));
        if (count > Numerics.Limit) throw new InvalidDataException($"WAV exceeds {Numerics.Limit} samples.");

        file.Position = offset;
        var samples = new LispObject[count];
        for (int i = 0; i < count; i++)
        {
            double sample = bits switch
            {
                16 => wave.ReadInt16() / 32768d,
                24 => (wave.ReadUInt16() + (wave.ReadSByte() << 16)) / 8388608d,
                32 when format == 3 => wave.ReadSingle(),
                _ => wave.ReadInt32() / 2147483648d
            };
            if (!double.IsFinite(sample)) throw new InvalidDataException($"Non-finite WAV sample at index {i}.");
            samples[i] = new DoubleFloat(sample);
        }
        return new LispVector([Fixnum.Make(rate), new LispVector(samples)]);
    }
}
