using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

public static partial class Procedures
{
    public static Report Failures(string path, string method, Rule[] rules, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var selected = Read(Sources.Parse(path), path, method, Compile(rules));
        var rows = new List<Observation>();
        var labels = new HashSet<string>();
        var cache = new Dictionary<BlockSyntax, Evidence[]>();
        int total = 0;
        foreach (var step in selected.Steps)
        {
            labels.Add(step.Label);
            if (++total > limit) continue;

            var handlers = new List<Evidence>();
            var cleanup = new List<Evidence>();
            var intervals = new List<string>();
            // A catch cannot handle exceptions from its siblings or its own
            // body. Its finally still applies. An executing finally is spent.
            foreach (var t in step.Node.Ancestors().OfType<TryStatementSyntax>())
            {
                if (t.Finally?.Span.Contains(step.Node.Span) == true) continue;
                bool inBody = t.Block.Span.Contains(step.Node.Span);
                if (inBody)
                    foreach (var clause in t.Catches)
                        Add(handlers, clause.Block, Header(clause));
                if (t.Finally != null) Add(cleanup, t.Finally.Block, "finally");
                if (inBody || t.Finally != null)
                {
                    var block = inBody ? t.Block : t.Catches.First(c => c.Span.Contains(step.Node.Span)).Block;
                    intervals.Add($"{(inBody ? "try" : "catch")} {Line(block.OpenBraceToken)}-{Line(block.CloseBraceToken)}");
                }
            }

            var site = At(selected, step, step.Label);
            if (step.Node.Ancestors().Any(n => n is CatchFilterClauseSyntax))
            {
                var filter = new Cell("unknown", [], "An exception escaping a catch filter makes it false.");
                rows.Add(new(step.Label, [site, filter, filter], "Filter expression"));
            }
            else rows.Add(new(step.Label, [site, Region(handlers, "conditional"), Region(cleanup, "present")],
                intervals.Count == 0 ? "No enclosing handler region" : string.Join(" / ", intervals)));
        }
        foreach (var rule in rules)
            if (labels.Add(rule.Label) && ++total <= limit)
                rows.Add(new(rule.Label, [Missing, new("unknown", []), new("unknown", [])], "No matching effect site"));

        return new("failures", ["effect", "catch", "finally"], [.. rows],
            [.. Notes(rules),
             $"If a call in {method} fails here, these are enclosing lexical regions, innermost first.",
             "Catch type, filters, intervening handlers and new failures may change the path. Explicit finally blocks only.",
             "Calls, assignments, throws and returns inside these blocks are candidate evidence. Cleanup success is unknown."],
            total);

        void Add(List<Evidence> sites, BlockSyntax body, string title)
        {
            if (!cache.TryGetValue(body, out var block))
            {
                block = [Site(path, body.Parent!, title, $"lines {Line(body.OpenBraceToken)}-{Line(body.CloseBraceToken)}"),
                    .. body.DescendantNodes(Descend)
                        .Where(n => n is InvocationExpressionSyntax or ThrowStatementSyntax or ThrowExpressionSyntax
                            or ReturnStatementSyntax or AssignmentExpressionSyntax && Descend(n))
                        .OrderBy(n => n.Span.End).Take(24)
                        .Select(n => Site(path, n, n is InvocationExpressionSyntax c ? Invocation(c) : Spelling(n), Scope(n).Context))];
                cache.Add(body, block);
            }
            sites.AddRange(block);
        }

        static Cell Region(List<Evidence> sites, string state) => sites.Count == 0 ? Missing :
            new(state, [.. sites.Take(24)], sites.Count > 24 ? "Additional sites omitted after 24 entries." : null,
                Partial: sites.Count > 24);
    }
}
