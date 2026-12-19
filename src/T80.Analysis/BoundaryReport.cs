namespace T80.Analysis;

// Site indices are local to a reading. The column supplies the exact old and
// new revisions, even on branches where adjacent columns are not consecutive.
public sealed record SourceLocation(string Path, string Blob, int Line, int Column, string Text, int LineCount = 0);
public sealed record BoundarySite(SourceLocation Use, string Caller, string Expression, string Kind,
    string Symbol, string Project, SourceLocation[] Declarations, string? Diagnostic);
public sealed record BoundaryChange(string State, int? Before, int? After, bool DeclarationChanged);
public sealed record BoundaryCell(bool Edited, BoundaryChange[] Changes);
public sealed record BoundaryRow(string Path, string Project, BoundaryCell[] Cells);
public sealed record BoundaryColumn(string Id, string Parent, string Date, string Subject,
    bool ProviderEdited, bool Available, int Issues);
public sealed record BoundaryReport(string Instrument, string Revision, string Selector, string Configuration,
    int Requested, int Scanned, int Roots, int Oversized, bool Shallow, bool WindowLimited,
    BoundaryColumn[] Timeline, BoundaryRow[] Rows, BoundarySite[] Sites, string[] Diagnostics);
public sealed record BoundaryFrame(BoundaryReport Reading, Dictionary<string, byte[]> Files);
