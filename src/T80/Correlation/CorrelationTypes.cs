namespace T80.Correlation;

internal readonly record struct Fingerprint(ulong Tokens, ulong Shape, ulong Context, ulong Names);
internal sealed record SourcePoint(string Path, int Line, string Text, Fingerprint Print);
internal sealed record Gap(int X, int Y, int Support);
