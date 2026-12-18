using System.Numerics;

namespace T80.Correlation;

// A zoomed-out pixel can span hundreds of lines. Use the local distribution
// of features there, so a resize does not replace a whole module with an
// unrelated sample. At line scale the original signatures are used verbatim.
internal sealed class FeatureScale
{
    internal readonly record struct Level(int Stride, Fingerprint[] Values);
    private readonly List<Level> levels = [];

    internal Level At(double step)
    {
        int i = 0;
        while (i + 1 < levels.Count && step >= levels[i + 1].Stride) i++;
        return levels[i];
    }

    private static void Count(Span<int> counts, Fingerprint f)
    {
        static void Bits(Span<int> into, ulong mask)
        {
            for (; mask != 0; mask &= mask - 1) into[BitOperations.TrailingZeroCount(mask)]++;
        }
        Bits(counts, f.Tokens);
        Bits(counts[64..], f.Shape);
        Bits(counts[128..], f.Context);
        Bits(counts[192..], f.Names);
    }

    // One representative bit per lane. Prefer features common in this
    // interval but uncommon across the two input trees as a whole.
    private static ulong Select(ReadOnlySpan<int> local, int length, ReadOnlySpan<int> all, int total)
    {
        ulong result = 0;
        for (int i = 0; i < 64; i += 8)
        {
            long best = long.MinValue;
            ulong bit = 0;
            for (int j = i; j < i + 8; j++)
            {
                if (local[j] == 0) continue;
                long score = (long)local[j] * total - (long)all[j] * length;
                if (score <= best) continue;
                bit = 1UL << j;
                best = score;
            }
            result |= bit;
        }
        return result;
    }

    private FeatureScale(SourcePoint[] points, int[] all, int total, CancellationToken token)
    {
        var raw = new Fingerprint[points.Length];
        for (int i = 0; i < raw.Length; i++) raw[i] = points[i].Print;
        levels.Add(new(1, raw));
        Span<int> local = stackalloc int[256];
        for (int stride = 4; stride <= points.Length / 64; stride *= 4)
        {
            var data = new Fingerprint[(points.Length + stride - 1) / stride];
            for (int box = 0; box < data.Length; box++)
            {
                token.ThrowIfCancellationRequested();
                local.Clear();
                int start = box * stride, end = Math.Min(start + stride, points.Length);
                for (int i = start; i < end; i++) Count(local, raw[i]);
                int n = end - start;
                data[box] = new(Select(local, n, all, total), Select(local[64..], n, all.AsSpan(64), total),
                    Select(local[128..], n, all.AsSpan(128), total), Select(local[192..], n, all.AsSpan(192), total));
            }
            levels.Add(new(stride, data));
        }
    }

    internal static (FeatureScale X, FeatureScale Y) Create(SourcePoint[] x, SourcePoint[] y, CancellationToken token)
    {
        int[] counts = new int[256];
        int total = 0;
        void Collect(SourcePoint[] points)
        {
            total += points.Length;
            foreach (var point in points)
            {
                token.ThrowIfCancellationRequested();
                Count(counts, point.Print);
            }
        }
        Collect(x);
        if (x != y) Collect(y);
        var first = new FeatureScale(x, counts, total, token);
        return (first, x == y ? first : new FeatureScale(y, counts, total, token));
    }
}
