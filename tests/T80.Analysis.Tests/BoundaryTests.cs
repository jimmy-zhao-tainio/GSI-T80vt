using Xunit;

namespace T80.Analysis.Tests;

public sealed partial class HistoryTests
{
    private void Publish(params (string Path, string Source)[] paths)
    {
        foreach (var (path, source) in paths)
        {
            var name = Path.Combine(root.FullName, path);
            Directory.CreateDirectory(Path.GetDirectoryName(name)!);
            File.WriteAllText(name, source);
        }
        Commit("fixture");
    }

    [Fact]
    public void BoundaryKeepsUntouchedConsumersAndTracksUsesAgainstTheRealParent()
    {
        Publish(("A.cs", "public class A { public int Get(int i) => i; }"),
            ("Adopt.cs", "class Adopt { }"),
            ("Stable.cs", "class Stable { int F(A a) => a.Get(1); }"),
            ("Other.cs", "class Other { int Get(int i) => i; int F() => Get(1); }"));
        var start = Git("rev-parse", "HEAD");
        Publish(("A.cs", "public class A { public int Get(int i) => i + 1; }"),
            ("Adopt.cs", "class Adopt { int F(A a) => a.Get(3); }"));
        var middle = Git("rev-parse", "HEAD");
        Publish(("Adopt.cs", "class Adopt { int F(A a) => a.Get(4); }"));
        var end = Git("rev-parse", "HEAD");
        Publish(("Stable.cs", "class Stable { }"));
        var data = History.Boundary(root.FullName, "A.cs#A.Get", end, 2, capture: true);
        var reading = data.Reading;
        Assert.Equal(end, reading.Revision);
        Assert.True(reading.WindowLimited);
        Assert.Equal([start, middle], reading.Timeline.Select(c => c.Parent));
        Assert.Equal([true, false], reading.Timeline.Select(c => c.ProviderEdited));
        Assert.Equal(["Adopt.cs", "Stable.cs"], reading.Rows.Select(r => r.Path));
        var adopt = reading.Rows[0];
        Assert.Equal(["added", "changed"], adopt.Cells.Select(c => Assert.Single(c.Changes).State));
        var changed = adopt.Cells[1].Changes[0];
        Assert.Equal("a.Get(3)", reading.Sites[changed.Before!.Value].Expression);
        Assert.Equal("a.Get(4)", reading.Sites[changed.After!.Value].Expression);
        var stable = reading.Rows[1].Cells[0];
        Assert.False(stable.Edited);
        var kept = Assert.Single(stable.Changes);
        Assert.Equal("retained", kept.State);
        Assert.True(kept.DeclarationChanged);
        Assert.All(reading.Sites, site =>
        {
            Assert.Equal("M:A.Get(System.Int32)", site.Symbol);
            Assert.Equal("A.cs", Assert.Single(site.Declarations).Path);
            Assert.Contains(site.Use.Blob, data.Files.Keys);
            Assert.Contains(site.Declarations[0].Blob, data.Files.Keys);
        });
        var removed = History.Boundary(root.FullName, "A.cs#A.Get", commits: 1).Reading;
        Assert.Equal("removed", removed.Rows[1].Cells[0].Changes[0].State);
        Assert.Empty(History.Boundary(root.FullName, "Adopt.cs#Adopt.F", end, 1).Reading.Rows);
    }

    [Fact]
    public void BoundaryResolvesLinkedPartialsOverloadsInterfacesAndTypeMentionsSeparately()
    {
        Publish(("Library/P.csproj", """<Project><ItemGroup><Compile Include="../Linked/Extra.cs" Link="X.cs"/></ItemGroup></Project>"""),
            ("Client/C.csproj", """<Project><ItemGroup><ProjectReference Include="../Library/P.csproj"/></ItemGroup></Project>"""),
            ("Library/P.cs", "public interface I { int F(int i); } public partial class P : I { public int F(string s) => 0; }"),
            ("Linked/Extra.cs", "public partial class P { public int F(int i) => i; }"),
            ("Client/C.cs", "class C { int Test(P p, I other) => p.F(1) + p.F(\"s\") + other.F(2); }"));
        Publish(("doc", "nothing changed in source"));
        var selection = History.Boundary(root.FullName, "Library/P.cs#P").Reading;
        Assert.Single(selection.Rows);
        Assert.Equal("Client/C.csproj", selection.Rows[0].Project);
        var type = Assert.Single(selection.Sites, s => s.Kind == "type");
        Assert.Equal(2, type.Declarations.Length);
        var integer = Assert.Single(selection.Sites, s => s.Symbol == "M:P.F(System.Int32)");
        Assert.Equal("Linked/Extra.cs", Assert.Single(integer.Declarations).Path);
        Assert.Equal("Library/P.csproj", integer.Project);
        Assert.DoesNotContain(selection.Sites, s => s.Expression == "other.F(2)");
        var selectedFile = History.Boundary(root.FullName, "Library/P.cs").Reading;
        Assert.DoesNotContain(selectedFile.Sites, s => s.Symbol == integer.Symbol);
        Assert.Contains(selectedFile.Sites, s => s.Symbol == "M:I.F(System.Int32)");
        var precise = History.Boundary(root.FullName, "Library/P.cs#" + integer.Symbol).Reading;
        Assert.Equal(integer.Symbol, Assert.Single(precise.Sites).Symbol);
    }

    [Fact]
    public void BoundarySeparatesChangesOfCallerSignatureFromChangesOfResolvedTarget()
    {
        Publish(("P.cs", "class P { public int Get(long i) => 0; }"),
            ("C.cs", "class C { int F(P p, int extra) => p.Get(1); }"));
        Publish(("C.cs", "class C { int F(P p) => p.Get(1); }"));
        Publish(("P.cs", "class P { public int Get(long i) => 0; public int Get(int i) => 1; }"));
        var report = History.Boundary(root.FullName, "P.cs#P.Get").Reading;
        var cells = Assert.Single(report.Rows).Cells;
        Assert.Equal("retained", Assert.Single(cells[0].Changes).State);
        var change = Assert.Single(cells[1].Changes);
        Assert.Equal("rebound", change.State);
        Assert.False(cells[1].Edited);
        Assert.Equal("M:P.Get(System.Int64)", report.Sites[change.Before!.Value].Symbol);
        Assert.Equal("M:P.Get(System.Int32)", report.Sites[change.After!.Value].Symbol);
    }

    [Fact]
    public void BoundaryDoesNotConfuseAnUnboundCallWithAConfirmedRemoval()
    {
        Publish(("Provider.cs", "public class Api { public int Read(int v) => v; }"),
            ("Consumer.cs", "class C { int Run(Api a) => a.Read(1); }"));
        Publish(("Provider.cs", "public class Api { public int Read(Missing v) => 0; }"));
        var data = History.Boundary(root.FullName, "Provider.cs#Api.Read").Reading;
        var cell = Assert.Single(Assert.Single(data.Rows).Cells);
        Assert.All(cell.Changes, change => Assert.Equal("unknown", change.State));
        Assert.Contains(data.Sites, s => s.Diagnostic != null && s.Declarations.Length == 0);
        Assert.NotEmpty(data.Diagnostics);
        Assert.Throws<ArgumentException>(() => History.Boundary(root.FullName, "../file.cs"));
        Assert.Throws<ArgumentException>(() => History.Boundary(root.FullName, "Provider.cs", commits: 129));
        Assert.Throws<OperationCanceledException>(() => History.Boundary(root.FullName, "Provider.cs", token: new(true)));
    }
}
