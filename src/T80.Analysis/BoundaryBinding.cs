using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace T80.Analysis;

// Symbol comparisons are confined to a single projection. Documentation IDs
// plus project paths are used only to align observations between snapshots.
internal sealed class BoundaryBinding(Dictionary<string, BoundarySources.File> files,
    string anchor, string selector, CancellationToken token)
{
    internal record Target(string Project, string Id, string Kind, SourceLocation[] Locations, string Body);
    internal record Use(string Project, BoundarySite Site, string Tokens);
    internal readonly List<Use> Uses = [];
    internal readonly Dictionary<(string Project, string Id), Target> Targets = [];
    internal readonly HashSet<string> Issues = new(StringComparer.Ordinal);
    internal bool Available;
    private readonly Dictionary<(string Assembly, string Id), Target> lookup = [];
    private readonly HashSet<string> names = new(StringComparer.Ordinal);
    private readonly HashSet<string> types = new(StringComparer.Ordinal);

    private SourceLocation At(SyntaxTree tree, int position)
    {
        var lines = tree.GetText(token).Lines;
        var line = lines.GetLineFromPosition(position);
        return new(tree.FilePath, files[tree.FilePath].Id, line.LineNumber + 1,
            position - line.Start + 1, line.ToString(), lines.Count);
    }

    private static string Tokens(SyntaxNode node) => string.Join('\u001f', node.DescendantTokens().Select(t => t.Text));

    private void Register(BoundaryProjects.Project project, ISymbol symbol)
    {
        if (symbol.IsImplicitlyDeclared || symbol.GetDocumentationCommentId() is not string id) return;
        var locations = symbol.Locations.Where(l => l.IsInSource && l.SourceTree != null)
            .Select(l => At(l.SourceTree!, l.SourceSpan.Start)).ToArray();
        if (locations.Length == 0) return;
        string kind = symbol is INamedTypeSymbol ? "type" : "member";
        string body = string.Join('\n', symbol.DeclaringSyntaxReferences.Select(r => Tokens(r.GetSyntax(token))));
        var target = new Target(project.Name, id, kind, locations, body);
        Targets[(project.Name, id)] = target;
        lookup[(symbol.ContainingAssembly.Name, id)] = target;
        names.Add(symbol.Name);
    }

    private void FindTargets(BoundaryProjects.Project project, CSharpCompilation compilation)
    {
        var tree = files[anchor].Tree;
        var model = compilation.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot(token).DescendantNodes().Where(n => n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
        {
            if (model.GetDeclaredSymbol(node, token) is not INamedTypeSymbol type) continue;
            bool All(string name) => selector == name || selector == type.ToDisplayString();
            bool all = selector.Length == 0 || All(type.Name);
            if (all || selector == type.GetDocumentationCommentId()) Register(project, type);
            foreach (var symbol in type.GetMembers())
            {
                if (symbol is INamedTypeSymbol || symbol is IMethodSymbol { MethodKind: not MethodKind.Ordinary }) continue;
                if (selector.Length == 0 && !symbol.Locations.Any(l => l.SourceTree == tree)) continue;
                if (!all && selector != type.Name + "." + symbol.Name &&
                    selector != type.ToDisplayString() + "." + symbol.Name && selector != symbol.GetDocumentationCommentId()) continue;
                Register(project, symbol);
            }
            types.Add(type.Name);
        }
    }

    private BoundaryProjects? projects;
    internal void Read(BoundaryBinding? previous)
    {
        if (!files.ContainsKey(anchor)) { Issues.Add("Anchor absent: " + anchor); return; }
        projects = new BoundaryProjects(files);
        var prior = previous?.projects;
        var providers = projects.Projects.Values.Where(p => p.Files.Contains(anchor)).ToHashSet();
        foreach (var p in providers) FindTargets(p, projects.Build(p, token, prior));
        if (Targets.Count == 0) { Issues.Add("No matching declaration in " + anchor + "#" + selector); return; }
        Available = true;
        var jobs = new List<(BoundaryProjects.Project Project, string Path, SimpleNameSyntax[] Names)>();
        foreach (var p in projects.Projects.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!projects.Closure(p).Any(providers.Contains)) continue;
            bool built = false;
            foreach (var path in p.Files.Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var hits = files[path].Names(names, token);
                if (hits.Length == 0) continue;
                if (!built)
                {
                    built = true;
                    var compilation = projects.Build(p, token, prior);
                    foreach (var dependency in projects.Closure(p)) Issues.UnionWith(dependency.Issues);
                    if (prior?.Projects.GetValueOrDefault(p.Name)?.Compilation == compilation)
                    {
                        Uses.AddRange(previous!.Uses.Where(u => u.Project == p.Name));
                        break;
                    }
                }
                jobs.Add((p, path, hits));
            }
        }
        var found = new List<Use>[jobs.Count];
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
        Parallel.For(0, jobs.Count, options, i =>
        {
            var (p, path, hits) = jobs[i];
            var model = p.Compilation!.GetSemanticModel(files[path].Tree);
            found[i] = [];
            foreach (var name in hits) Inspect(p.Name, model, name, found[i]);
        });
        foreach (var list in found)
        {
            if (Uses.Count + list.Count > 25000) throw new InvalidDataException("Over 25000 uses in a snapshot. Select a type or member.");
            Uses.AddRange(list);
        }
        foreach (var use in Uses)
            if (use.Site.Diagnostic is string message) Issues.Add(message);
    }

    private void Inspect(string project, SemanticModel model, SimpleNameSyntax name, List<Use> found)
    {
        token.ThrowIfCancellationRequested();
        SyntaxNode expression = name.Parent switch
        {
            MemberAccessExpressionSyntax m when m.Name == name => m,
            MemberBindingExpressionSyntax b => b,
            _ => name
        };
        bool invocation = expression.Parent is InvocationExpressionSyntax call && call.Expression == expression;
        if (invocation) expression = expression.Parent!;
        var info = model.GetSymbolInfo(invocation ? expression : name, token);
        var symbol = info.Symbol;
        if (symbol is IMethodSymbol method) symbol = method.ReducedFrom ?? method;
        symbol = symbol?.OriginalDefinition;
        Target? target = null;
        string? reason = null;
        if (symbol != null && symbol.Kind != SymbolKind.ErrorType)
        {
            if (symbol.ContainingAssembly is not { } assembly || symbol.GetDocumentationCommentId() is not string id ||
                !lookup.TryGetValue((assembly.Name, id), out target)) return;
        }
        else
        {
            // Unbound names are diagnostics, never edges. Only expose a
            // candidate at a use with a matching receiver or target type.
            bool candidate = info.CandidateSymbols.Any(s => s.ContainingType != null && types.Contains(s.ContainingType.Name));
            if (!candidate && name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
                candidate = model.GetTypeInfo(access.Expression, token).Type is { } receiver && types.Contains(receiver.Name);
            if (!candidate && !types.Contains(name.Identifier.ValueText)) return;
            reason = model.GetDiagnostics(expression.Span, token).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)?.ToString()
                ?? "Unresolved " + name.Identifier.ValueText + " (" + info.CandidateReason + ")";
        }

        var enclosing = model.GetEnclosingSymbol(name.SpanStart, token);
        var owner = enclosing?.ContainingType;
        // A method's references to its own type or members are internal.
        if (target != null && owner != null && owner.ContainingAssembly.Name == symbol!.ContainingAssembly.Name &&
            SymbolEqualityComparer.Default.Equals(owner.OriginalDefinition, symbol as INamedTypeSymbol ?? symbol.ContainingType)) return;
        string caller = enclosing?.GetDocumentationCommentId() ?? enclosing?.ToDisplayString() ?? "";
        var site = At(model.SyntaxTree, name.SpanStart);
        found.Add(new(project, new(site, caller, expression.ToString(), target?.Kind ?? "unknown",
            target?.Id ?? name.Identifier.ValueText, target?.Project ?? "", target?.Locations ?? [], reason),
            Tokens(expression)));
    }
}
