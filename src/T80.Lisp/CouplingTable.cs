using System.Globalization;
using System.Text.Json;
using T80.Analysis;

namespace T80.Lisp;

// The table, editor and --observe use the same ranked page. Commit subjects
// travel only to Vi, leaving the operator's Lisp and headless schema unchanged.
internal static class CouplingTable
{
    internal static JsonElement Create(CouplingResult data, JsonSerializerOptions wire, ViInvocation? editor)
    {
        var q = data.Query;
        var c = data.Coverage;
        string[] notes =
        [
            $"At {q.Revision}",
            $"A  {q.Anchor}" + (q.Family ? " and same-stem .*.cs siblings" : ""),
            $"Scope  {q.Scope}   Candidate B outside scope. C# only, ordinal case.",
            $"{c.Scanned}/{q.Commits} non-merge commits. {data.Timeline.Length} scope columns. " +
                (c.WindowLimited ? "Window limited." : "Available history.") + (c.Shallow ? " Shallow." : ""),
            $"Excluded {c.Roots} roots or shallow boundaries, {c.Oversized} over {c.MaxPaths} paths, " +
                $"{c.OutsideScope} outside scope. Unknown parents {c.UnknownParents}.",
            $"Excluded directories  {string.Join(" ", q.ExcludeDirectories)}",
            $"Excluded suffixes  {string.Join(" ", q.ExcludeSuffixes)}",
            $"{c.Candidates} candidates. {c.BelowSupport} below {q.Support} eligible touches. " +
                $"{data.Field.Length} retained. Offset {q.Offset}.",
            "Both paths must exist in the parent. Renames count as delete and add.",
            "Difference in percentage points. A series of commits may be one effort."
        ];
        var page = data.Page().ToArray();
        if (editor != null && page.Length > 0)
            editor.Coupling = new(q.Anchor, q.Revision, q.Offset, data.Field.Length, [.. data.Timeline], page, notes);
        return JsonSerializer.SerializeToElement(new
        {
            Instrument = "coupling", Columns = new[] { "WITH A", "WITHOUT A", "DELTA pp" },
            data.Query, data.Coverage,
            Timeline = data.Timeline.Select(t => new { t.Id, t.Date, t.Parent, t.Anchor, t.AnchorPresent }),
            Notes = notes, Total = data.Field.Length,
            Field = page.Select(r => r.Path).Order(StringComparer.Ordinal),
            Rows = page.Select(row => new
            {
                Label = row.Path, row.Eligible, row.Touched, row.DifferencePp,
                Cells = new object[]
                {
                    Fraction(row.Joint, row.WithAnchor), Fraction(row.Other, row.WithoutAnchor),
                    new { State = row.DifferencePp.HasValue ? "measured" : "unknown",
                        Display = row.DifferencePp?.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) ?? "?" }
                }
            })
        }, wire);
    }

    private static object Fraction(int count, int denominator) => new
    {
        State = denominator == 0 ? "unknown" : count == 0 ? "absent" : "present",
        Count = count, Denominator = denominator, Display = denominator == 0 ? "?/0" : $"{count}/{denominator}"
    };
}
