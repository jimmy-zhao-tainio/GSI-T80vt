using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioEstimateTests
{
    private const string Base = """
        VIEW 6000 4000 3000 20
        MIC 3000 1800 1200 1 0 0 0
        SOURCE 1000 2200 1200 0
        """;
    private const string Vertical = "FACE 500 0 0 500 4000 0 500 4000 3000 500 0 3000";
    private const string Angled = "FACE 500 0 0 650 4000 0 650 4000 3000 500 0 3000";
    private static StudioScene Read(string wall) => StudioScene.Read(Base + "\n" + wall, 48000);

    [Theory]
    [InlineData(Vertical, "axial")]
    [InlineData(Angled, "general")]
    [InlineData(Angled + "\nREFLECT 1 0", "axial")]
    public void ProbePreservesTheDeclaredRoom(string wall, string engine)
    {
        var scene = Read(wall);
        var before = new StudioRecording(scene, null);
        var result = StudioEstimate.Run(scene, null, 5000, default);
        Assert.Equal(engine, result.Engine);
        Assert.Equal("measured", result.Status);
        Assert.True(result.SearchMs >= 0);
        var after = new StudioRecording(scene, null);
        Assert.Equal(before.Key, after.Key);
        Assert.Equal(before.Impulses[0].Left, after.Impulses[0].Left);
    }

    [Fact]
    public void OnlyVerifiedTransfersSkipSearchAndProbingNeverPublishes()
    {
        var folder = Directory.CreateTempSubdirectory("MIST-Probe-");
        try
        {
            var scene = Read(Vertical);
            var path = Path.Combine(folder.FullName, "responses");
            var first = StudioEstimate.Run(scene, path, 5000, default);
            Assert.Equal("measured", first.Status);
            Assert.False(Directory.Exists(path));
            var bank = new StudioRecording(scene, path);
            string file = Path.Combine(path, bank.Key + ".mist");
            byte[] data = File.ReadAllBytes(file);
            var next = StudioEstimate.Run(scene, path, 5000, default);
            Assert.Equal("cached", next.Status);
            Assert.Equal(0d, next.SearchMs);
            Assert.Equal("measured", StudioEstimate.Run(Read(Angled), path, 5000, default).Status);
            Assert.Single(Directory.GetFiles(path));
            Assert.Equal(data, File.ReadAllBytes(file));
            data[^1] ^= 1;
            File.WriteAllBytes(file, data);
            Assert.Throws<InvalidDataException>(() => StudioEstimate.Run(scene, path, 5000, default));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void RotatingTheExperimentChangesTheSearchAndPreservesTheTransfer()
    {
        var scene = Read(Vertical);
        var rotated = StudioScene.Read("""
            VIEW 8000 8000 3000 20
            MIC 4320 4240 1200 0.8 0.6 0 0
            SOURCE 2480 3360 1200 0
            FACE 3400 1300 0 1000 4500 0 1000 4500 3000 3400 1300 3000
            """,48000);
        var axial = Assert.IsType<AxialPaths>(AxialPaths.Create(scene.Field));
        Assert.Null(AxialPaths.Create(rotated.Field));
        var a = axial.Probe([scene.Mic.Center], System.Diagnostics.Stopwatch.StartNew(), default);
        Assert.Equal("measured", a.Status);
        Assert.Equal(a.Total, a.Completed);
        var b = StudioEstimate.General(rotated.Field, [rotated.Mic.Center],
            System.Diagnostics.Stopwatch.StartNew(), default);
        Assert.Equal(b.Total, b.Completed);
        var left = new StudioRecording(scene, null).Impulses[0].Left;
        var right = new StudioRecording(rotated, null).Impulses[0].Left;
        Assert.Equal(left.Length, right.Length);
        for (int i=0; i<left.Length; i++) Assert.InRange(Math.Abs(left[i]-right[i]), 0, 1e-10);
    }

    [Fact]
    public void BudgetDoesNotSwallowOperatorCancellation()
    {
        var scene = Read(Vertical);
        Assert.Throws<ArgumentOutOfRangeException>(() => StudioEstimate.Run(scene, null, 0, default));
        Assert.Throws<OperationCanceledException>(() => StudioEstimate.Run(scene, null, 500, new(true)));
        Assert.Null(StudioEstimate.Scatter([3]));
        Assert.Equal(0d, StudioEstimate.Scatter([2,2,2]));
        Assert.Equal(.5, StudioEstimate.Scatter([1,3])!.Value, 12);
    }
}
