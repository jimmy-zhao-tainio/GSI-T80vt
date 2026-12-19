using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

public static partial class Consumers
{
    private sealed class Repetition(int tokens)
    {
        internal int Tokens { get; } = tokens;
        internal int Count;
        internal readonly List<Evidence> Examples = [];
    }

    public static Report Duplicates(string path, int minimum, int limit, Rule[]? concepts = null)
    {
        CheckLimit(limit);
        const int maxTokens = 256, budget = 50_000;
        if (minimum is < 3 or > maxTokens)
            throw new ArgumentOutOfRangeException(nameof(minimum), "Expected 3 to 256 tokens.");
        bool directed = concepts is { Length: > 0 };
        if (directed) CheckLabels(concepts!.Select(r => r.Label).ToArray());
        var tests = (concepts ?? []).Select(rule =>
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern) || rule.Pattern.Length > 512)
                throw new ArgumentException("Expected a concept pattern of 1 to 512 characters.");
            return (rule.Label, Pattern: new Regex(rule.Pattern, RegexOptions.NonBacktracking |
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));
        }).ToArray();
        var groups = new Dictionary<string, Repetition>(StringComparer.Ordinal);
        int oversized = 0, examined = 0;
        var notes = new List<string>
        {
            "C# syntax candidates. Local and parameter spellings are numbered by first use. Member names, literals and operators remain.",
            "Predicates and complete decisions are grouped independently. No type resolution or equivalence claim."
        };
        if (directed) notes.Add("Grouping predicates by first matching operator-supplied pattern. Token gaps become one space.");
        bool complete = Scan(path, notes, root =>
        {
            var locals = LocalNames(root);
            foreach (var (kind, node) in Candidates(root))
            {
                if (directed && kind != "predicate") continue;
                if (++examined > budget) break;
                var ids = new Dictionary<string, int>(StringComparer.Ordinal);
                var key = new StringBuilder(kind);
                int count = 0;
                foreach (var t in node.DescendantTokens())
                {
                    if (++count > maxTokens) break;
                    key.Append('\0');
                    if (t.IsKind(SyntaxKind.IdentifierToken) && IsLocal(t, locals))
                    {
                        ids.TryAdd(t.ValueText, ids.Count + 1);
                        key.Append('$').Append(ids[t.ValueText]);
                    }
                    else key.Append(t.Text);
                }
                if (count > maxTokens) { oversized++; continue; }
                if (count < minimum) continue;
                string text = key.ToString();
                if (directed)
                {
                    string patternInput = text[(kind.Length + 1)..].Replace('\0', ' ');
                    var match = tests.FirstOrDefault(t => t.Pattern.IsMatch(patternInput));
                    if (match.Label == null) continue;
                    text = match.Label;
                }
                if (!groups.TryGetValue(text, out var group)) groups.Add(text, group = new(count));
                group.Count++;
                if (group.Examples.Count < Sites) group.Examples.Add(At(node.GetFirstToken(), kind));
            }
        }, () => examined > budget);
        if (examined > budget) notes.Add($"Partial scan. Examined the first {budget} syntax candidates.");
        if (oversized > 0) notes.Add($"Skipped {oversized} candidates longer than {maxTokens} tokens.");
        var repeats = groups.Where(g => g.Value.Count > 1).ToArray();
        var rows = repeats.OrderByDescending(g => directed ? 0 : g.Value.Tokens).ThenByDescending(g => g.Value.Count)
            .ThenBy(g => g.Key, StringComparer.Ordinal).Take(limit)
            .Select(g => new Observation(Clip(g.Key.Replace('\0', ' ')),
                [new Cell("present", [.. g.Value.Examples], $"{g.Value.Count} occurrences",
                    g.Value.Count, Partial: !complete || examined > budget || oversized > 0)],
                directed ? "Operator-supplied predicate group" : $"{g.Value.Tokens} tokens")).ToArray();
        return new("duplicates", [path], rows, [.. notes], repeats.Length);
    }

    private static IEnumerable<(string Kind, SyntaxNode Node)> Candidates(SyntaxNode root)
    {
        foreach (var node in root.DescendantNodes())
        {
            if (node is IfStatementSyntax or ConditionalExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax)
                yield return ("decision", node);
            var predicate = node switch
            {
                IfStatementSyntax s => s.Condition,
                ConditionalExpressionSyntax s => s.Condition,
                WhileStatementSyntax s => s.Condition,
                ForStatementSyntax s => s.Condition,
                DoStatementSyntax s => s.Condition,
                WhenClauseSyntax s => s.Condition,
                CatchFilterClauseSyntax s => s.FilterExpression,
                WhereClauseSyntax s => s.Condition,
                ReturnStatementSyntax s => s.Expression,
                ArrowExpressionClauseSyntax s => s.Expression,
                LambdaExpressionSyntax s => s.ExpressionBody,
                EqualsValueClauseSyntax s => s.Value,
                AssignmentExpressionSyntax s => s.Right,
                _ => null
            };
            if (predicate == null) continue;
            while (predicate is ParenthesizedExpressionSyntax p) predicate = p.Expression;
            if (node is ReturnStatementSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax
                or EqualsValueClauseSyntax or AssignmentExpressionSyntax)
            {
                if (predicate.Kind() is not (SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or
                    SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.LogicalNotExpression or
                    SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression or SyntaxKind.GreaterThanExpression or
                    SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.IsPatternExpression or SyntaxKind.IsExpression)
                    && !(predicate is InvocationExpressionSyntax && ReturnsBool(node)))
                    continue;
            }
            yield return ("predicate", predicate);
        }
    }

    private static bool ReturnsBool(SyntaxNode node)
    {
        if (node is not (ReturnStatementSyntax or ArrowExpressionClauseSyntax)) return false;
        var owner = node.Ancestors().FirstOrDefault(n => n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
            or AnonymousFunctionExpressionSyntax or PropertyDeclarationSyntax);
        TypeSyntax? type = owner switch
        {
            MethodDeclarationSyntax m => m.ReturnType,
            LocalFunctionStatementSyntax f => f.ReturnType,
            PropertyDeclarationSyntax p => p.Type,
            _ => null
        };
        return type is PredefinedTypeSyntax t && t.Keyword.IsKind(SyntaxKind.BoolKeyword);
    }

    private static Dictionary<SyntaxNode, HashSet<string>> LocalNames(SyntaxNode root)
    {
        var names = new Dictionary<SyntaxNode, HashSet<string>>();
        foreach (var node in root.DescendantNodes())
        {
            var token = node switch
            {
                ParameterSyntax p when p.Parent?.Parent is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
                    => p.Identifier,
                VariableDeclaratorSyntax v when v.Parent?.Parent is not BaseFieldDeclarationSyntax => v.Identifier,
                ForEachStatementSyntax s => s.Identifier,
                CatchDeclarationSyntax s => s.Identifier,
                SingleVariableDesignationSyntax s => s.Identifier,
                _ => default
            };
            if (token == default) continue;
            var scope = node.AncestorsAndSelf().First(n => n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
                or AnonymousFunctionExpressionSyntax or BlockSyntax or ForEachStatementSyntax or ForStatementSyntax
                or CatchClauseSyntax or BasePropertyDeclarationSyntax or CompilationUnitSyntax);
            if (!names.TryGetValue(scope, out var set)) names[scope] = set = new(StringComparer.Ordinal);
            set.Add(token.ValueText);
        }
        return names;
    }

    private static bool IsLocal(SyntaxToken t, Dictionary<SyntaxNode, HashSet<string>> locals)
    {
        var parent = t.Parent!;
        if (parent is IdentifierNameSyntax id)
        {
            if (id.Parent is MemberAccessExpressionSyntax m && m.Name == id ||
                id.Parent is MemberBindingExpressionSyntax or QualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax)
                return false;
        }
        else if (parent is not (VariableDeclaratorSyntax or SingleVariableDesignationSyntax or ParameterSyntax
            or ForEachStatementSyntax or CatchDeclarationSyntax)) return false;
        return parent.AncestorsAndSelf().Any(n => locals.TryGetValue(n, out var set) && set.Contains(t.ValueText));
    }
}
