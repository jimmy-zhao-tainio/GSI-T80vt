namespace T80.Analysis;

// Each cell describes the observation under one column. Line zero denotes
// repository evidence without a source line. Total precedes the row limit.
public sealed record Evidence(string Path, int Line, string Text, string? Context = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? Original = null);
public sealed record Cell(string State, Evidence[] Sites, string? Detail = null,
    int? Count = null, int? Denominator = null, bool Partial = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? Ordinal = null);
// Physical source lines in lexical order. Repetitions on one line are separate references.
public sealed record FlowInput(string Name, int Origin, int[] Guard, int[] Uses);
// Axis indices come from the Lisp comparison, before labels are printed.
// Null denotes absence. A recorded NIL has the printed value "NIL".
public sealed record ExpectAxis(int Index, string Label);
public sealed record ExpectProperty(ExpectAxis Name, string Status, string? Before, string? After)
{
    public string Change => Before == null ? "added" : After == null ? "removed" : Status == "same" ? "same" : "changed";
}
public sealed record ExpectProjection(ExpectAxis? X, ExpectAxis? Y, ExpectProperty[]? Properties);
public sealed record Observation(string Label, Cell[] Cells, string? Detail = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FlowInput[]? Inputs = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ExpectProjection? Projection = null);
public sealed record Report(string Instrument, string[] Columns, Observation[] Rows, string[] Notes, int Total);
public sealed record Rule(string Label, string Pattern);

// Vi receives a frozen source line per distinct site. Headless reports keep
// their small, bounded excerpts and never acquire an editor dependency.
public sealed record FieldLine(string Path, int Line, string Text);
public sealed record FieldReport(Report Report, FieldLine[] Lines,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BoundaryFrame? History = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FlowSeries[][]? Series = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Report? Requirements = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CouplingFrame? Coupling = null);

// Vi receives only the ranked page and its original shared commit axis.
public sealed record CouplingFrame(string Anchor, string Revision, int Offset, int Total,
    CouplingColumn[] Timeline, CouplingRow[] Rows, string[] Notes);
public sealed record CouplingColumn(string Id, string Date, string Parent, bool Anchor, bool? AnchorPresent,
    string Subject = "");

// Each position corresponds to the same chronological column in both masks.
// Opportunity 0 means at least one path was absent, ? means unknown parent data.
public sealed partial record CouplingRow(string Path, string Eligible, string Touched,
    int Joint, int WithAnchor, int Other, int WithoutAnchor)
{
    internal long Numerator => (long)Joint * WithoutAnchor - (long)Other * WithAnchor;
    internal long Denominator => (long)WithAnchor * WithoutAnchor;
    public double? DifferencePp => Denominator == 0 ? null : 100d * Numerator / Denominator;
}

// Lisp supplies the projection. Input identifies a symbol within one finding.
// A ribbon uses line/width pairs. Each Sankey path uses one line, route and weight.
public sealed record FlowSeries(int Input, int Route, int[] Lines, int[] Weights);
