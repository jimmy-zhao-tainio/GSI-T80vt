using System.Numerics;
using System.Runtime.InteropServices;

namespace T80.Correlation;

// The scaled software view, single-coordinate readout and headless scanner
// share the exact same channel arithmetic and lookup table.
internal static class CorrelationKernel
{
    // Three RGBA32UI texels: four 64-bit masks, then four population counts.
    // The sentinel must remain distinct from an in-bounds empty line.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Sample(Fingerprint Bits, int Tokens, int Shape, int Context, int Names)
    {
        internal Sample(Fingerprint b) : this(b, BitOperations.PopCount(b.Tokens), BitOperations.PopCount(b.Shape),
            BitOperations.PopCount(b.Context), BitOperations.PopCount(b.Names)) { }
        internal static readonly Sample Outside = new(default, -1, 0, 0, 0);
    }

    // D = 2 * intersection / (count A + count B). A pair of absent
    // features contributes no evidence to the weighted mean.
    internal static float Compare(in Sample a, in Sample b, in Weights w)
    {
        int t = BitOperations.PopCount(a.Bits.Tokens & b.Bits.Tokens), dt = a.Tokens + b.Tokens;
        int s = BitOperations.PopCount(a.Bits.Shape & b.Bits.Shape), ds = a.Shape + b.Shape;
        int c = BitOperations.PopCount(a.Bits.Context & b.Bits.Context), dc = a.Context + b.Context;
        int n = BitOperations.PopCount(a.Bits.Names & b.Bits.Names), dn = a.Names + b.Names;
        if (w.Table is { } table)
        {
            // Round Dice * 8 to nearest, ties up, without a floating-point boundary.
            static int Bin(int matched, int count) => count == 0 ? 8 : (16 * matched + count / 2) / count;
            int index = ((Bin(t, dt) * 9 + Bin(s, ds)) * 9 + Bin(c, dc)) * 9 + Bin(n, dn);
            return table[index] / 255f;
        }
        float weight = 0, sum = 0;
        void Add(int matched, int count, int channel)
        {
            if (count == 0 || channel == 0) return;
            weight += channel;
            sum += channel * (2f * matched / count);
        }
        Add(t, dt, w.Tokens);
        Add(s, ds, w.Shape);
        Add(c, dc, w.Context);
        Add(n, dn, w.Names);
        return weight == 0 ? 1f : sum / weight;
    }
}
