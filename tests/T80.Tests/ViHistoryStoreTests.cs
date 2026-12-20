using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViHistoryStoreTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("T80 history ");
    private string FileName => Path.Combine(folder.FullName, "local", "vi-history");
    private ViHistoryStore Open() => new(FileName);

    [Fact]
    public void ReopenKeepsLiteralTextCaseAndIndependentRecency()
    {
        var first = Open();
        Assert.Empty(first.Load().Commands);
        Assert.Empty(first.Load().Searches);
        const string pattern = "   #.(error \"never read me\")\t\\å\U0001f600  ";
        first.Append(false, "set wrap");
        first.Append(true, pattern);
        first.Append(false, "SET wrap");
        first.Append(true, "set wrap");
        first.Append(false, "set wrap");
        first.Append(true, pattern);
        var (commands, searches) = Open().Load();
        Assert.Equal(["SET wrap", "set wrap"], commands);
        Assert.Equal(["set wrap", pattern], searches);
    }

    [Fact]
    public void BoundsApplyPerListAndInvalidEntriesNeverDisplaceGoodOnes()
    {
        var store = Open();
        string full = new string('a', 4094) + "\U0001f600";
        store.Append(true, full);
        for (int i = 0; i <= 100; i++) store.Append(false, $"entry {i}");
        foreach (string bad in new[] { "", full + "!", "one\rtwo", "one\ntwo", "a\0b" })
            store.Append(false, bad);
        var (commands, searches) = Open().Load();
        Assert.Equal(Enumerable.Range(1, 100).Select(i => $"entry {i}"), commands);
        Assert.Equal(full, Assert.Single(searches));
    }

    [Fact]
    public async Task WritersMergeUpdatesAndDoNotResurrectClearedEntries()
    {
        var a = Open();
        var b = Open();
        static void Write(ViHistoryStore store, string prefix)
        {
            for (int i = 0; i < 12; i++) store.Append(false, prefix + i);
        }
        await Task.WhenAll(Task.Run(() => Write(a, "a")), Task.Run(() => Write(b, "b")));
        var saved = Open().Load().Commands;
        foreach (string prefix in new[] { "a", "b" })
            Assert.Equal(Enumerable.Range(0, 12).Select(i => prefix + i),
                saved.Where(s => s.StartsWith(prefix, StringComparison.Ordinal)));

        a.Append(true, "needle");
        b.Clear(search: false);
        a.Append(false, "new");
        var (commands, searches) = b.Load();
        Assert.Equal("new", Assert.Single(commands));
        Assert.Equal("needle", Assert.Single(searches));
        a.Clear(search: true);
        Assert.Empty(b.Load().Searches);
        Assert.Equal("new", Assert.Single(b.Load().Commands));
        b.Clear();
        Assert.Empty(a.Load().Commands);
        Assert.Empty(a.Load().Searches);
    }

    [Fact]
    public void FailedUpdatePreservesTheLastPublishedFileAndReleasesTheLock()
    {
        var store = Open();
        store.Append(false, "before");
        using (File.Open(FileName, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => store.Append(false, "blocked"));
        Open().Append(false, "after");
        Assert.Equal(["before", "after"], store.Load().Commands);
    }

    public void Dispose() => folder.Delete(recursive: true);
}
