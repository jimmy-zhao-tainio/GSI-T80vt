using System.Buffers.Binary;
using System.Security.Cryptography;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioCacheTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("T80 MIST ");
    private string Folder => Path.Combine(root.FullName, "transfers");
    public void Dispose() => root.Delete(true);

    private static StudioTake[] Compute() =>
        [new([-.0, 1d / 3], [Math.PI, -2]), new([double.Epsilon, -5], [0, Math.BitIncrement(1d)])];

    private static StudioTake[] Unexpected() => throw new InvalidOperationException("Unexpected cache miss");

    [Fact]
    public void LoadsEverySignedDoubleInChannelAndSourceOrder()
    {
        var original = StudioCache.Resolve(Folder, [1], 2, 2, Compute, out bool first);
        Assert.False(first);
        var saved = StudioCache.Resolve(Folder, [1], 2, 2, Unexpected, out bool hit);
        Assert.True(hit);
        static long[] Bits(StudioTake[] takes) => takes.SelectMany(x => x.Left.Concat(x.Right))
            .Select(BitConverter.DoubleToInt64Bits).ToArray();
        Assert.Equal(Bits(original), Bits(saved));

        StudioCache.Resolve(Folder, [2], 2, 2, Compute, out bool other);
        Assert.False(other);
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
        StudioCache.Resolve(null, [1], 2, 2, Compute, out bool disabled);
        Assert.False(disabled);
    }

    [Fact]
    public void RejectsWrongSceneEvenWithAValidFileAndCorrectDimensions()
    {
        StudioCache.Resolve(Folder, [1], 2, 2, Compute, out _);
        string wrong = Path.Combine(Folder, StudioCache.Key([2]) + ".mist");
        File.Copy(Directory.GetFiles(Folder).Single(), wrong);
        var error = Assert.Throws<InvalidDataException>(() =>
            StudioCache.Resolve(Folder, [2], 2, 2, Unexpected, out _));
        Assert.Contains(wrong, error.Message);
        Assert.Throws<InvalidDataException>(() => StudioCache.Resolve(Folder, [1], 1, 4, Unexpected, out _));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("sample")]
    [InlineData("nonfinite")]
    public void InvalidEntryIsReportedAndLeftUntouched(string failure)
    {
        StudioCache.Resolve(Folder, [1], 2, 2, Compute, out _);
        string path = Directory.GetFiles(Folder).Single();
        var bytes = File.ReadAllBytes(path);
        if (failure == "truncated") bytes = bytes[..^1];
        if (failure == "sample") bytes[48] ^= 1;
        if (failure == "nonfinite")
        {
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(48), double.NaN);
            SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32)).CopyTo(bytes, bytes.Length - 32);
        }
        File.WriteAllBytes(path, bytes);
        var error = Assert.Throws<InvalidDataException>(() =>
            StudioCache.Resolve(Folder, [1], 2, 2, Unexpected, out _));
        Assert.Contains(path, error.Message);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void RejectsInvalidComputationBeforePublishing()
    {
        Assert.Throws<InvalidDataException>(() => StudioCache.Resolve(Folder, [1], 2, 2,
            () => [new([0, 1], [1, double.NaN]), Compute()[1]], out _));
        Assert.Throws<InvalidDataException>(() => StudioCache.Resolve(Folder, [1], 2, 1, Compute, out _));
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task ConcurrentCompilersPublishOneCompleteTransfer()
    {
        // Keep the blocked compiler off the test pool. The second compiler
        // must be able to publish even while other suites occupy all workers.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var slow = Task.Factory.StartNew(() => StudioCache.Resolve(Folder, [1], 2, 2, () =>
        {
            started.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return Compute();
        }, out _), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            StudioCache.Resolve(Folder, [1], 2, 2, Compute, out bool hit);
            Assert.False(hit);
        }
        finally { release.Set(); }
        await slow;
        Assert.Single(Directory.GetFiles(Folder));
        StudioCache.Resolve(Folder, [1], 2, 2, Unexpected, out _);
    }
}
