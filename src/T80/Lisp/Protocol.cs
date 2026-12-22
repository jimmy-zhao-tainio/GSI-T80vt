namespace T80.Lisp;

// Only values cross the process boundary. A handle denotes a retained result
// in one Lisp image. A panel contains nothing the terminal can execute.
// Pipeline values stay literal. Null is distinct from the empty string.
// The first character of each present value identifies text, number or boolean.
internal sealed record InspectionData(string[] Columns, string?[][] Rows);
internal sealed record InspectionPlan(string Capture, InspectionData? Data = null,
    string? Group = null, string? Sum = null, string? Column = null, string? Sort = null,
    bool Descending = true, string Filter = "", bool Map = false, int Row = 1, int Inside = 0, bool Detail = false);

internal sealed record Panel(string Kind, string[]? Lines = null, Panel[]? Children = null,
    int Width = 0, int Height = 0, byte[]? Pixels = null, string Name = "", ScopeLayer[]? Layers = null,
    ScopeLabel[]? Labels = null, ScopeFill[]? Fills = null, NetworkScene? Network = null,
    InspectionPlan? Inspection = null);

// Stable ids survive additions and reordering. Links use indices in this snapshot.
internal sealed record NetworkScene(NetworkNode[] Nodes, NetworkLink[] Links, string Layout = "force", bool? Curved = null);
internal sealed record NetworkNode(string Id, string Label, string Group, float Weight);
internal readonly record struct NetworkLink(int From, int To, float Weight);

internal sealed record ScopeFill(float[] Vertices, float Ink, float? Alpha = null);

internal readonly record struct ScopeLabel(float X, float Y, string Text, int Align, int Ink, int Paper = 0);

// Flat, immutable paths in local coordinates. One opcode, its coordinates
// and normalized ink per primitive. Layer parameters stay separate so the
// display can change them without rebuilding or uploading the paths.
internal sealed record ScopeLayer(float[] Commands, float Intensity = 1, float Width = 1.25f,
    float[]? Transform = null, float Spin = 0, float PivotX = 0, float PivotY = 0, bool Reuse = false,
    Deflector[]? Deflect = null);

internal readonly record struct Deflector(float X, float Y, float Strength, float Spin, float PivotX, float PivotY);

internal static class ScopeCommand
{
    internal const int Line = 1, Dot = 2, Arc = 3, Cubic = 4;

    internal static int Length(float opcode) => opcode switch
    {
        Line => 6, Dot => 4, Arc => 7, Cubic => 10,
        _ => throw new InvalidDataException("Invalid scope command.")
    };
}

// The pipe carries strictly ordered replies. Keep only the preceding
// instrument's paths. A different handle, error, or non-visual reply
// forces the next scene to be self-contained. Batch output bypasses this.
internal sealed class ScopeWire
{
    private readonly List<float[]> paths = [];
    private int handle;

    internal Reply Encode(Reply reply) => Transfer(reply, true);
    internal Reply Decode(Reply reply) => Transfer(reply, false);

    private Reply Transfer(Reply reply, bool sending)
    {
        if (reply.Handle != handle || reply.Handle == 0) paths.Clear();
        handle = reply.Handle;
        int next = 0;
        var root = reply.View is { } view ? Visit(view) : null;
        if (next < paths.Count) paths.RemoveRange(next, paths.Count - next);
        return ReferenceEquals(root, reply.View) ? reply : reply with { View = root };

        Panel Visit(Panel panel)
        {
            if (panel.Children is { } children)
            {
                Panel[]? copy = null;
                for (int i = 0; i < children.Length; i++)
                {
                    var child = Visit(children[i]);
                    if (!ReferenceEquals(children[i], child)) (copy ??= children.ToArray())[i] = child;
                }
                if (copy != null) return panel with { Children = copy };
            }
            if (panel.Layers is not { } layers) return panel;
            ScopeLayer[]? changed = null;
            for (int i = 0; i < layers.Length; i++, next++)
            {
                var layer = layers[i];
                var prior = next < paths.Count ? paths[next] : null;
                if (sending && prior != null && layer.Commands.Length != 0 &&
                    (ReferenceEquals(prior, layer.Commands) || prior.AsSpan().SequenceEqual(layer.Commands)))
                    (changed ??= layers.ToArray())[i] = layer with { Commands = [], Reuse = true };
                else if (!sending && layer.Reuse)
                {
                    if (prior == null || layer.Commands.Length != 0)
                        throw new InvalidDataException("Missing scope geometry.");
                    (changed ??= layers.ToArray())[i] = layer with { Commands = prior, Reuse = false };
                }
                else if (prior == null) paths.Add(layer.Commands);
                else paths[next] = layer.Commands;
            }
            return changed == null ? panel : panel with { Layers = changed };
        }
    }
}

// A Vi invocation may make several synchronous calls into the window before
// returning its one final Reply. These packets never advance ScopeWire.
internal sealed record SearchCall(string Op, string Ref = "", int Offset = 0, int Count = 20,
    double Minimum = 0.8, Correlation.Recipe? Recipe = null, int Workers = 0);
internal sealed record SearchQuery(int Id, SearchCall Call);
internal sealed record SearchAnswer(int Id, string? Json = null, string? Error = null);

internal sealed record ViHistoryData(string[] Commands, string[] Searches);

internal sealed record ListenInput(int Rate, double LowHz, double HighHz, string Samples);

internal sealed record Request(string Op, string Source = "", int Handle = 0, string Key = "",
    int X = 0, int Y = 0, string Part = "", string Directory = "", ViContext? Editor = null,
    SearchAnswer? Answer = null, ViHistoryData? History = null, ListenInput? Audio = null, bool Monitor = false);

// Offsets are measured in the LF-normalized source. Each splice addresses
// the result of earlier splices in the same invocation.
internal sealed record ViContext(string? Text, int Id, string? File, int Point, int Start, int End,
    bool Region, int Count, string Argument, bool Modified, bool Wrap);
internal sealed record ViSplice(int Start, int End, string Text);
internal sealed record ViUpdate(ViSplice[] Changes, int? Point, int? Mark, string? Status, string? Message, bool? Wrap,
    Correlation.Recipe? Correlation = null, string? SearchVisit = null, bool Searched = false,
    Analysis.FieldReport? Field = null, BoundaryAction? Boundary = null);

// Site numbers are meaningful only in their original reading and column.
// Only identities cross back from Lisp. Paths and file data stay with Vi.
internal sealed record BoundaryRef(int Id, bool Before);
internal sealed record BoundaryLinks(int Site, bool NameOnly, int[] Prior, int[] Peers);
internal sealed record BoundaryAction(string Reading, BoundaryRef X, BoundaryRef? Y = null, BoundaryLinks[]? Rows = null);

internal sealed record ViBinding(bool Command, string Key, string? Action);

// A transient progress message for a single ROOM event. Offsets and totals
// count mono 48 kHz samples. Only the terminal reply owns a view or handle.
internal sealed record SweepFrame(string Label, bool Simulated, int Offset, int Total, byte[] Samples);

internal sealed record Reply(string Value = "", Panel? View = null, int Handle = 0, string? Error = null,
    int Offset = 0, int End = 0, string[]? Bindings = null, string? Replacement = null,
    ViBinding[]? Vi = null, ViUpdate? Editor = null, SearchQuery? Query = null, SweepFrame? Sweep = null);
