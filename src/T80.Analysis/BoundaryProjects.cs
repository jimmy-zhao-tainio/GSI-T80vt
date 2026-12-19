using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace T80.Analysis;

internal sealed class BoundaryProjects
{
    internal sealed class Project(string name)
    {
        public readonly string Name = name;
        public readonly HashSet<string> Files = new(StringComparer.Ordinal);
        public readonly HashSet<string> References = new(StringComparer.Ordinal);
        public bool Usings;
        public CSharpCompilation? Compilation;
        public bool Visiting;
        public readonly HashSet<string> Issues = new(StringComparer.Ordinal);
    }

    private static readonly Lazy<MetadataReference[]> Platform = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) ||
                Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll" or "Microsoft.CSharp.dll")
            .Select(p => MetadataReference.CreateFromFile(p)).ToArray());
    private static readonly SyntaxTree Globals = CSharpSyntaxTree.ParseText(
        "global using System; global using System.IO; global using System.Linq; global using System.Collections.Generic;" +
        "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;");

    internal readonly Dictionary<string, Project> Projects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BoundarySources.File> sources;

    internal BoundaryProjects(Dictionary<string, BoundarySources.File> files)
    {
        sources = files;
        var owners = new Dictionary<string, List<Project>>(StringComparer.Ordinal);
        foreach (var path in files.Keys.Where(p => p.EndsWith(".csproj", StringComparison.Ordinal)))
        {
            var p = Projects[path] = new(path);
            string dir = Folder(path);
            if (!owners.TryGetValue(dir, out var group)) owners.Add(dir, group = []);
            group.Add(p);
        }
        foreach (var path in files.Keys.Where(p => p.EndsWith(".cs", StringComparison.Ordinal)))
        {
            string dir = Folder(path);
            while (!owners.ContainsKey(dir) && dir.Length > 0) dir = Folder(dir[..^1]);
            if (owners.TryGetValue(dir, out var group))
                foreach (var p in group) p.Files.Add(path);
            else
            {
                if (!Projects.TryGetValue("(loose)", out var loose))
                    Projects.Add("(loose)", loose = new("(loose)") { Usings = true });
                loose.Files.Add(path);
            }
        }
        foreach (var p in Projects.Values)
        {
            if (p.Name == "(loose)") continue;
            void issue(string message) => p.Issues.Add(message);
            try
            {
                using var input = new StringReader(files[p.Name].Text);
                using var xml = XmlReader.Create(input, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                var root = XElement.Load(xml);
                var items = root.Elements().SelectMany(e => e.Elements()).ToArray();
                string? Property(string name) => items.LastOrDefault(x => x.Name.LocalName == name)?.Value.Trim();
                p.Usings = Property("ImplicitUsings") is "enable" or "true";
                if (Property("EnableDefaultCompileItems") == "false" || Property("EnableDefaultItems") == "false")
                    p.Files.Clear();
                foreach (var item in items)
                {
                    string kind = item.Name.LocalName;
                    if (kind is not ("Compile" or "ProjectReference" or "PackageReference" or "Reference")) continue;
                    if (kind is "PackageReference" or "Reference")
                    {
                        issue(p.Name + " external reference omitted: " + (string?)item.Attribute("Include"));
                        continue;
                    }
                    if (item.Attribute("Condition") != null || item.Parent?.Attribute("Condition") != null)
                    {
                        issue(p.Name + " conditional " + kind + " omitted");
                        continue;
                    }
                    bool remove = item.Attribute("Remove") != null;
                    string? paths = (string?)item.Attribute(remove ? "Remove" : "Include");
                    if (paths == null) continue;
                    foreach (string value in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        string? target = Resolve(Folder(p.Name), value);
                        if (target != null && kind == "Compile" && target.EndsWith("**/*.cs", StringComparison.Ordinal))
                        {
                            var matches = files.Keys.Where(f => f.StartsWith(target[..^7], StringComparison.Ordinal)
                                && f.EndsWith(".cs", StringComparison.Ordinal));
                            if (remove) p.Files.ExceptWith(matches);
                            else p.Files.UnionWith(matches);
                        }
                        else if (target == null || !files.ContainsKey(target))
                            issue(p.Name + " unavailable " + kind + ": " + value);
                        else if (kind == "ProjectReference") p.References.Add(target);
                        else if (remove) p.Files.Remove(target);
                        else p.Files.Add(target);
                    }
                }
            }
            catch (XmlException ex) { issue(p.Name + " invalid project: " + ex.Message); p.Files.Clear(); }
        }
    }

    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];
    private static string? Resolve(string dir, string value)
    {
        var path = value.Replace('\\', '/');
        if (path.StartsWith('/') || path.IndexOfAny([':', '$', '@', '%']) >= 0) return null;
        var parts = new List<string>();
        foreach (var part in (dir + path).Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    internal IEnumerable<Project> Closure(Project root)
    {
        var visited = new HashSet<Project>();
        var next = new Stack<Project>();
        next.Push(root);
        while (next.TryPop(out var p))
        {
            if (!visited.Add(p)) continue;
            yield return p;
            foreach (var name in p.References)
                if (Projects.TryGetValue(name, out var dependency)) next.Push(dependency);
        }
    }

    internal CSharpCompilation Build(Project p, CancellationToken token, BoundaryProjects? previous, int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        if (p.Compilation != null) return p.Compilation;
        if (p.Visiting || depth > 64) throw new InvalidDataException("Cyclic or excessive project references at " + p.Name);
        p.Visiting = true;
        var dependencies = Closure(p).Skip(1).ToArray();
        foreach (var dependency in dependencies)
            Build(dependency, token, previous, depth + 1);
        var trees = new List<SyntaxTree>();
        if (p.Usings) trees.Add(Globals);
        foreach (var f in p.Files.Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            trees.Add(sources[f].Tree);
        }
        p.Visiting = false;
        var name = "Boundary" + Projects.Keys.ToList().IndexOf(p.Name);
        // Reuse only when all syntax trees and all transitive compilation
        // references are identical. A change in the provider invalidates readers.
        if (previous?.Projects.GetValueOrDefault(p.Name)?.Compilation is { } prior &&
            prior.AssemblyName == name && prior.SyntaxTrees.SequenceEqual(trees) &&
            prior.References.OfType<CompilationReference>().Select(r => r.Compilation)
                .SequenceEqual(dependencies.Select(d => d.Compilation)))
            return p.Compilation = prior;
        var references = new List<MetadataReference>(Platform.Value);
        foreach (var dependency in dependencies) references.Add(dependency.Compilation!.ToMetadataReference());
        return p.Compilation = CSharpCompilation.Create(name,
            trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
    }
}
