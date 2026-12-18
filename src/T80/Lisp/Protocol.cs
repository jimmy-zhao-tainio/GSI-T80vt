namespace T80.Lisp;

// Only values cross the process boundary. A handle denotes a retained result
// in one Lisp image. A panel contains nothing the terminal can execute.
internal sealed record Panel(string Kind, string[]? Lines = null, Panel[]? Children = null,
    int Width = 0, int Height = 0, byte[]? Pixels = null, string Name = "");

internal sealed record Request(string Op, string Source = "", int Handle = 0, string Key = "",
    int X = 0, int Y = 0, string Part = "", string Directory = "", ViContext? Editor = null);

// Offsets are measured in the LF-normalized source. Each splice addresses
// the result of earlier splices in the same invocation.
internal sealed record ViContext(string? Text, int Id, string? File, int Point, int Start, int End,
    bool Region, int Count, string Argument, bool Modified, bool Wrap);
internal sealed record ViSplice(int Start, int End, string Text);
internal sealed record ViUpdate(ViSplice[] Changes, int? Point, int? Mark, string? Status, string? Message, bool? Wrap,
    Correlation.Recipe? Correlation = null);

internal sealed record ViBinding(bool Command, string Key, string? Action);

internal sealed record Reply(string Value = "", Panel? View = null, int Handle = 0, string? Error = null,
    int Offset = 0, int End = 0, string[]? Bindings = null, string? Replacement = null,
    ViBinding[]? Vi = null, ViUpdate? Editor = null);
