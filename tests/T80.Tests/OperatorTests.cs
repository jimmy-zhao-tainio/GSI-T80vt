using System.Security.Cryptography;
using System.Text;
using T80.Dml;
using Xunit;

namespace T80.Tests;

public sealed class OperatorTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("T80OperatorTests-");
    private string FileName => Path.Combine(folder.FullName, "trial.db");
    public void Dispose() => folder.Delete(recursive: true);

    private static readonly Definition Rules = Definition.Parse("""
        <dml version="1" name="qualification">
          <signal name="duration" unit="ms" />
          <signal name="reference" unit="ms" />
          <signal name="heat" unit="degC" />
          <watch name="slow" left="duration" op="gt" right="reference" factor="2" offset="5" consecutive="3" />
          <watch name="hot" left="heat" op="ge" offset="80" consecutive="2" />
        </dml>
        """);

    private const string Header = "subject\tstep\tduration\treference\theat\n";
    private static StringReader Rows(params string[] data) => new(Header + string.Join('\n', data) + "\n");

    [Fact]
    public void MissingValuesBreakOnlyDependentRunsAndGapsResetConsecutiveSteps()
    {
        string id;
        using (var db = Workspace.Create(FileName, Rules))
        {
            id = db.Id;
            Assert.Equal(0, db.Head);
            var first = db.Append("first", Rows(
                "a\t6\t26\t10\t40",
                "a\t7\t26\t10\t90",
                "b\t0\t25\t10\t20",
                "a\t8\t26\t?\t80",
                "b\t1\t26\t10\t30",
                "a\t9\t26.5\t10\t?",
                "b\t2\t26\t10\t40",
                "b\t3\t?\t?\t20",
                "a\t13\t26\t10\t50",
                "a\t14\t26\t10\t?"), expectedHead: 0);
            Assert.Equal(1, first.Revision);
            Assert.Equal(10, first.Rows);
            Assert.Null(db.Find("main", "slow", "a"));
            Assert.Null(db.Find("main", "slow", "b"));
            Assert.Equal(new Finding("a", "hot", 7, 8, 1), db.Find("main", "hot", "a"));
        }

        using (var db = Workspace.Open(FileName, write: true))
        {
            Assert.Equal(id, db.Id);
            Assert.Equal(Rules.Id, db.GetBranch("main").Definition.Id);
            db.Append("second", Rows("a\t15\t26\t10\t80", "a\t16\t27\t10\t90",
                "a\t17\t25\t10\t90", "a\t18\t27\t10\t90", "a\t19\t27\t10\t90", "a\t20\t27\t10\t90"), 1);
            db.Fork("main", "replay", Rules);
        }

        using var read = Workspace.Open(FileName);
        Assert.Equal(new Finding("a", "slow", 13, 15, 2), read.Find("main", "slow", "a"));
        Assert.Equal(new Finding("a", "hot", 7, 8, 1), read.Find("main", "hot", "a"));
        Assert.Equal(new Finding("a", "slow", 13, 15, 2), read.Find("replay", "slow", "a"));
        Assert.Null(read.Find("main@1", "slow", "a"));
        var then = read.ReadFleet("main@1");
        Assert.Equal(10, then.Rows);
        Assert.Equal(new[] { "slow", "hot" }, then.Watches.ToArray());
        var a = then.Members.Single(m => m.Subject == "a");
        Assert.Equal(14, a.LastStep);
        Assert.Equal(3, a.Gaps);
        Assert.Equal(3, a.Unknown);
        Assert.Equal(new long?[] { null, 8 }, a.First.ToArray());
        var b = then.Members.Single(m => m.Subject == "b");
        Assert.Equal(0, b.Gaps);
        Assert.Equal(1, b.Unknown);
        var now = read.ReadFleet("main");
        Assert.Equal(16, now.Rows);
        Assert.Equal(new long?[] { 15, 8 }, now.Members.Single(m => m.Subject == "a").First.ToArray());

        var trace = read.Trace("main@1", "a", 8, 2);
        Assert.Equal(new long[] { 8, 9 }, trace.Select(row => row.Step));
        Assert.Equal(new double?[] { 26, null, 80 }, trace[0].Values.ToArray());
        Assert.Equal(new double?[] { 26.5, 10, null }, trace[1].Values.ToArray());
        Assert.Empty(read.Trace("main@1", "a", 15, 10));
        Assert.Equal(2, Assert.Single(read.Trace("main", "a", 15, 1)).Revision);
    }

    [Fact]
    public void BadLastRowRollsBackSamplesFindingsRunsAndReceiptBeforeRetry()
    {
        using (var db = Workspace.Create(FileName, Rules))
        {
            db.Append("seed", Rows("a\t0\t26\t10\t80"));
            Assert.Throws<InvalidDataException>(() => db.Append("retry", Rows(
                "a\t1\t26\t10\t80", "a\t2\t26\t10\t80", "b\t0\t1\t2\t3", "a\t2\t3\t4\t5")));
            Assert.Equal(1, db.Head);
        }

        using var reopened = Workspace.Open(FileName, write: true);
        Assert.Equal("seed", Assert.Single(reopened.Batches()).Label);
        Assert.Equal("a", Assert.Single(reopened.ReadFleet("main").Members).Subject);
        Assert.Single(reopened.Trace("main", "a", 0, 10));
        Assert.Null(reopened.Find("main", "slow", "a"));
        Assert.Null(reopened.Find("main", "hot", "a"));
        Assert.Throws<InvalidDataException>(() => reopened.Append("seed", Rows("a\t1\t26\t10\t80")));
        Assert.Throws<InvalidDataException>(() => reopened.Append("retry", Rows("a\t1\t26\t10\t80"), 0));
        Assert.Throws<InvalidDataException>(() => reopened.Append("retry", Rows("a\t0\t26\t10\t80")));
        var receipt = reopened.Append("retry", Rows("a\t1\t26\t10\t80"), 1);
        Assert.Equal(2, receipt.Revision);
        Assert.Equal(receipt, Assert.Single(reopened.Batches(1)));
        Assert.Null(reopened.Find("main", "slow", "a"));
        Assert.Equal(new Finding("a", "hot", 0, 1, 2), reopened.Find("main", "hot", "a"));
    }

    [Fact]
    public void ForkReplaysEarlierCutsAndContinuesUnfinishedRunsOnTheSharedStream()
    {
        var alternate = Rules with
        {
            Name = "alternate",
            Watches = [
                new("slow", "duration", "gt", "reference", 1, 5, 2),
                new("high", "duration", "ge", null, 1, 27, 3)
            ]
        };

        using (var db = Workspace.Create(FileName, Rules))
        {
            db.Append("start", Rows("a\t0\t14\t10\t20", "a\t1\t17\t10\t20", "a\t2\t17\t10\t20"));
            db.Append("next", Rows("a\t3\t27\t10\t20", "a\t4\t27\t10\t20"));
            var branch = db.Fork("main", "variant", alternate);
            Assert.Equal("main", branch.Parent);
            Assert.Equal(2, branch.CreatedAt);
            Assert.Equal(2, db.Head);
            Assert.Empty(db.ReadFleet("variant@0").Members);
            Assert.Equal(new Finding("a", "slow", 1, 2, 1), db.Find("variant@1", "slow", "a"));
            Assert.Null(db.Find("main@1", "slow", "a"));
            Assert.Null(db.Find("variant", "high", "a"));
        }

        using (var db = Workspace.Open(FileName, write: true))
            db.Append("later", Rows("a\t5\t27\t10\t20", "b\t30\t16\t10\t20", "b\t31\t16\t10\t20"), 2);

        using var read = Workspace.Open(FileName);
        Assert.Equal(alternate.Id, read.GetBranch("variant").Definition.Id);
        Assert.Equal(new Finding("a", "slow", 3, 5, 3), read.Find("main", "slow", "a"));
        Assert.Equal(new Finding("a", "slow", 1, 2, 1), read.Find("variant", "slow", "a"));
        Assert.Equal(new Finding("a", "high", 3, 5, 3), read.Find("variant", "high", "a"));
        Assert.Equal(new Finding("b", "slow", 30, 31, 3), read.Find("variant", "slow", "b"));
        Assert.Null(read.Find("variant@2", "high", "a"));
        Assert.Single(read.ReadFleet("variant@2").Members);
        Assert.Equal(2, read.ReadFleet("variant").Members.Count);
        Assert.Equal(8, read.ReadFleet("main").Rows);
        Assert.Equal(8, read.ReadFleet("variant").Rows);
    }

    [Fact]
    public void ArithmeticOverflowDuringForkOrAppendLeavesEveryBranchUnchanged()
    {
        var extreme = Rules with { Watches = [Rules.Watches[0] with { Factor = double.MaxValue }] };
        using var db = Workspace.Create(FileName, Rules);
        db.Append("start", Rows("a\t0\t26\t10\t80"));
        Assert.Throws<InvalidDataException>(() => db.Fork("main", "bad", extreme));
        Assert.Single(db.Branches());

        var large = Rules with { Watches = [Rules.Watches[0] with { Factor = 100 }] };
        db.Fork("main", "large", large);
        Assert.Throws<InvalidDataException>(() => db.Append("next", Rows("a\t1\t26\t10\t80", "b\t0\t26\t1e307\t80")));
        Assert.Equal(1, db.Head);
        Assert.Null(db.Find("main", "hot", "a"));
        Assert.Single(db.ReadFleet("large").Members);
        db.Append("next", Rows("a\t1\t26\t10\t80"));
        Assert.Equal(new Finding("a", "hot", 0, 1, 2), db.Find("main", "hot", "a"));
    }

    [Fact]
    public void CountAndDigestCheckTheEntireBatchBeforeCommitting()
    {
        const string canonical = Header + "a\t0\t26\t10\t80\na\t1\t?\t10\t90\n";
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        using (var db = Workspace.Create(FileName, Rules))
        {
            Assert.Throws<InvalidDataException>(() => db.Append("load", new StringReader(canonical),
                expectedRows: 3, expectedDigest: digest));
            Assert.Throws<InvalidDataException>(() => db.Append("load", new StringReader(canonical.Replace("26", "26.0")),
                expectedRows: 2, expectedDigest: digest));
            Assert.Equal(0, db.Head);
            Assert.Empty(db.Trace("main", "a", 0, 10));
            Assert.Empty(db.Batches());

            var input = new StringReader(canonical.TrimEnd('\n').ReplaceLineEndings("\r\n"));
            var result = db.Append("load", input, expectedHead: 0, expectedRows: 2, expectedDigest: digest);
            Assert.Equal(new Receipt(1, "load", 2, digest), result);
        }

        using var read = Workspace.Open(FileName);
        Assert.Equal(new Receipt(1, "load", 2, digest), Assert.Single(read.Batches()));
        Assert.Equal(new Finding("a", "hot", 0, 1, 1), read.Find("main", "hot", "a"));
    }

    [Fact]
    public void FreezePinsAnAlternativeAndStopsEvaluatingItsRules()
    {
        using (var db = Workspace.Create(FileName, Rules))
        {
            db.Append("first", Rows("a\t0\t26\t10\t80"));
            db.Fork("main", "trial", Rules with { Watches = [Rules.Watches[0] with { Factor = 100 }, Rules.Watches[1]] });
            Assert.Throws<InvalidDataException>(() => db.Freeze("main", 1));
            Assert.Throws<InvalidDataException>(() => db.Freeze("trial", 0));
            Assert.Null(db.GetBranch("trial").FrozenAt);
            Assert.Equal(1, db.Freeze("trial", 1));
            Assert.Throws<InvalidDataException>(() => db.Freeze("trial", 1));

            // This reference would overflow only the frozen rule's factor.
            db.Append("second", Rows("a\t1\t26\t10\t90", "b\t0\t26\t1e307\t80"), 1);
        }

        using var read = Workspace.Open(FileName);
        Assert.Equal(2, read.Head);
        Assert.Equal(1, read.GetBranch("trial").FrozenAt);
        Assert.Equal(1, read.ReadFleet("trial").Revision);
        Assert.Empty(read.ReadFleet("trial@0").Members);
        Assert.Single(read.Trace("trial", "a", 0, 10));
        Assert.Null(read.Find("trial", "hot", "a"));
        Assert.Throws<InvalidDataException>(() => read.ReadFleet("trial@2"));
        Assert.Equal(new Finding("a", "hot", 0, 1, 2), read.Find("main", "hot", "a"));
    }

    [Fact]
    public void NotesKeepTheirOriginalPinsAndRepliesRequireTheSameSubjectAndWatch()
    {
        const string text = "Check Δ at 80 °C";
        using (var db = Workspace.Create(FileName, Rules))
        {
            db.Append("one", Rows("a\t0\t26\t10\t80", "b\t0\t26\t10\t80"));
            var parent = db.Point("main", "hot", "a", text);
            Assert.Equal(new Note(1, "main@1", "hot", "a", text, null), parent);
            db.Append("two", Rows("a\t1\t26\t10\t80"));
            Assert.Throws<InvalidDataException>(() => db.Point("main", "hot", "a", "missing", 99));
            Assert.Throws<InvalidDataException>(() => db.Point("main", "hot", "b", "wrong subject", parent.Number));
            Assert.Throws<InvalidDataException>(() => db.Point("main", "slow", "a", "wrong watch", parent.Number));
            Assert.Throws<InvalidDataException>(() => db.Point("main@0", "hot", "a", "before first sample"));
            var reply = db.Point("main", "hot", "a", "Confirmed", parent.Number);
            Assert.Equal(new Note(2, "main@2", "hot", "a", "Confirmed", 1), reply);
            Assert.Equal(2, db.Head);
        }

        using var read = Workspace.Open(FileName);
        Assert.Equal(new Note[] { new(1, "main@1", "hot", "a", text, null),
            new(2, "main@2", "hot", "a", "Confirmed", 1) }, read.Notes());
        Assert.Equal(2, Assert.Single(read.Notes(after: 1)).Number);
        Assert.Empty(read.Notes(after: 2));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void ChangesResumeWithinOneRevisionWithoutSkippingSubjectsOrWatches(int size)
    {
        using var db = Workspace.Create(FileName, Rules);
        db.Append("prior", Rows("x\t0\t1\t2\t80", "x\t1\t1\t2\t80"));
        db.Append("many", Rows(
            "z\t5\t26\t10\t80", "z\t6\t26\t10\t80", "z\t7\t26\t10\t80",
            "a\t1\t26\t10\t80", "a\t2\t26\t10\t80", "a\t3\t26\t10\t80"));
        db.Append("last", Rows("b\t8\t1\t2\t80", "b\t9\t1\t2\t80"));
        Finding[] expected = [
            new("a", "hot", 1, 2, 2), new("a", "slow", 1, 3, 2),
            new("z", "hot", 5, 6, 2), new("z", "slow", 5, 7, 2),
            new("b", "hot", 8, 9, 3)
        ];
        Finding? cursor = null;
        foreach (var chunk in expected.Chunk(size))
        {
            var page = db.Changes("main@3", after: 1, limit: size, cursor: cursor);
            Assert.Equal(chunk, page);
            if (cursor == null) db.Append("future", Rows("c\t0\t1\t2\t80", "c\t1\t1\t2\t80"));
            cursor = page[^1];
        }
        Assert.Empty(db.Changes("main@3", 1, size, cursor));
        Assert.Equal(expected.Where(f => f.Watch == "slow"), db.Changes("main@3", 1, 10, watch: "slow"));
        Assert.Throws<InvalidDataException>(() => db.Changes("main@3", 1, 10, watch: "missing"));
        Assert.Equal(new Finding("c", "hot", 0, 1, 4), Assert.Single(db.Changes("main", 3, size)));
    }

    [Fact]
    public void InvalidCutsSignalLayoutsAndBatchesDoNotAdvanceTheWorkspace()
    {
        using var db = Workspace.Create(FileName, Rules);
        foreach (string reference in new[] { "main@-1", "main@1", "main@", "main@0@0", "absent@0" })
            Assert.Throws<InvalidDataException>(() => db.ReadFleet(reference));
        var reordered = Rules with { Signals = Rules.Signals.Reverse().ToArray() };
        var otherUnit = Rules with { Signals = [Rules.Signals[0], Rules.Signals[1], new("heat", "K")] };
        Assert.Throws<InvalidDataException>(() => db.Fork("main", "reordered", reordered));
        Assert.Throws<InvalidDataException>(() => db.Fork("main", "other", otherUnit));
        Assert.Single(db.Branches());

        foreach (string bad in new[]
        {
            Header.Replace("reference\theat", "heat\treference") + "a\t1\t2\t3\t4\n",
            Header + "a\t1\t2\t3\n",
            Header + "a\t-1\t2\t3\t4\n",
            Header + "a\t1.5\t2\t3\t4\n",
            Header + "a\t1\tNaN\t3\t4\n",
            Header + "a\t1\t2\t1e309\t4\n",
            Header + "a\t8\t2\t3\t4\na\t7\t2\t3\t4\n"
        })
            Assert.Throws<InvalidDataException>(() => db.Append("invalid", new StringReader(bad)));
        Assert.Equal(0, db.Head);
        Assert.Empty(db.Batches());
        Assert.Empty(db.ReadFleet("main").Members);
    }
}
