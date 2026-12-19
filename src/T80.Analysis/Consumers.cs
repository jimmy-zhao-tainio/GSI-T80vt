using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace T80.Analysis;

// Each column is a caller-selected scope. A partial read can establish
// a mention but cannot establish its absence.
public static partial class Consumers
{
    private const int Sites = 3;

    private sealed class Hits
    {
        private readonly List<Evidence> sites = [];
        private int count;

        internal void Add(SyntaxToken token, string kind)
        {
            count++;
            if (sites.Count == Sites) return;
            var site = At(token, kind);
            if (!sites.Any(s => s.Path == site.Path && s.Line == site.Line)) sites.Add(site);
        }

        internal Cell Result(bool complete) => new(count > 0 ? "present" : complete ? "absent" : "unknown",
            [.. sites], $"{count} matches" + (complete ? "" : " in partial scope"), count, Partial: !complete);
    }

    private static Evidence At(SyntaxToken token, string kind)
    {
        var tree = token.SyntaxTree!;
        var text = tree.GetText();
        var line = text.Lines.GetLineFromPosition(token.SpanStart);
        int from = Math.Max(line.Start, token.SpanStart - 64);
        int to = Math.Min(line.End, from + 224);
        string excerpt = text.ToString(TextSpan.FromBounds(from, to)).Trim();
        string? member = token.Parent!.AncestorsAndSelf().Select(n => n switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            LocalFunctionStatementSyntax f => f.Identifier.ValueText,
            PropertyDeclarationSyntax p => p.Identifier.ValueText,
            ConstructorDeclarationSyntax c => c.Identifier.ValueText,
            BaseTypeDeclarationSyntax t => t.Identifier.ValueText,
            _ => null
        }).FirstOrDefault(s => s != null);
        return new(tree.FilePath, line.LineNumber + 1, excerpt, Clip(member == null ? kind : $"{member} / {kind}"),
            line.Span.Length <= 4096 ? line.ToString() : null);
    }

    private static string Clip(string s) => s.Length > 256 ? s[..253] + "..." : s;

    private static bool Scan(string path, List<string> notes, Action<SyntaxNode> visit, Func<bool>? stop = null)
    {
        var issues = new List<string>();
        int files = 0;
        foreach (var tree in Sources.Read(path, issues))
        {
            var error = tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            if (error != null)
            {
                issues.Add($"{tree.FilePath} skipped (syntax error {error.Id})");
                continue;
            }
            visit(tree.GetRoot());
            files++;
            if (stop?.Invoke() == true) break;
        }
        bool complete = issues.Count == 0 && files > 0;
        notes.Add(Clip($"{files} parsed, {issues.Count} issues | {path}"));
        foreach (var issue in issues.Take(2)) notes.Add(Clip(issue));
        return complete;
    }

    private static void CheckLimit(int limit)
    {
        if (limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit), "Expected 1 to 200 rows.");
    }

    private static void CheckLabels(string[] labels)
    {
        if (labels.Length is < 1 or > 64 || labels.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256) ||
            labels.Distinct(StringComparer.Ordinal).Count() != labels.Length)
            throw new ArgumentException("Expected 1 to 64 distinct labels of 1 to 256 characters.");
    }

    private static Report Compare(string instrument, string[] paths, string[] labels, int limit, string note,
        Action<SyntaxNode, Hits[]> visit, string[]? details = null)
    {
        CheckLimit(limit);
        CheckLabels(labels);
        if (paths.Length is < 2 or > 16 || paths.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Expected 2 to 16 files or directories.");
        var notes = new List<string> { note, "Up to three lines per cell. Absence applies only to parsed C# syntax." };
        var columns = paths.Select(path =>
        {
            var hits = labels.Select(_ => new Hits()).ToArray();
            bool complete = Scan(path, notes, root => visit(root, hits));
            return hits.Select(h => h.Result(complete)).ToArray();
        }).ToArray();
        var rows = labels.Select((label, i) => new Observation(label, columns.Select(c => c[i]).ToArray(), details?[i]));
        // Prefer visible differences while preserving caller order within ties.
        var ranked = rows.OrderByDescending(row => row.Cells.Any(c => c.State == "present")
            && row.Cells.Any(c => c.State == "absent"));
        return new(instrument, [.. paths], ranked.Take(limit).ToArray(), [.. notes], labels.Length);
    }

    public static Report Contracts(string[] paths, string[] terms, int limit)
    {
        CheckLabels(terms);
        var index = terms.Select((s, i) => (s, i)).ToDictionary(t => t.s, t => t.i, StringComparer.Ordinal);
        return Compare("contracts", paths, terms, limit,
            "Exact, case-sensitive identifier and literal mentions. A mention alone does not establish contract support.",
            (root, hits) =>
            {
                foreach (var token in root.DescendantTokens())
                {
                    bool identifier = token.IsKind(SyntaxKind.IdentifierToken);
                    if (!identifier && token.Parent is not LiteralExpressionSyntax) continue;
                    if (index.TryGetValue(token.ValueText, out int i))
                        hits[i].Add(token, identifier ? "identifier" : "literal");
                }
            });
    }
}
