using static DotCL.DotclHost;

namespace T80.Lisp;

// Only the worker's own precompiled libraries enter the image here.
// User forms and scripts always use the running Lisp compiler.
internal static class LispLibrary
{
    internal static void Load(string name)
    {
        using var stream = typeof(LispLibrary).Assembly.GetManifestResourceStream(name + ".fasl")
            ?? throw new InvalidDataException($"Missing Lisp library {name}.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        LoadCore(code);
    }
}
