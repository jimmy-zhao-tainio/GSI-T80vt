namespace T80.Analysis;

// Each cell describes the observation under one column. Line zero denotes
// repository evidence without a source line. Total precedes the row limit.
public sealed record Evidence(string Path, int Line, string Text, string? Context = null);
public sealed record Cell(string State, Evidence[] Sites, string? Detail = null,
    int? Count = null, int? Denominator = null, bool Partial = false);
public sealed record Observation(string Label, Cell[] Cells, string? Detail = null);
public sealed record Report(string Instrument, string[] Columns, Observation[] Rows, string[] Notes, int Total);
public sealed record Rule(string Label, string Pattern);
