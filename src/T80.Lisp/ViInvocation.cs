using T80.Vi;
using T80.Correlation;
using T80.Analysis;

namespace T80.Lisp;

// A private, temporary copy of the active buffer. The image may inspect its
// own edits immediately. Only successful calls deliver a change set to Vi.
internal sealed class ViInvocation(ViContext context, string source, Func<SearchCall, string>? search)
{
    private readonly List<ViSplice> changes = [];
    private Rope? buffer;
    private Rope Text => buffer ??= Rope.From(context.Text ?? source);
    private int point = context.Point, start = context.Start, end = context.End;
    private bool moved, selected, region = context.Region;
    private string? status, message;
    private bool? wrap;
    private Recipe? correlation;
    private bool searched;
    private string? searchVisit;
    internal Report? Latest { private get; set; }
    internal BoundaryFrame? History { private get; set; }
    internal CouplingFrame? Coupling { private get; set; }
    private FieldReport? field;
    private List<FlowSeries>[]? series;
    private BoundaryAction? boundary;
    private readonly List<BoundaryLinks> links = [];

    private int Position(object? value)
    {
        int p = value switch
        {
            int i => i,
            long n when n is >= 0 and <= int.MaxValue => (int)n,
            _ => -1
        };
        if ((uint)p > (uint)Text.Length ||
            p > 0 && p < Text.Length && char.IsSurrogatePair(Text[p - 1], Text[p]))
            throw new ArgumentException("Invalid Vi buffer position.");
        return p;
    }

    private static string StringArg(object? value) =>
        value as string ?? throw new ArgumentException("Expected a string.");

    internal void ShowTrials(FieldReport trials)
    {
        field = trials;
        series = null;
        correlation = null;
        searchVisit = null;
    }

    internal object? Call(object?[] args)
    {
        switch (args)
        {
            case ["flow-series", var index, var input, var route, .. var values]:
                int row = ViSearch.Index(index), symbol = ViSearch.Index(input), lane = ViSearch.Index(route);
                if (field == null || row >= field.Report.Rows.Length ||
                    field.Report.Rows[row].Inputs is not { } inputs || symbol >= inputs.Length ||
                    lane > 2 || values.Length is < 2 or > 800 || values.Length % 2 != 0 ||
                    (field.Report.Instrument == "fork" ? lane == 2 || values.Length != 2 : lane != 2))
                    throw new ArgumentException("Invalid flow series.");
                series ??= field.Report.Rows.Select(_ => new List<FlowSeries>()).ToArray();
                int half = values.Length / 2;
                if (series[row].Count >= (lane == 2 ? 12 : 768))
                    throw new ArgumentException("Too many flow series.");
                var lines = values[..half].Select(ViSearch.Index).ToArray();
                var weights = values[half..].Select(ViSearch.Index).ToArray();
                if (lane == 2 ? half < 2 || series[row].Any(s => s.Input == symbol || !s.Lines.SequenceEqual(lines)) ||
                    weights.Any(w => w > inputs[symbol].Uses.Length) || weights.Max() == 0 :
                    weights[0] is < 1 or > 32)
                    throw new ArgumentException("Invalid flow weights or columns.");
                series[row].Add(new(symbol, lane, lines, weights));
                return null;
            case ["pair", string directory, string path]:
                ShowTrials(PairedTrials.Read(Path.GetFullPath(path, directory)));
                return null;
            case ["field"]:
                series = null;
                field = History != null ? new(new("boundary", [], [], History.Reading.Diagnostics, History.Reading.Rows.Length), [], History)
                    : Coupling != null ? new(new("coupling", [], [], Coupling.Notes, Coupling.Total), [], Coupling: Coupling)
                    : Sources.Capture(Latest ?? throw new InvalidOperationException("Run an observation in this invocation."));
                correlation = null;
                searchVisit = null;
                return null;
            case ["correlate", .. var recipe]:
                field = null;
                correlation = ViCorrelation.Read(recipe);
                searchVisit = null;
                return null;
            case ["boundary-row", var site, var nameOnly, var count, .. var ids]:
                int n = ViSearch.Index(count);
                if (n > ids.Length) throw new ArgumentException("Missing prior site.");
                links.Add(new(ViSearch.Index(site), nameOnly != null,
                    [.. ids.Take(n).Select(ViSearch.Index)], [.. ids.Skip(n).Select(ViSearch.Index)]));
                return null;
            case ["boundary-map", string reading, var selected]:
                boundary = new(reading, new(ViSearch.Index(selected), false), Rows: [.. links]);
                links.Clear();
                return null;
            case ["boundary-visit", string referenceId, var x, var oldX, var y, var oldY]:
                boundary = new(referenceId, new(ViSearch.Index(x), oldX != null), new(ViSearch.Index(y), oldY != null));
                return null;
            case ["search", .. var query]:
                var result = ViSearch.Invoke(query, search ?? throw new InvalidOperationException("Search unavailable."));
                searched = true;
                return result;
            case ["search-visit", var reference]:
                field = null;
                searchVisit = ViSearch.Reference(reference);
                correlation = null;
                searched = true;
                return searchVisit;
            case ["buffer"]: return buffer?.ToString() ?? context.Text ?? source;
            case ["file"]: return context.File;
            case ["id"]: return context.Id;
            case ["modified"]: return context.Modified || changes.Count > 0 ? true : null;
            case ["point"]: return point;
            case ["begin"]: return start;
            case ["end"]: return end;
            case ["region"]: return region ? true : null;
            case ["count"]: return context.Count;
            case ["argument"]: return context.Argument;
            case ["line"]: return Text.LineAt(point) + 1;
            case ["bol"]: return Text.Start(Text.LineAt(point));
            case ["eol"]: return Text.End(Text.LineAt(point));
            case ["length"]: return Text.Length;
            case ["goto", var p]:
                point = Position(p);
                selected = false;
                moved = true;
                return point;
            case ["slice" or "replace" or "select", var a, var b, ..]:
                int lo = Position(a), hi = Position(b);
                if (lo > hi) throw new ArgumentException("Reversed Vi region.");
                if (args[0] is "slice") return Text.Slice(lo, hi - lo);
                if (args[0] is "select")
                {
                    point = start = lo;
                    end = hi;
                    moved = true;
                    selected = region = hi != lo;
                    return point;
                }
                string replacement = StringArg(args[3]).Replace("\r\n", "\n").Replace('\r', '\n');
                if (replacement.Contains('\0')) throw new InvalidDataException("Text contains a NUL character.");
                var next = Text.Replace(lo, hi - lo, replacement);
                if (next != Text)
                {
                    changes.Add(new(lo, hi, replacement));
                    int Track(int i) => i < lo ? i : lo + replacement.Length + Math.Max(0, i - hi);
                    point = Track(point);
                    if (start > lo) start = Track(start);
                    end = Track(end);
                    buffer = next;
                    moved = true;
                    selected = false;
                }
                return point;
            case ["message", var msg]: message = StringArg(msg); return message;
            case ["status", var label]: status = StringArg(label); return status;
            case ["wrap"]: return (wrap ?? context.Wrap) ? true : null;
            case ["wrap", var on]: wrap = on != null; return on;
            default: throw new ArgumentException("Unknown Vi operation.");
        }
    }

    internal ViUpdate? Finish()
    {
        if (boundary != null && (changes.Count != 0 || moved || wrap != null ||
            correlation != null || field != null || searchVisit != null))
            throw new InvalidOperationException("Run the boundary action on its own.");
        if (field != null && series != null)
            field = field with { Series = series.Select(s => s.ToArray()).ToArray() };
        return boundary == null && changes.Count == 0 && !moved && status == null && message == null &&
            wrap == null && correlation == null && !searched && field == null ? null :
            new([.. changes], moved ? point : null, selected ? end : null, status, message, wrap,
                correlation, searchVisit, searched, field, boundary);
    }
}
