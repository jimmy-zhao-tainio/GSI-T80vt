namespace T80.Correlation;

// Only these values cross the Lisp boundary. A user function is sampled
// in its owning image, so neither the index nor a frame waits on Lisp.
internal readonly record struct Weights(int Tokens, int Shape, int Context, int Names, byte[]? Table = null)
{
    internal static readonly Weights Structure = new(3, 4, 5, 0);
}

internal sealed record Normalization(bool Whitespace = true, bool Comments = true,
    bool LocalIdentifiers = true, bool Literals = false);

internal sealed record Recipe(string X, string Y, Normalization Normalize, Weights Compare,
    int Support = 3, bool Background = false, double GainDb = 0)
{
    internal const double MinimumGain = -24, MaximumGain = 36;
    internal bool SameSource => string.Equals(X, Y, OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
