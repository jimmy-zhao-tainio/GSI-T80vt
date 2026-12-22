using static System.Buffers.Binary.BinaryPrimitives;

namespace T80.Weather;

// Focused GRIB edition 2 reader for GFS pgrb2.1p00. Validate each message
// against the requested field and time, including the grid's scan order.
internal static class GfsPacking
{
    private static void Require(bool valid)
    {
        if (!valid) throw new IOException("Unexpected GFS field format.");
    }

    private static ReadOnlySpan<byte> Section(ref ReadOnlySpan<byte> data, int number, int min)
    {
        Require(data.Length >= 5);
        int size = ReadInt32BigEndian(data);
        Require(data[4] == number && size >= min && size <= data.Length);
        var section = data[..size];
        data = data[size..];
        return section;
    }

    internal static float[] Decode(ReadOnlySpan<byte> data, DateTimeOffset run, int lead,
        byte category, byte parameter, int level)
    {
        Require(data.Length >= 16 && data.StartsWith("GRIB"u8) && data[6] == 0 && data[7] == 2 &&
            ReadInt64BigEndian(data[8..]) == data.Length);
        data = data[16..];
        var id = Section(ref data, 1, 21);
        Require(ReadUInt16BigEndian(id[12..]) == run.Year && id[14] == run.Month && id[15] == run.Day &&
            id[16] == run.Hour && id[17] == 0 && id[18] == 0);
        var grid = Section(ref data, 3, 72);
        Require(ReadUInt16BigEndian(grid[12..]) == 0 && ReadInt32BigEndian(grid[6..]) == GfsGrid.Count &&
            ReadInt32BigEndian(grid[30..]) == GfsGrid.Width && ReadInt32BigEndian(grid[34..]) == GfsGrid.Height &&
            ReadInt32BigEndian(grid[46..]) == 90_000_000 && ReadInt32BigEndian(grid[50..]) == 0 &&
            ReadInt32BigEndian(grid[63..]) == 1_000_000 && ReadInt32BigEndian(grid[67..]) == 1_000_000 &&
            grid[71] == 0);
        var field = Section(ref data, 4, 34);
        Require(ReadUInt16BigEndian(field[7..]) == 0 && field[9] == category && field[10] == parameter &&
            field[17] == 1 && ReadInt32BigEndian(field[18..]) == lead && field[22] == (level == 0 ? 101 : 103) &&
            field[23] == 0 && ReadInt32BigEndian(field[24..]) == level);
        var packing = Section(ref data, 5, 49);
        Require(ReadInt32BigEndian(packing[5..]) == GfsGrid.Count);
        Require(Section(ref data, 6, 6)[5] == 255);
        var payload = Section(ref data, 7, 5)[5..];
        Require(data.SequenceEqual("7777"u8));
        return Unpack(packing, payload, GfsGrid.Count);
    }

    // WMO templates 5.3 and 7.3. All signed integers use sign-magnitude.
    private static int Signed(int value, int sign) => (value & sign) == 0 ? value : sign - value;

    internal static float[] Unpack(ReadOnlySpan<byte> meta, ReadOnlySpan<byte> payload, int count)
    {
        Require(meta.Length >= 49 && ReadUInt16BigEndian(meta[9..]) == 3 && meta[21] == 1 && meta[22] == 0);
        double basis = ReadSingleBigEndian(meta[11..]);
        double unit = Math.ScaleB(1, Signed(ReadUInt16BigEndian(meta[15..]), 0x8000));
        double scale = Math.Pow(10, -Signed(ReadUInt16BigEndian(meta[17..]), 0x8000));
        int groups = ReadInt32BigEndian(meta[31..]), order = meta[47], bits = 8 * meta[48];
        Require(groups > 0 && groups <= count && count <= GfsGrid.Count && order is 1 or 2 &&
            bits is >= 8 and <= 24 && count >= order);

        var reader = new Bits(payload);
        int first = reader.Take(bits), second = order == 2 ? reader.Take(bits) : 0;
        int minimum = Signed(reader.Take(bits), 1 << (bits - 1));
        var refs = reader.Block(groups, meta[19]);
        var widths = reader.Block(groups, meta[36]);
        var lengths = reader.Block(groups, meta[46]);
        var result = new float[count];
        int n = 0;
        long before = 0, last = 0;
        for (int i = 0; i < groups; ++i)
        {
            int width = widths[i] + meta[35];
            long length = i == groups - 1 ? ReadUInt32BigEndian(meta[42..]) :
                ReadUInt32BigEndian(meta[37..]) + (long)lengths[i] * meta[41];
            Require(length > 0 && length <= count - n);
            for (int j = 0; j < length; j++, n++)
            {
                // Initial values are supplied in the descriptors. The first
                // one or two packed values are placeholders, still consumed.
                long diff = (long)refs[i] + reader.Take(width) + minimum;
                long x = n < order ? (n == 0 ? first : second) :
                    last + diff + (order == 2 ? last - before : 0);
                (before, last) = (last, x);
                float value = (float)((basis + x * unit) * scale);
                Require(float.IsFinite(value));
                result[n] = value;
            }
        }
        Require(n == count && reader.AtEnd);
        return result;
    }

    private ref struct Bits(ReadOnlySpan<byte> source)
    {
        private readonly ReadOnlySpan<byte> data = source;
        private int at;
        internal readonly bool AtEnd => (at + 7) / 8 == data.Length;

        internal int Take(int width)
        {
            Require(width is >= 0 and <= 30 && at + width <= data.Length * 8);
            int value = 0;
            while (width > 0)
            {
                int available = 8 - (at & 7), use = Math.Min(width, available);
                value = (value << use) | ((data[at >> 3] >> (available - use)) & ((1 << use) - 1));
                at += use;
                width -= use;
            }
            return value;
        }

        internal int[] Block(int n, int width)
        {
            var values = new int[n];
            for (int i = 0; i < n; ++i) values[i] = Take(width);
            at = (at + 7) & ~7;
            return values;
        }
    }
}
