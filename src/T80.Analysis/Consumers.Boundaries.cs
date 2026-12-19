using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

public static partial class Consumers
{
    private static (string? Kind, Regex Test) Compile(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 256)
            throw new ArgumentException("Expected a rule pattern of 1 to 256 characters.");
        string? kind = null;
        int colon = pattern.IndexOf(':');
        if (colon > 0 && pattern[..colon] is "call" or "new" or "set" or "using" or "declare" or "ref" or "control")
        {
            kind = pattern[..colon];
            pattern = pattern[(colon + 1)..];
            if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("Missing rule expression.");
        }
        return (kind, new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100)));
    }

    public static Report Boundaries(string[] paths, Rule[] rules, int limit)
    {
        if (rules.Length is < 1 or > 64) throw new ArgumentException("Expected 1 to 64 rules.");
        var tests = rules.Select(r => Compile(r.Pattern)).ToArray();
        return Compare("boundaries", paths, rules.Select(r => r.Label).ToArray(), limit,
            "Patterns match written C# names and control keywords. No symbol resolution, call graph or effect inference.",
            (root, hits) =>
            {
                foreach (var node in root.DescendantNodes())
                {
                    if (Subject(node) is not { } site) continue;
                    for (int i = 0; i < tests.Length; i++)
                    {
                        var (kind, regex) = tests[i];
                        if ((kind == null || site.Kind == kind) && regex.IsMatch(site.Name))
                            hits[i].Add(site.Token, site.Kind + " " + site.Name);
                    }
                }
            }, rules.Select(r => r.Pattern).ToArray());
    }

    private readonly record struct Site(SyntaxToken Token, string Kind, string Name);

    // Visit the final name of each dotted chain once. A call or indexer
    // breaks a chain: o.Get().Save() supplies "o.Get" and "Save".
    private static Site? Subject(SyntaxNode node)
    {
        if (node is SimpleNameSyntax name)
        {
            if (name.Parent is AliasQualifiedNameSyntax alias && alias.Alias == name) return null;
            SyntaxNode top = name.Parent switch
            {
                MemberAccessExpressionSyntax m when m.Name == name => m,
                QualifiedNameSyntax q when q.Right == name => q,
                AliasQualifiedNameSyntax a => a,
                MemberBindingExpressionSyntax b => b,
                _ => name
            };
            if (top.Parent is QualifiedNameSyntax || top.Parent is MemberAccessExpressionSyntax access &&
                access.Expression == top) return null;
            string kind = top.Parent switch
            {
                InvocationExpressionSyntax call when call.Expression == top => "call",
                ObjectCreationExpressionSyntax => "new",
                AssignmentExpressionSyntax set when set.Left == top => "set",
                UsingDirectiveSyntax => "using",
                BaseNamespaceDeclarationSyntax => "declare",
                _ => "ref"
            };
            return new(name.Identifier, kind, Dotted(top));
        }
        SyntaxToken declaration = node switch
        {
            BaseTypeDeclarationSyntax t => t.Identifier,
            MethodDeclarationSyntax m => m.Identifier,
            LocalFunctionStatementSyntax f => f.Identifier,
            PropertyDeclarationSyntax p => p.Identifier,
            VariableDeclaratorSyntax v when v.Parent?.Parent is BaseFieldDeclarationSyntax => v.Identifier,
            _ => default
        };
        if (declaration != default) return new(declaration, "declare", declaration.ValueText);
        SyntaxToken control = node switch
        {
            IfStatementSyntax s => s.IfKeyword,
            SwitchStatementSyntax s => s.SwitchKeyword,
            SwitchExpressionSyntax s => s.SwitchKeyword,
            WhenClauseSyntax s => s.WhenKeyword,
            ConditionalExpressionSyntax s => s.QuestionToken,
            ForStatementSyntax s => s.ForKeyword,
            CommonForEachStatementSyntax s => s.ForEachKeyword,
            WhileStatementSyntax s => s.WhileKeyword,
            DoStatementSyntax s => s.DoKeyword,
            TryStatementSyntax s => s.TryKeyword,
            CatchClauseSyntax s => s.CatchKeyword,
            ThrowStatementSyntax s => s.ThrowKeyword,
            ThrowExpressionSyntax s => s.ThrowKeyword,
            _ => default
        };
        return control == default ? null : new(control, "control", control.Text);
    }

    private static string Dotted(SyntaxNode? part)
    {
        var names = new Stack<string>();
        while (part != null)
        {
            switch (part)
            {
                case QualifiedNameSyntax q: names.Push(q.Right.Identifier.ValueText); part = q.Left; break;
                case MemberAccessExpressionSyntax m: names.Push(m.Name.Identifier.ValueText); part = m.Expression; break;
                case MemberBindingExpressionSyntax b:
                    names.Push(b.Name.Identifier.ValueText);
                    part = b.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                        .FirstOrDefault(c => c.WhenNotNull.Span.Contains(b.Span))?.Expression;
                    break;
                case AliasQualifiedNameSyntax a:
                    names.Push(a.Name.Identifier.ValueText);
                    names.Push(a.Alias.Identifier.ValueText);
                    part = null;
                    break;
                case SimpleNameSyntax name: names.Push(name.Identifier.ValueText); part = null; break;
                case ThisExpressionSyntax or BaseExpressionSyntax or PredefinedTypeSyntax:
                    names.Push(part.GetFirstToken().ValueText);
                    part = null;
                    break;
                default: part = null; break;
            }
        }
        return string.Join('.', names);
    }
}
