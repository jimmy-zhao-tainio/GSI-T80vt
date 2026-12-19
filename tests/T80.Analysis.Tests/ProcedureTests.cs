using Xunit;

namespace T80.Analysis.Tests;

public sealed class ProcedureTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GSI-Procedures-");

    private string Write(string text)
    {
        string path = Path.Combine(root.FullName, Guid.NewGuid() + ".cs");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void TheStagingCheckDoesNotAccountForAPublishedRead()
    {
        var before = Write("""
            class Publish {
                void Add() {
                    Check(staging);
                    Files.Move(staging, root);
                }
                void Replace() {
                    Check(staging);
                    Files.Replace(staging, root);
                    var value = Read(root);
                    Ensure(expected,
                        value);
                }
            }
            """);
        var after = Write("""
            class Publish {
                void Check(Path argument) { Validate(Read(argument)); }
                void Add() { Check(staging); Files.Move(staging, root); Check(root); }
                void Replace() { Check(staging); Files.Replace(staging, root); Check(root); }
            }
            """);
        Rule[] patterns = [
            new("check stage", "^Check[(]staging"),
            new("publish", "^Files[.](Move|Replace)[(]staging"),
            new("check root", "^(Ensure[(]expected, value|Check[(]root)"),
            new("extra", "^Other[(]")
        ];
        Report Compare(string path, int limit = 20) =>
            Procedures.Compare(path, "Publish.Add", path, "Replace", patterns, limit);
        var first = Compare(before);
        Assert.Equal(["check stage", "publish", "check root", "extra"], first.Rows.Select(r => r.Label));
        Assert.Equal(["absent", "present"], first.Rows[2].Cells.Select(c => c.State));
        Assert.Equal(new Evidence(before, 10, "Ensure(expected, value)", Original: "        Ensure(expected,"),
            Assert.Single(first.Rows[2].Cells[1].Sites));
        Assert.All(first.Rows[3].Cells, c => Assert.Equal("absent", c.State));

        var second = Compare(after, 3);
        Assert.Equal(4, second.Total);
        Assert.Equal(3, second.Rows.Length);
        Assert.All(second.Rows[2].Cells, c =>
        {
            Assert.Equal("present", c.State);
            Assert.Equal("Check(root)", c.Sites[0].Text);
            Assert.Contains(c.Sites, s => s.Text == "Read(argument)" && s.Context!.Contains("Possible helper"));
        });
    }

    [Fact]
    public void NestedFinalizersKeepTheirDepthWithoutSplittingTheCleanupRow()
    {
        var path = Write("""
            class X {
                void A() { try { } finally { gate?.Dispose(); } }
                void B() { try { } finally { try { } finally { gate?.Dispose(); } } }
            }
            """);
        var row = Assert.Single(Procedures.Compare(path, "A", path, "B", [], 10).Rows);
        Assert.All(row.Cells, c => Assert.Equal("conditional", c.State));
        Assert.Contains("finally / finally", row.Cells[1].Sites[0].Context);
        Assert.Equal("Different surrounding conditions", row.Detail);
    }

    [Fact]
    public void AFluentSuffixDoesNotClassifyItsReceiverTwice()
    {
        var path = Write("""
            class X {
                async Task A() {
                    await CheckAsync(root, token)
                        .ConfigureAwait(false);
                }
            }
            """);
        var r = Procedures.Failures(path, "A", [new("check", "^CheckAsync[(]root")], 5);
        Assert.Equal(3, Assert.Single(r.Rows).Cells[0].Sites[0].Line);
        var auto = Procedures.Failures(path, "A", [], 5);
        Assert.Equal(["CheckAsync", "ConfigureAwait"], auto.Rows.Select(row => row.Label));
        Assert.Equal(new Evidence(path, 4, "ConfigureAwait(false)", Original: "            .ConfigureAwait(false);"),
            auto.Rows[1].Cells[0].Sites[0]);
    }

    [Fact]
    public void AutomaticAlignmentKeepsRepeatedArgumentsAndUnknownCallsAndSkipsDeferredCode()
    {
        var path = Write("""
            class X {
                void A() {
                    void Local() { Unused(); }
                    var f = () => Deferred();
                    var s = nameof(Unrelated());
                    Visit(a); Send(Fetch()); Visit(b); if (ok) Strange();
                }
                void B() { Send(Fetch()); Visit(b); }
            }
            """);
        var r = Procedures.Compare(path, "A", path, "B", [], 10);
        Assert.Equal(["Visit", "Fetch", "Send", "Visit", "Strange"], r.Rows.Select(row => row.Label));
        Assert.Equal("absent", r.Rows[0].Cells[1].State);
        Assert.All(r.Rows[3].Cells, c => Assert.Equal("Visit(b)", c.Sites[0].Text));
        Assert.Equal("conditional", r.Rows[4].Cells[0].State);
        Assert.Contains("if (ok)", r.Rows[4].Cells[0].Sites[0].Context);
        Assert.Contains(r.Notes, n => n.Contains("unresolved"));
    }

    [Fact]
    public void ReorderedStepsRemainVisibleAndCatchBodiesDoNotFillOrdinaryGaps()
    {
        var path = Write("""
            class X {
                void A() { First(); Last(); try { Check(); } catch { } }
                void B() { Last(); First(); try { } catch { Check(); } }
            }
            """);
        var r = Procedures.Compare(path, "A", path, "B", [], 10);
        Assert.Equal(5, r.Total);
        Assert.Single(r.Rows, row => row.Cells.All(c => c.State == "present"));
        var checks = r.Rows.Where(row => row.Label == "Check").ToArray();
        Assert.Equal(2, checks.Length);
        Assert.All(checks, row => Assert.Single(row.Cells, c => c.State == "absent"));
        Assert.Contains(checks, row => row.Cells[1].State == "conditional");
    }

    [Fact]
    public void ConditionalFluentSuffixAndLocalHelperAreSeparateFromTheDirectReceiver()
    {
        var path = Write("""
            class X {
                void A() {
                    void Seal() { Stamp(); }
                    Acquire()?.Commit();
                    Seal();
                }
            }
            """);
        var r = Procedures.Failures(path, "A", [new("get", "^Acquire"), new("end", "^Commit"), new("seal", "^Seal")], 5);
        Assert.Equal(["get", "end", "seal"], r.Rows.Select(row => row.Label));
        Assert.Equal("conditional", r.Rows[1].Cells[0].State);
        Assert.Contains(r.Rows[2].Cells[0].Sites, s => s.Text == "Stamp()");
    }

    [Fact]
    public void AmbiguousHelpersDoNotInventEvidenceAndOverloadsRequireSelection()
    {
        var path = Write("""
            class X {
                void A(int i) => Helper(i);
                void A(string s) => Helper(s);
                void Helper(int i) => Save();
                void Helper(string s) => Ignore();
            }
            """);
        Assert.Throws<ArgumentException>(() => Procedures.Failures(path, "X.A", [], 5));
        var row = Assert.Single(Procedures.Compare(path, "X.A:2", path, "A:3", [], 5).Rows);
        Assert.All(row.Cells, c =>
        {
            Assert.Single(c.Sites);
            Assert.Contains("Ambiguous", c.Detail);
        });
    }

    [Fact]
    public void FailureCandidatesRespectTryExtentsFiltersAndExecutingCleanup()
    {
        var path = Write("""
            class X {
                void Run() {
                    Start();
                    try {
                        try { Publish(); }
                        catch (E e) when (Accept(e)) { if (safe) Restore(); throw; }
                        finally { Close(); }
                    }
                    catch { Abort(); }
                    finally { resource?.Dispose(); }
                }
            }
            """);
        var report = Procedures.Failures(path, "Run", [], 30);
        Cell[] For(string label) => report.Rows.Single(r => r.Label == label).Cells;
        Assert.Equal("absent", For("Start")[1].State);
        Assert.Equal("unknown", For("Accept")[1].State);
        Assert.Equal("conditional", For("Publish")[1].State);
        Assert.Equal(["catch (E e) when (Accept(e))", "Restore()", "throw;", "catch", "Abort()"],
            For("Publish")[1].Sites.Select(s => s.Text));
        Assert.Contains("if (safe)", For("Publish")[1].Sites[1].Context);
        Assert.Equal(["catch", "Abort()"], For("Restore")[1].Sites.Select(s => s.Text));
        Assert.Equal(["finally", "Close()", "finally", "resource?.Dispose()"],
            For("Restore")[2].Sites.Select(s => s.Text));
        Assert.Equal(["finally", "resource?.Dispose()"], For("Close")[2].Sites.Select(s => s.Text));
        Assert.Equal("absent", For("Dispose")[2].State);
        var filtered = Procedures.Failures(path, "Run", [new("write", "^Publish"), new("erase", "^Erase")], 3);
        Assert.Equal(["write", "erase"], filtered.Rows.Select(r => r.Label));
        Assert.Contains(filtered.Rows[0].Cells[1].Sites, s => s.Text == "Restore()");
        Assert.Equal(["absent", "unknown", "unknown"], filtered.Rows[1].Cells.Select(c => c.State));
    }

    [Fact]
    public void MalformedInputAndUnsupportedPatternsCannotAppearAsAbsent()
    {
        var path = Write("class X { void Run() { Broken( } }");
        Assert.Throws<InvalidDataException>(() => Procedures.Failures(path, "Run", [], 4));
        Assert.Throws<NotSupportedException>(() =>
            Procedures.Failures(path, "Run", [new("bad", "(?=Run)")], 4));
    }

    public void Dispose() => root.Delete(true);
}
