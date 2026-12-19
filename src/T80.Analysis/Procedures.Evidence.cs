using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

public static partial class Procedures
{
    private static Cell At(Method method, Step? step, string label)
    {
        if (step == null)
            return method.Steps.Any(s => s.Label == label)
                ? Missing with { Detail = "No aligned occurrence. Label appears elsewhere." } : Missing;

        var sites = new List<Evidence> { Site(method.Path, step.Node, step.Text, step.Context) };
        string? detail = null;
        if (step.Node.Expression is SimpleNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax })
        {
            var members = (method.Declaration.Parent as TypeDeclarationSyntax)?.Members.OfType<MethodDeclarationSyntax>()
                .Where(m => m.Identifier.ValueText == step.Name).Cast<SyntaxNode>() ?? [];
            var local = step.Node.Ancestors().OfType<BlockSyntax>()
                .SelectMany(block => block.Statements.OfType<LocalFunctionStatementSyntax>())
                .Where(m => m.Identifier.ValueText == step.Name);
            var candidates = members.Concat(local).Take(2).ToArray();
            if (candidates.Length > 1) detail = "Ambiguous helper. Multiple declarations share this name.";
            else if (candidates.Length == 1 && candidates[0] != method.Declaration)
            {
                var helper = candidates[0];
                var body = helper.ChildNodes().FirstOrDefault(n => n is BlockSyntax or ArrowExpressionClauseSyntax);
                string hint = $"Possible helper {step.Name}";
                sites.Add(Site(method.Path, helper, step.Name, hint + " declaration"));
                if (body != null)
                {
                    var calls = Calls(body).Take(9).ToArray();
                    foreach (var call in calls.Take(8))
                    {
                        string context = Scope(call).Context;
                        sites.Add(Site(method.Path, call, Invocation(call), context == "" ? hint : $"{hint} / {context}"));
                    }
                    if (calls.Length > 8) detail = "Helper evidence limited to its first eight calls.";
                }
            }
        }
        return new(step.Conditional ? "conditional" : "present", [.. sites], detail);
    }

    private static string Header(CatchClauseSyntax clause) => "catch" +
        (clause.Declaration == null ? "" : " " + Spelling(clause.Declaration)) +
        (clause.Filter == null ? "" : " " + Spelling(clause.Filter));

    private static (string Context, string Region, bool Conditional) Scope(SyntaxNode node)
    {
        var parts = new List<string>();
        string region = "";
        bool conditional = false;
        for (var child = node; child.Parent is { } parent && parent is not (MethodDeclarationSyntax or
            LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax); child = parent)
        {
            string? guard = parent switch
            {
                IfStatementSyntax s when child == s.Statement => $"if ({Spelling(s.Condition)})",
                IfStatementSyntax s when child == s.Else => $"else of ({Spelling(s.Condition)})",
                ConditionalExpressionSyntax e when child != e.Condition =>
                    (child == e.WhenTrue ? "if " : "else of ") + Spelling(e.Condition),
                ConditionalAccessExpressionSyntax e when child == e.WhenNotNull => Spelling(e.Expression) + " != null",
                BinaryExpressionSyntax e when child == e.Right && e.Kind() is SyntaxKind.LogicalAndExpression
                    or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression =>
                    Spelling(e.Left) + " " + e.OperatorToken.Text,
                SwitchSectionSyntax s => string.Join(" ", s.Labels.Select(Spelling)),
                SwitchExpressionArmSyntax s => "case " + Spelling(s.Pattern),
                CommonForEachStatementSyntax s when child == s.Statement => "foreach",
                ForStatementSyntax s when child == s.Statement => "for",
                WhileStatementSyntax s when child == s.Statement => $"while ({Spelling(s.Condition)})",
                DoStatementSyntax => "do",
                CatchClauseSyntax c => Header(c),
                _ => null
            };
            if (guard != null) { conditional = true; parts.Add(guard); }
            if (parent is CatchClauseSyntax) region = "catch/" + region;
            if (parent is FinallyClauseSyntax)
            {
                // Nested finalizers may perform the same cleanup at different depths.
                // Keep depth in the evidence but pair adjacent cleanup regions.
                if (!region.StartsWith("finally/", StringComparison.Ordinal)) region = "finally/" + region;
                parts.Add("finally");
            }
            if (parent is TryStatementSyntax t && t.Block == child) parts.Add("try");
        }
        parts.Reverse();
        return (string.Join(" / ", parts), region, conditional);
    }
}
