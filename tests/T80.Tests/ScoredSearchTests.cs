using T80.Correlation;
using Xunit;

namespace T80.Tests;

public sealed class ScoredSearchTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GSI-Search-");

    private string Write(string name, string text)
    {
        string path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static SourceIndex Read(string path) => SourceIndex.Read(path, new(), default);

    private static Weights Table(Func<double, double, double, double, double> score)
    {
        var table = new byte[6561];
        for (int i = 0; i < table.Length; i++)
            table[i] = (byte)Math.Round(255 * score(i / 729 / 8d, i / 81 % 9 / 8d, i / 9 % 9 / 8d, i % 9 / 8d));
        return new(0, 0, 0, 0, table);
    }

    private static SearchFamily[] Run(SourceIndex x, SourceIndex y, Weights weights, double minimum) =>
        ScoredSearch.Run(x, y, weights, minimum, _ => { }, default);

    [Fact]
    public void EverySmallRectangleAgreesWithCoordinateScoresIncludingTiesAndLowSimilarity()
    {
        string[] lines = ["A();", "B(x);", "return 4;", "if (x) {", "C(a,b);", "while (z) D();", "42", "E();"];
        var inputs = Enumerable.Range(0, lines.Length + 1)
            .Select(i => Read(Write($"{i}.cs", string.Join('\n', lines.Take(i))))).ToArray();
        var inverse = Table((t, s, c, n) => 1 - (t + s + c + n) / 4);
        var zeros = Table((_, _, _, _) => 0);
        foreach (var x in inputs)
        foreach (var y in inputs)
        foreach (var (w, minimum) in new[] { (Weights.Structure, .35), (inverse, .55), (zeros, 0d) })
        {
            var expected = new List<(int X, int Y, float Score)>();
            for (int i = 0; i < x.Points.Length; i++)
            for (int j = 0; j < y.Points.Length; j++)
            {
                if (ReferenceEquals(x, y) && i >= j) continue;
                float score = CorrelationRenderer.Score(x.Points[i].Print, y.Points[j].Print, w);
                if (score >= minimum) expected.Add((i, j, score));
            }
            long visited = -1;
            var families = ScoredSearch.Run(x, y, w, minimum, n => visited = n, default);
            Assert.Equal(x == y ? (long)x.Points.Length * (x.Points.Length - 1) / 2 :
                (long)x.Points.Length * y.Points.Length, visited);
            var actual = families.SelectMany(f => f.Members).OrderBy(p => p.X).ThenBy(p => p.Y);
            Assert.Equal(expected, actual.Select(p => (p.X, p.Y, p.Score)));
            static void Ranked(IEnumerable<SearchPair> pairs) =>
                Assert.Equal(pairs.OrderByDescending(p => p.Score).ThenBy(p => p.X).ThenBy(p => p.Y), pairs);
            Ranked(families.Select(f => f.Members[0]));
            foreach (var family in families) Ranked(family.Members);
        }
    }

    [Fact]
    public void RawChannelsDoNotQuantizeAndAbsentChannelsCompareEqual()
    {
        var a = new Fingerprint(1UL << 63, 3, 0, 7);
        var b = new Fingerprint((1UL << 63) | 3, 4, 0, 1 | 8);
        Assert.Equal([.5, 0, 1, .4], ScoredSearch.Channels(a, b));
    }

    [Fact]
    public void SixteenWitnessesJoinEvenWhenTheExceptionIsInTheMiddleAndGapsStayIndependent()
    {
        SourceIndex Receivers(string different) => Read(Write("receivers.cs",
            string.Concat(Enumerable.Range(0, 17).Select(i =>
                $"Decode(p{i});\nBegin(p{i});\n" + (i == 8 ? different : $"Validate(p{i});\n") +
                $"Commit(p{i});\nEnd(p{i});\n"))));
        var disagreement = Table((t, s, c, _) => c * c * (1 - t * s));
        var zeros = Table((_, _, _, _) => 0);
        var missing = Receivers("");
        var gap = Assert.Single(missing.FindGaps(missing, 16, default));
        Assert.Equal(16, gap.Support);
        Assert.Empty(Run(missing, missing, zeros, .001));
        Assert.Equal(gap, Assert.Single(missing.FindGaps(missing, 16, default)));

        var changed = Receivers("Record(p8, false);\n");
        Assert.Empty(changed.FindGaps(changed, 16, default));
        Assert.Empty(Run(changed, changed, zeros, .001));
        var winner = Run(changed, changed, disagreement, .5)[0];
        Assert.Equal(16, winner.Streaks);
        Assert.Equal(16, winner.Members.Length);
        const int exception = 8 * 5 + 2;
        Assert.All(winner.Members, p => Assert.True(p.X == exception || p.Y == exception));
        Assert.Equal(Enumerable.Range(0, 17).Where(i => i != 8).Select(i => i * 5 + 2),
            winner.Members.Select(p => p.X == exception ? p.Y : p.X).Order());
    }

    [Fact]
    public void ThreeCopiesAndAnIndependentChangeSwapRanksWithTheComparison()
    {
        static string Receiver(string middle) => $"Decode(x);\nBegin(x);\n{middle}\nCommit(x);\nEnd(x);";
        static string Other(string middle) => $"Init(y);\nOpen(y);\n{middle}\nFlush(y);\nClose(y);";
        for (int i = 0; i < 3; i++) Write($"X/a{i}.cs", Receiver("Validate(x);"));
        Write("Y/a.cs", Receiver("Record(x, false);"));
        Write("X/b.cs", Other("Check(y);"));
        Write("Y/b.cs", Other("Ignore(y);"));
        var x = Read(Path.Combine(root.FullName, "X"));
        var y = Read(Path.Combine(root.FullName, "Y"));
        SearchFamily[] Ranked(bool preferShape) => Run(x, y,
            Table((t, s, c, _) => c == 1 && t < 1 ? (s == 1) == preferShape ? 1 : .9 : 0), .8);
        var a = Ranked(false);
        var b = Ranked(true);
        Assert.Equal([3, 1], a.Select(f => f.Streaks));
        Assert.Equal([1, 3], b.Select(f => f.Streaks));
        Assert.Equal([(2, 2), (7, 2), (12, 2)], a[0].Members.Select(p => (p.X, p.Y)));
        Assert.Equal([(17, 7)], a[1].Members.Select(p => (p.X, p.Y)));
        Assert.Equal(a[0].Members.Select(p => p.X), b[1].Members.Select(p => p.X));
        Assert.Equal(a[1].Members[0].X, b[0].Members[0].X);
    }

    [Fact]
    public void FortyAlignedLinesFormOneStreakButTheNextFileStartsANewOne()
    {
        string Lines(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"Call{i}();\n\n"));
        Write("X/first.cs", Lines(40));
        Write("X/second.cs", Lines(3));
        var x = Read(Path.Combine(root.FullName, "X"));
        var y = Read(Write("Y.cs", Lines(43)));
        var groups = Run(x, y, Table((_, _, _, _) => 1), 1);
        var first = groups[0];
        Assert.Single(groups, f => f.Members.Any(p => p.X == 0 && p.Y == 0));
        Assert.Equal(40, first.Members.Length);
        Assert.Equal(1, first.Streaks);
        for (int i = 0; i < 40; i++) Assert.Equal(new SearchPair(i, i, 1, i, 39 - i), first.Members[i]);
        var next = groups.SelectMany(f => f.Members).Single(p => p.X == 40 && p.Y == 40);
        Assert.Equal(new SearchPair(40, 40, 1, 0, 2), next);
    }

    [Fact]
    public void IndependentCopiesNeedBothMatchingFlanksAndASharedLineAloneDoesNotJoinChanges()
    {
        // Names distinguish the three pairs, local normalization makes their
        // middle lines alike. Only the third copy has a different flank.
        for (int i = 0; i < 3; i++)
        {
            string left = i == 2 ? "Elsewhere" : "Start";
            Write($"X/{i}.cs", $"{left}();\nProcess(arg{i});\nStop();");
            Write($"Y/{i}.cs", $"Enter();\nProcess(arg{i});\nLeave();");
        }
        var x = Read(Path.Combine(root.FullName, "X"));
        var y = Read(Path.Combine(root.FullName, "Y"));
        var matches = Run(x, y, new(0, 0, 0, 1), 1);
        Assert.Equal([2, 1], matches.Select(f => f.Streaks));
        Assert.Equal([(1, 1), (4, 4)], matches[0].Members.Select(p => (p.X, p.Y)));
        Assert.Equal(7, Assert.Single(matches[1].Members).X);

        var lone = Read(Write("one.cs", "Validate(x);"));
        var two = Read(Write("two.cs", "Record(x, false);\nBypass(x);"));
        Assert.Equal(2, Run(lone, two, Table((_, _, _, _) => 1), 1).Length);
    }

    [Fact]
    public void BudgetUsesWideCountsAndCancellationStopsTheScanBeforeGrouping()
    {
        Assert.Equal(1_000_000_000_000L, ScoredSearch.Total(1_000_000, 1_000_000, false));
        Assert.Equal(499_999_500_000L, ScoredSearch.Total(1_000_000, 1_000_000, true));
        long normal = ScoredSearch.Total(20_011, 20_011, true);
        Assert.Equal(normal, ScoredSearch.Budget(normal));
        Assert.True(ScoredSearch.Budget(1_000_000_000_000L) < 1_000_000_000_000L);
        var x = Read(Write("many.cs", string.Concat(Enumerable.Repeat("Call(x);\n", 600))));
        long progress = 0;
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
            ScoredSearch.Run(x, x, Weights.Structure, .8, n => { progress = n; stop.Cancel(); }, stop.Token));
        Assert.InRange(progress, 1, ScoredSearch.Total(600, 600, true) - 1);
    }

    public void Dispose() => root.Delete(true);
}
