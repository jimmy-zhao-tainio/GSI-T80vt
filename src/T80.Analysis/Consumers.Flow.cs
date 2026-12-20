using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

// Two local flow queries. Never evaluate project files, load user assemblies or run analyzers.
// The same symbol can hold different values at different uses. These are places to test.
public static partial class Consumers
{
    public static Report Flow(string path, string kind, int minimum, int depth, int limit,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        CheckLimit(limit);
        if (kind is not ("fork" or "carry") || minimum < 1 || depth < 0)
            throw new ArgumentException("Expected fork or carry, positive minimum and nonnegative depth.");
        var issues = new List<string>();
        var trees = new List<SyntaxTree>();
        foreach (var tree in Sources.Read(path, issues))
        {
            token.ThrowIfCancellationRequested();
            if (tree.GetDiagnostics(token).Any(d => d.Severity == DiagnosticSeverity.Error))
                issues.Add("Syntax errors in " + tree.FilePath);
            else trees.Add(tree);
        }

        // Local/parameter identity only. Do not infer the meaning of unresolved calls.
        var compilation = CSharpCompilation.Create("Flow", trees,
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        int examined = 0, rejected = 0, total = 0;
        var rows = new List<Observation>();
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var block in tree.GetRoot(token).DescendantNodes().OfType<BlockSyntax>())
            {
                token.ThrowIfCancellationRequested();
                var statements = block.Statements;
                for (int i = 0; i < statements.Count; i++)
                {
                    if (kind == "fork" && statements[i] is IfStatementSyntax { Else: null } branch &&
                        branch.Condition is InvocationExpressionSyntax call && Returned(branch.Statement) is { } result &&
                        i + 1 < statements.Count)
                    {
                        // Require the very value returned by the guard, not just another early return.
                        var output = model.GetSymbolInfo(result, token).Symbol;
                        if (output is not (ILocalSymbol or IParameterSymbol) ||
                            !call.ArgumentList.Arguments.Any(a => a.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)
                                && SymbolEqualityComparer.Default.Equals(output, OutSymbol(a.Expression, model, token)))) continue;

                        examined++;
                        int last = i + 1;
                        while (last + 1 < statements.Count && statements[last] is not (ReturnStatementSyntax or ThrowStatementSyntax))
                            last++;
                        var inputs = model.AnalyzeDataFlow(call);
                        var fallback = model.AnalyzeDataFlow(statements[i + 1], statements[last]);
                        if (inputs?.Succeeded != true || fallback?.Succeeded != true) { rejected++; continue; }
                        var shared = inputs.DataFlowsIn.Where(Local).Intersect(fallback.DataFlowsIn, SymbolEqualityComparer.Default);
                        Record(model, branch.IfKeyword, statements.Skip(i + 1).Take(last - i), shared, result.Identifier, call);
                    }
                    if (kind == "carry" && statements[i] is ForEachStatementSyntax loop &&
                        loop.Expression is IdentifierNameSyntax source &&
                        model.GetSymbolInfo(source, token).Symbol is IParameterSymbol)
                    {
                        examined++;
                        var body = model.AnalyzeDataFlow(loop.Statement);
                        if (body?.Succeeded != true) { rejected++; continue; }
                        var locals = statements.Take(i).OfType<LocalDeclarationStatementSyntax>()
                            .SelectMany(d => d.Declaration.Variables).Where(d => d.Initializer != null)
                            .Select(d => model.GetDeclaredSymbol(d, token)).OfType<ILocalSymbol>()
                            .Intersect(body.DataFlowsIn, SymbolEqualityComparer.Default);
                        Record(model, loop.ForEachKeyword, [loop.Statement], locals, default);
                    }
                }
            }
        }

        if (issues.Count != 0 || rejected != 0)
        {
            foreach (var row in rows)
                for (int i = 0; i < row.Cells.Length; i++)
                    row.Cells[i] = row.Cells[i] with { Partial = true };
        }
        string[] columns = kind == "fork" ? ["Guard", "Continuation"] : ["Enumeration", "Body"];
        return new(kind, columns, [.. rows],
            [$"{trees.Count} {(trees.Count == 1 ? "file" : "files")}, {issues.Count} input issues, {examined} candidates, {rejected} failed flow analyses.",
             $"Local symbol flow, core library only. Minimum inputs {minimum}, loop depth {depth}. Source order.",
             "Counts are shared inputs and maximum nested loop depth. No proof of reachability or equivalent results.",
             .. issues.Take(4)], total);

        void Record(SemanticModel model, SyntaxToken start, IEnumerable<StatementSyntax> region,
                    IEnumerable<ISymbol> symbols, SyntaxToken returned, InvocationExpressionSyntax? guard = null)
        {
            token.ThrowIfCancellationRequested();
            var shared = symbols.ToHashSet(SymbolEqualityComparer.Default);
            if (shared.Count < minimum) return;
            var hits = new Dictionary<ISymbol, (SyntaxToken Site, int Depth)>(SymbolEqualityComparer.Default);
            var references = new Dictionary<ISymbol, List<SyntaxToken>>(SymbolEqualityComparer.Default);
            var truncated = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            // CARRY follows the incoming value through one lexical pass.
            // A definite write cuts off later references, including on the same line.
            if (guard == null && region.Single() is BlockSyntax body) region = body.Statements;
            foreach (var statement in region)
            {
                foreach (var id in statement.DescendantNodesAndSelf(Descend).OfType<IdentifierNameSyntax>())
                {
                    if (model.GetSymbolInfo(id, token).Symbol is not { } symbol || !shared.Contains(symbol)) continue;
                    if (guard == null && (id.Parent is AssignmentExpressionSyntax a && a.Left == id &&
                        a.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
                        id.Parent is ArgumentSyntax arg && arg.RefKindKeyword.IsKind(SyntaxKind.OutKeyword))) continue;
                    if (!references.TryGetValue(symbol, out var uses)) references[symbol] = uses = [];
                    if (uses.Count < 32) uses.Add(id.Identifier);
                    else truncated.Add(symbol);
                    int level = id.Ancestors().TakeWhile(p => p != statement.Parent)
                        .Count(p => InLoopBody(p, id));
                    if (!hits.TryGetValue(symbol, out var prev) || level > prev.Depth) hits[symbol] = (id.Identifier, level);
                }
                if (guard == null && statement is not LocalFunctionStatementSyntax &&
                    model.AnalyzeDataFlow(statement) is { Succeeded: true } step)
                {
                    shared.ExceptWith(step.AlwaysAssigned);
                    if (shared.Count == 0) break;
                }
            }
            if (hits.Count < minimum) return;
            var ordered = hits.OrderByDescending(x => x.Value.Depth).ThenBy(x => x.Value.Site.SpanStart).ToArray();
            int loops = ordered[0].Value.Depth;
            if (loops < depth) return;
            total++;
            if (rows.Count == limit) return;
            var member = start.Parent!.Ancestors().FirstOrDefault(n => n is MethodDeclarationSyntax or LocalFunctionStatementSyntax);
            string label = member switch
            {
                MethodDeclarationSyntax m => m.Identifier.ValueText,
                LocalFunctionStatementSyntax f => f.Identifier.ValueText,
                _ => Path.GetFileName(start.SyntaxTree!.FilePath)
            };
            var names = string.Join(", ", ordered.Select(x => x.Key.Name));
            var sites = ordered.Select(x => At(x.Value.Site, "use " + x.Key.Name))
                .DistinctBy(x => x.Line).Take(12).ToArray();
            var context = new List<Evidence> { At(start, kind == "fork" ? "guard" : "parameter enumeration") };
            if (returned != default) context.Add(At(returned, "early result"));
            else
            {
                foreach (var s in ordered.Take(12))
                    context.Add(At(s.Key.DeclaringSyntaxReferences.Single().GetSyntax(token).GetFirstToken(), "initialization"));
            }
            // Keep the original pair first. Every plotted reference must also
            // be available for exact-line visits from the ordinary graph.
            bool partial = hits.Count > 12;
            var inputs = new List<FlowInput>();
            var extra = new Dictionary<int, Evidence>();
            static int Line(SyntaxToken t) => t.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var arguments = guard?.DescendantNodes(Descend).OfType<IdentifierNameSyntax>()
                .Select(id => (Token: id.Identifier, Symbol: model.GetSymbolInfo(id, token).Symbol)).ToArray() ?? [];
            foreach (var (symbol, _) in ordered.Take(12))
            {
                var passed = arguments.Where(a => SymbolEqualityComparer.Default.Equals(a.Symbol, symbol))
                    .Select(a => a.Token).Take(33).ToArray();
                var uses = references[symbol];
                partial |= passed.Length > 32 || truncated.Contains(symbol);
                foreach (var t in passed.Take(32).Concat(uses))
                    extra.TryAdd(Line(t), At(t, symbol.Name));
                int origin = guard == null ? Line(symbol.DeclaringSyntaxReferences.Single().GetSyntax(token).GetFirstToken()) : Line(start);
                inputs.Add(new(Clip(symbol.Name), origin, passed.Take(32).Select(Line).ToArray(), uses.Select(Line).ToArray()));
            }
            sites = sites.Concat(extra.Values).DistinctBy(e => e.Line).ToArray();
            rows.Add(new(Clip(label),
                [new("present", [.. context], Count: hits.Count, Partial: partial),
                 new("present", sites, Count: loops, Partial: partial)],
                Clip($"IN {hits.Count}  DEPTH {loops}  {names}"), [.. inputs]));
        }
    }

    private static bool InLoopBody(SyntaxNode parent, SyntaxNode use) => parent switch
    {
        CommonForEachStatementSyntax s => s.Statement.Span.Contains(use.Span),
        ForStatementSyntax s => s.Statement.Span.Contains(use.Span),
        WhileStatementSyntax s => s.Statement.Span.Contains(use.Span),
        DoStatementSyntax s => s.Statement.Span.Contains(use.Span),
        _ => false
    };

    private static bool Descend(SyntaxNode n) => n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
    private static bool Local(ISymbol s) => s is ILocalSymbol or IParameterSymbol { IsThis: false };
    private static IdentifierNameSyntax? Returned(StatementSyntax s) =>
        (s is BlockSyntax { Statements: [var one] } ? one : s) is ReturnStatementSyntax
            { Expression: IdentifierNameSyntax id } ? id : null;
    private static ISymbol? OutSymbol(ExpressionSyntax e, SemanticModel model, CancellationToken token) =>
        e is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax d } ?
            model.GetDeclaredSymbol(d, token) : model.GetSymbolInfo(e, token).Symbol;
}
