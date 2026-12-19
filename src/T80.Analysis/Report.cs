namespace T80.Analysis;

// Each cell describes the observation under one column. Line zero denotes
// repository evidence without a source line. Total precedes the row limit.
public sealed record Evidence(string Path, int Line, string Text, string? Context = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? Original = null);
public sealed record Cell(string State, Evidence[] Sites, string? Detail = null,
    int? Count = null, int? Denominator = null, bool Partial = false);
public sealed record Observation(string Label, Cell[] Cells, string? Detail = null);
public sealed record Report(string Instrument, string[] Columns, Observation[] Rows, string[] Notes, int Total);
public sealed record Rule(string Label, string Pattern);

// Vi receives a frozen source line per distinct site. Headless reports keep
// their small, bounded excerpts and never acquire an editor dependency.
public sealed record FieldLine(string Path, int Line, string Text, string[] Names);
public sealed record FieldReport(Report Report, FieldLine[] Lines,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BoundaryFrame? History = null);
