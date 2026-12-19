using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

public static partial class Procedures
{
    private sealed record Step(InvocationExpressionSyntax Node, string Label, string Text, string Name,
        string Context, string Region, bool Conditional);

    private sealed record Method(string Path, MethodDeclarationSyntax Declaration, Step[] Steps);

    private static string[] Notes(Rule[] rules) =>
    [
        "C# invocation syntax, in order of closing parenthesis. Branches may be exclusive. Loops appear once.",
        rules.Length == 0 ? "Automatic labels use the called name. Chained calls appear as separate steps."
            : "First matching rule per call. Chained calls match separately. Unseen rules follow the ordered rows.",
        "Indirect calls are unresolved. Local helper evidence is a possible spelling match only, never an aligned step.",
        "No binding or reachability analysis. Absent means no direct match here. Deferred bodies, nameof and implicit calls are excluded."
    ];

    public static Report Compare(string x, string xMethod, string y, string yMethod, Rule[] rules, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var patterns = Compile(rules);
        var left = Sources.Parse(x);
        var a = Read(left, x, xMethod, patterns);
        var b = Read(x == y ? left : Sources.Parse(y), y, yMethod, patterns);
        var labels = new HashSet<string>();
        var rows = new List<Observation>();
        int total = 0;
        foreach (var (u, v) in Align(a.Steps, b.Steps))
        {
            string label = (u ?? v!).Label;
            labels.Add(label);
            if (++total > limit) continue;
            string detail = u == null || v == null ? "Unpaired occurrence"
                : u.Text != v.Text ? "Different call or arguments"
                : u.Context != v.Context ? "Different surrounding conditions" : "Same call spelling";
            rows.Add(new(label, [At(a, u, label), At(b, v, label)], detail));
        }
        foreach (var rule in rules)
            if (labels.Add(rule.Label) && ++total <= limit)
                rows.Add(new(rule.Label, [Missing, Missing]));
        return new("procedures", [xMethod, yMethod], [.. rows],
            [.. Notes(rules), "Alignment preserves order and separates catch/finally from ordinary calls. An unpaired step can also reflect reordering."],
            total);
    }

    // Maximum number of paired occurrences first. Among alignments of equal
    // length prefer identical calls, then matching names and branch context.
    private static IEnumerable<(Step?, Step?)> Align(Step[] a, Step[] b)
    {
        var score = new int[a.Length + 1, b.Length + 1];
        static int Match(Step x, Step y) => x.Label == y.Label && x.Region == y.Region
            ? 32768 + (x.Text == y.Text ? 8 : 0) + (x.Name == y.Name ? 4 : 0) + (x.Context == y.Context ? 1 : 0)
            : 0;
        for (int i = a.Length - 1; i >= 0; i--)
        for (int j = b.Length - 1; j >= 0; j--)
            score[i, j] = Math.Max(score[i + 1, j + 1] + Match(a[i], b[j]),
                Math.Max(score[i + 1, j], score[i, j + 1]));

        int p = 0, q = 0;
        while (p < a.Length || q < b.Length)
        {
            if (p < a.Length && q < b.Length && Match(a[p], b[q]) is > 0 and var weight &&
                score[p, q] == score[p + 1, q + 1] + weight)
                yield return (a[p++], b[q++]);
            else if (q == b.Length || p < a.Length && score[p + 1, q] == score[p, q])
                yield return (a[p++], null);
            else yield return (null, b[q++]);
        }
    }

    private static readonly Cell Missing = new("absent", []);

    private static (string Label, Regex Pattern)[] Compile(Rule[] rules)
    {
        if (rules.Length > 64 || rules.Any(r => string.IsNullOrWhiteSpace(r.Label) || r.Pattern.Length > 512))
            throw new ArgumentException("Supply at most 64 named patterns of at most 512 characters each.");
        return rules.Select(r => (r.Label, new Regex(r.Pattern,
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))).ToArray();
    }

    private static Method Read(SyntaxTree tree, string path, string selector, (string Label, Regex Pattern)[] rules)
    {
        if (tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            throw new InvalidDataException(error.ToString());

        int line = 0;
        int split = selector.LastIndexOf(':');
        if (split > 0 && int.TryParse(selector[(split + 1)..], out line)) selector = selector[..split];
        var candidates = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(m => Matches(m, selector) && (line == 0 || Line(m.Identifier) == line)).Take(2).ToArray();
        if (candidates.Length != 1)
            throw new ArgumentException(candidates.Length == 0 ? $"Method '{selector}' was not found in {path}."
                : $"Ambiguous method '{selector}'. Select Type.Method:line, e.g. {selector}:{Line(candidates[0].Identifier)}.");
        var method = candidates[0];
        SyntaxNode body = (SyntaxNode?)method.Body ?? method.ExpressionBody ??
            throw new ArgumentException($"Method '{selector}' has no body.");
        var steps = new List<Step>();
        long chars = 0;
        foreach (var call in Calls(body))
        {
            if ((chars += call.Span.Length) > 2_000_000)
                throw new InvalidDataException("Procedure limit exceeded (2M characters in calls).");
            string text = Invocation(call);
            string name = Name(call);
            string? label = rules.Length == 0 ? name : rules.FirstOrDefault(r => r.Pattern.IsMatch(text)).Label;
            if (label == null) continue;
            if (steps.Count == 2048) throw new InvalidDataException("Procedure limit exceeded (2048 selected steps).");
            var (context, region, conditional) = Scope(call);
            steps.Add(new(call, label, text, name, context, region, conditional));
        }
        return new(path, method, [.. steps]);
    }

    private static bool Matches(MethodDeclarationSyntax m, string selector)
    {
        if (!selector.Contains('.')) return selector == m.Identifier.ValueText;
        var parts = m.Ancestors().Reverse().Select(a => a switch
        {
            BaseTypeDeclarationSyntax t => t.Identifier.ValueText,
            BaseNamespaceDeclarationSyntax n => n.Name.ToString(),
            _ => null
        }).OfType<string>();
        return ("." + string.Join('.', parts.Append(m.Identifier.ValueText))).EndsWith("." + selector, StringComparison.Ordinal);
    }

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool Descend(SyntaxNode node) => node is not (AnonymousFunctionExpressionSyntax or
        LocalFunctionStatementSyntax or InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } });

    private static IEnumerable<InvocationExpressionSyntax> Calls(SyntaxNode body) =>
        body.DescendantNodes(Descend).OfType<InvocationExpressionSyntax>().Where(Descend).OrderBy(n => n.Span.End);

    private static string Name(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax b => b.Name.Identifier.ValueText,
        SimpleNameSyntax n => n.Identifier.ValueText,
        _ => "<indirect>"
    };

    // Treat trivia between tokens as one space. Preserve literal spelling.
    private static string Spelling(SyntaxNode node)
    {
        var result = new StringBuilder();
        int end = node.SpanStart;
        foreach (var token in node.DescendantTokens())
        {
            if (token.SpanStart > end) result.Append(' ');
            result.Append(token.Text);
            end = token.Span.End;
        }
        return result.ToString().Replace('\r', ' ').Replace('\n', ' ');
    }

    // In f().g() an anchored rule for f must not fire again for g.
    private static SimpleNameSyntax? Suffix(InvocationExpressionSyntax call)
    {
        static bool Chained(ExpressionSyntax expression) =>
            expression.DescendantNodesAndSelf().Any(n => n is InvocationExpressionSyntax);
        return call.Expression switch
        {
            MemberAccessExpressionSyntax m when Chained(m.Expression) => m.Name,
            MemberBindingExpressionSyntax b when call.Parent is not ConditionalAccessExpressionSyntax c
                || Chained(c.Expression) => b.Name,
            _ => null
        };
    }

    private static string Invocation(InvocationExpressionSyntax call)
    {
        if (Suffix(call) is { } suffix) return Spelling(suffix) + Spelling(call.ArgumentList);
        return call.Parent is ConditionalAccessExpressionSyntax c && c.WhenNotNull == call
            ? Spelling(c) : Spelling(call);
    }

    private static string Clip(string text) => text.Length <= 240 ? text : text[..237] + "...";

    private static Evidence Site(string path, SyntaxNode node, string text, string? context = null)
    {
        if (node is InvocationExpressionSyntax call && Suffix(call) is { } suffix) node = suffix;
        int number = Line(node.GetFirstToken());
        var physical = node.SyntaxTree.GetText().Lines[number - 1];
        return new(path, number, Clip(text), string.IsNullOrEmpty(context) ? null : Clip(context),
            physical.Span.Length <= 4096 ? physical.ToString() : null);
    }
}
