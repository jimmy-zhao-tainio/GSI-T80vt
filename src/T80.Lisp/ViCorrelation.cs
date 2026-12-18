using DotCL;
using T80.Correlation;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class ViCorrelation
{
    internal static Recipe Read(object?[] args)
    {
        if (args is not [_, string x, string y, var threshold, var background, var gain, var whitespace,
                var comments, var locals, var literals, ..] ||
            string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y))
            throw new ArgumentException("Expected two nonempty source paths.");
        var normalize = new Normalization(whitespace != null, comments != null, locals != null, literals != null);
        int support = Natural(threshold);
        if (support == 0) throw new ArgumentException("Support must be positive.");
        if (gain is not (double or float or int or long) ||
            Convert.ToDouble(gain) is not (>= Recipe.MinimumGain and <= Recipe.MaximumGain))
            throw new ArgumentException("Expected gain from -24 to +36 dB.");
        var weights = args[10..] switch
        {
            [LispFunction fn] => new Weights(0, 0, 0, 0, Sample(fn)),
            [var t, var s, var c, var n] => new Weights(Natural(t), Natural(s), Natural(c), Natural(n)),
            _ => throw new ArgumentException("Expected four weights or a comparison function.")
        };
        if (weights == default) throw new ArgumentException("At least one weight must be positive.");
        return new Recipe(x, y, normalize, weights, support, background != null, Convert.ToDouble(gain));
    }

    private static int Natural(object? value) => value switch
    {
        int i when i is >= 0 and <= 1_000_000 => i,
        long n when n is >= 0 and <= 1_000_000 => (int)n,
        _ => throw new ArgumentException("Expected an integer between 0 and 1000000.")
    };

    // 9^4 samples. The worker does this once per request. A redraw can
    // then evaluate millions of pairs without invoking a closure per dot.
    private static byte[] Sample(LispFunction fn)
    {
        var table = new byte[9 * 9 * 9 * 9];
        for (int i = 0; i < table.Length; i++)
        {
            object? value = ToClr(DotclHost.Call("funcall", fn,
                (i / 729) / 8d, (i / 81 % 9) / 8d, (i / 9 % 9) / 8d, (i % 9) / 8d));
            if (value is not (double or float or int or long) || Convert.ToDouble(value) is not (>= 0 and <= 1))
                throw new ArgumentException("A comparison must return a real score from 0 to 1.");
            table[i] = (byte)Math.Round(Convert.ToDouble(value) * 255);
        }
        return table;
    }
}
