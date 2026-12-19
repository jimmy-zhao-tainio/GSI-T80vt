using Xunit;

namespace T80.Analysis.Tests;

public sealed class ConsumersTests : IDisposable
{
    private readonly DirectoryInfo tree = Directory.CreateTempSubdirectory("Consumers ");

    private string Write(string file, string text)
    {
        string path = Path.GetFullPath(file, tree.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static Cell[] Row(Report report, string name) => report.Rows.Single(row => row.Label == name).Cells;

    [Fact]
    public void NamedPredicateGroupsCanCollectDifferentSpellingsWithoutChangingTheDefault()
    {
        var file = Write("cases.cs", """
            class A {
                bool Late(Invoice x) => x.Due < today;
                bool Expired(Record r) => today > r.Deadline;
                bool Future(Invoice a) => a.Due > today;
            }
            """);
        Assert.Empty(Consumers.Duplicates(file, 3, 10).Rows);
        var report = Consumers.Duplicates(file, 3, 10,
            [new("past due", "[.] Due < today|today > .* [.] Deadline")]);
        var row = Assert.Single(report.Rows);
        Assert.Equal("past due", row.Label);
        Assert.Equal(2, row.Cells[0].Count);
        Assert.Equal([2, 3], row.Cells[0].Sites.Select(s => s.Line));
    }

    [Fact]
    public void AlphaRenamingKeepsTheRelationshipBetweenUsesAndRetainsMemberNamesAndConstants()
    {
        string a = Write("a.cs", """
            class First {
                bool Eligible(Order x) {
                    if (x.Total > 0 && x.Enabled) return x.Confirm();
                    return false;
                }
            }
            """);
        string b = Write("b.cs", """
            class Second {
                bool Run() {
                    var item = Load();
                    if (item.Total > 0 &&
                        item.Enabled) return item.Confirm();
                    return false;
                }
                bool Different(Order x, Order y) => x.Total > 0 && y.Enabled;
                bool OtherMember(Order x) => x.Total > 0 && x.Ready;
                bool OtherLiteral(Order x) => x.Total > 1 && x.Enabled;
            }
            """);
        Write("c.cs", "class Third { bool Check(Order o) => o.Total > 0 && o.Enabled; }");
        var report = Consumers.Duplicates(tree.FullName, 6, 20);
        Assert.Equal(2, report.Total);
        Assert.StartsWith("decision", report.Rows[0].Label);
        Assert.StartsWith("predicate", report.Rows[1].Label);
        var decisions = Assert.Single(report.Rows[0].Cells);
        Assert.Equal([(a, 3), (b, 4)], decisions.Sites.Select(e => (e.Path, e.Line)));
        Assert.Equal("3 occurrences", report.Rows[1].Cells[0].Detail);
        var cut = Consumers.Duplicates(tree.FullName, 6, 1);
        Assert.Equal(2, cut.Total);
        Assert.Single(cut.Rows);
        Assert.Empty(Consumers.Duplicates(tree.FullName, 80, 10).Rows);
    }

    [Fact]
    public void TheSameGuardCanAppearInAnInitializerAnIfOrABooleanReturn()
    {
        var path = Write("checks.cs", """
            class Checks {
                bool Allowed(Row x) => policy.Accept(x.Value);
                void Consume(Row row) {
                    if (policy.Accept(row.Value)) Run();
                    var valid = row.Count > 10;
                    if ((row.Count > 10)) Run();
                }
                object Read(Row x) => policy.Accept(x.Value);
            }
            """);
        var report = Consumers.Duplicates(path, 4, 10);
        Assert.Equal(2, report.Total);
        Assert.All(report.Rows, row => Assert.Equal("2 occurrences", row.Cells[0].Detail));
    }

    [Fact]
    public void ContractTermsAreWholeCaseSensitiveTokensWithPhysicalLineEvidence()
    {
        string left = Write("left.cs", """
            #line 100 "fiction.cs"
            class Reader {
                string Read() => item.Required;
                string Label() => "\u004dode";
            }
            """);
        string right = Write("right.cs", """
            // Required, Mode
            class Writer {
                string Label() => "Mode";
                string Other() => "Required field";
                bool IsRequired => required;
            }
            """);
        var report = Consumers.Contracts([left, right], ["Mode", "Required", "Missing"], 10);
        Assert.Equal("Required", report.Rows[0].Label);
        Assert.Equal(["present", "absent"], Row(report, "Required").Select(c => c.State));
        var hit = Assert.Single(Row(report, "Required")[0].Sites);
        Assert.Equal((left, 3), (hit.Path, hit.Line));
        Assert.Contains("item.Required", hit.Text);
        Assert.All(Row(report, "Mode"), c => Assert.Equal("present", c.State));
        Assert.All(Row(report, "Missing"), c => Assert.Equal("absent", c.State));
    }

    [Fact]
    public void EscapeInAnEditorBindingDoesNotExcludeTheWholeFile()
    {
        var a = Write("bindings.cs", """class Keys { char Cancel() => '\e'; }""");
        var b = Write("consumer.cs", "class Consumer {}");
        var report = Consumers.Contracts([a, b], ["Cancel"], 10);
        Assert.Equal(["present", "absent"], Row(report, "Cancel").Select(c => c.State));
        var snapshot = Sources.Capture(report);
        var site = Assert.Single(snapshot.Lines);
        Assert.Contains("Cancel", site.Names);
        Assert.Equal(File.ReadAllText(a), site.Text);
    }

    [Fact]
    public void MissingMalformedAndPartialScopesDoNotAssertAbsence()
    {
        string good = Write("a.cs", "class Consumer { }");
        string broken = Write("b.cs", "class Missing {");
        var report = Consumers.Contracts([good, broken, Path.Combine(tree.FullName, "gone.cs"), tree.FullName],
            ["Consumer", "Missing"], 10);
        Assert.Equal(["present", "unknown", "unknown", "present"], Row(report, "Consumer").Select(c => c.State));
        Assert.Equal(["absent", "unknown", "unknown", "unknown"], Row(report, "Missing").Select(c => c.State));
        Assert.Contains(report.Notes, note => note.Contains("syntax error"));
    }

    [Fact]
    public void CallerRulesSeparateCallsAssignmentsAndControlFromTextAndDeclarations()
    {
        string cli = Write("tool/Main.cs", """
            using System.Data;
            class Command {
                void Execute(Row row) {
                    if (row.Valid) row.Request?.Store?.Save();
                    row.Done = true;
                    File.WriteAllText("x", row.Text);
                    var connection = new SqlConnection();
                }
            }
            """);
        string service = Write("api/Service.cs", """
            class Service {
                void Save() { Log("File.WriteAllText"); } // if (row.Valid) row.Done = true;
                string Read(Row row) => row.Done;
            }
            """);
        var report = Consumers.Boundaries([Path.GetDirectoryName(cli)!, service],
        [
            new("output", "call:^File[.]Write"),
            new("assignment", "set:^row[.]Done$"),
            new("control", "control:^if$"),
            new("create", "new:^SqlConnection$"),
            new("import", "using:^System[.]Data$"),
            new("write", "call:^row[.]Request[.]Store[.]Save$"),
            new("owner", "declare:^Save$"),
            new("read", "ref:^row[.]Done$")
        ], 20);
        foreach (var label in new[] { "owner", "read" })
            Assert.Equal(["absent", "present"], Row(report, label).Select(c => c.State));
        foreach (var label in new[] { "output", "assignment", "control", "create", "import", "write" })
            Assert.Equal(["present", "absent"], Row(report, label).Select(c => c.State));
        var hit = Assert.Single(Row(report, "output")[0].Sites);
        Assert.Equal((cli, 6), (hit.Path, hit.Line));
        Assert.Contains("Execute", hit.Context);
    }

    [Fact]
    public void LimitsCapExamplesAndRowsWhileKeepingCounts()
    {
        string a = Write("a.cs", "class A { void Main() {\n" + string.Concat(Enumerable.Repeat("Run();\n", 12)) + "} }");
        string b = Write("b.cs", "class B { }");
        var report = Consumers.Boundaries([a, b], [new("calls", "^Run$"), new("other", "^Other$")], 1);
        var hits = Assert.Single(report.Rows).Cells[0];
        Assert.Equal(2, report.Total);
        Assert.Equal(3, hits.Sites.Length);
        Assert.Equal("12 matches", hits.Detail);
        Assert.Throws<ArgumentException>(() => Consumers.Contracts([a], ["X"], 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Consumers.Duplicates(a, 2, 1));
        Assert.Throws<NotSupportedException>(() => Consumers.Boundaries([a, b], [new("bad", @"(\w+)\1")], 1));
    }

    public void Dispose() => tree.Delete(true);
}
