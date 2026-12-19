using System.Text.Json;
using T80.Correlation;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class ExhaustiveTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GSI-Exhaustive-");
    private static readonly Weights Zero = new(0, 0, 0, 0, new byte[6561]);

    private string Write(int lines)
    {
        string path = Path.Combine(root.FullName, Guid.NewGuid() + ".cs");
        string[] statements = ["Open(input);", "Check(packet);", "Run(packet);", "Close(input);"];
        File.WriteAllLines(path, Enumerable.Range(0, lines).Select(i => i == 17 ? "Skip();" : statements[i % 4]));
        return path;
    }

    private SourceIndex Read(int lines) => SourceIndex.Read(Write(lines), new(), default);

    [Fact]
    public void DiagonalsProduceTheSameRankedFamiliesStreaksAndScoresForEveryPartition()
    {
        var a = Read(37);
        var b = Read(23);
        var one = Read(1);
        var empty = Read(0);
        foreach (var (x, y) in new[] { (a, a), (b, a), (a, b), (a, one), (one, b), (one, one), (empty, b) })
        foreach (var (weights, minimum) in new[] { (Weights.Structure, .65), (Zero, 0d), (Zero, 1d) })
        {
            long total = ScoredSearch.Total(x.Points.Length, y.Points.Length, x == y);
            var expected = ScoredSearch.Run(x, y, weights, minimum, _ => { }, default);
            foreach (int workers in new[] { 1, 2, 7, 16 })
            {
                var visited = new List<long>();
                var actual = ScoredSearch.Run(x, y, weights, minimum, visited.Add, default, workers: workers);
                Assert.Equal(total, visited.Last());
                Assert.Equal(visited.Distinct().Order(), visited);
                Assert.Equal(expected.Length, actual.Length);
                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.Equal(expected[i].Streaks, actual[i].Streaks);
                    Assert.Equal(expected[i].Members, actual[i].Members);
                }
            }
        }
    }

    [Fact]
    public void ProgressIsMonotonicAcrossBatchesAndCancellationPreventsGrouping()
    {
        var x = Read(1800);
        var visited = new List<long>();
        Assert.Empty(ScoredSearch.Run(x, x, Zero, .01, visited.Add, default, workers: 4));
        Assert.True(visited.Count > 4);
        Assert.Equal(visited.Distinct().Order(), visited);
        Assert.Equal(1800L * 1799 / 2, visited.Last());

        using var stop = new CancellationTokenSource();
        bool grouped = false;
        long at = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ScoredSearch.Run(x, x, Zero, .01, n => { at = n; stop.Cancel(); }, stop.Token, _ => grouped = true, 4));
        Assert.False(grouped);
        Assert.InRange(at, 1, visited.Last() - 1);
    }

    [Fact]
    public void ExactlyTheMatchLimitCanStillComplete()
    {
        var a = Read(1024);
        var b = Read(1024);
        long visited = 0;
        var families = ScoredSearch.Run(a, b, Zero, 0, n => visited = n, default, workers: 3);
        Assert.Equal(ScoredSearch.MaxMembers, visited);
        Assert.Equal(ScoredSearch.MaxMembers, families.Sum(f => f.Members.Length));
    }

    [Fact]
    public async Task OverflowFailsWithoutPublishingPartialFamiliesAndTheDefaultStillSamples()
    {
        using var book = new SearchBook();
        var recipe = new Recipe(Write(1024), Write(1025), new(), Zero);
        JsonElement Call(SearchCall call) => JsonSerializer.Deserialize<JsonElement>(book.Call(call, root.FullName));
        async Task<JsonElement> Run(int workers)
        {
            var id = Call(new("start", Recipe: recipe, Minimum: 0, Workers: workers)).GetProperty("ref").GetString()!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                var page = Call(new("page", id, Count: 1));
                if (page.GetProperty("state").GetString() != "running") return page;
                await Task.Delay(10, timeout.Token);
            }
        }
        var failed = await Run(4);
        Assert.Equal("failed", failed.GetProperty("state").GetString());
        Assert.Contains("match limit", failed.GetProperty("error").GetString());
        Assert.Equal(4, failed.GetProperty("workers").GetInt32());
        Assert.True(failed.GetProperty("exhaustive").GetBoolean());
        Assert.Equal(1024L * 1025, failed.GetProperty("budget").GetInt64());
        Assert.Empty(failed.GetProperty("families").EnumerateArray());

        var sampled = await Run(0);
        Assert.Equal("complete", sampled.GetProperty("state").GetString());
        Assert.Equal("sample", sampled.GetProperty("coverage").GetString());
        Assert.False(sampled.GetProperty("exhaustive").GetBoolean());
        Assert.Equal(ScoredSearch.MaxMembers, sampled.GetProperty("visited").GetInt64());
        Assert.Single(sampled.GetProperty("families").EnumerateArray());
        foreach (int workers in new[] { -1, 17 })
            Assert.Throws<IOException>(() => Call(new("start", Recipe: recipe, Workers: workers)));
        const long total = 16_695_400_546;
        Assert.Equal(256_000_000L, ScoredSearch.Budget(total));
        Assert.Equal(total, ScoredSearch.Budget(total, 1));
    }

    public void Dispose() => root.Delete(true);
}
