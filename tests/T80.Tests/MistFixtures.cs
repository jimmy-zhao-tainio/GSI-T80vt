using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

internal static class MistFixtures
{
    internal static string FileName(string name) =>
        Path.Combine(AppContext.BaseDirectory, "samples", $"mist-{name}.lisp");

    internal static StudioRecipe Script(string name) =>
        StudioRecipe.Script(LispDesk.ReadSource(FileName(name)));

    internal static PlaneFace[] BoxFaces(Metres size)
    {
        var a = new Metres(0,0,0);
        var b = new Metres(size.X,0,0);
        var c = new Metres(size.X,size.Y,0);
        var d = new Metres(0,size.Y,0);
        var h = new Metres(0,0,size.Z);
        return [
            new([d,c,b,a]), new([a+h,b+h,c+h,d+h]),
            new([a,b,b+h,a+h]), new([b,c,c+h,b+h]),
            new([c,d,d+h,c+h]), new([d,a,a+h,d+h])
        ];
    }

    internal const string SixFaces = """
        FACE 0 4400 0 6000 4400 0 6000 0 0 0 0 0
        FACE 0 0 2600 6000 0 2600 6000 4400 2600 0 4400 2600
        FACE 0 0 0 6000 0 0 6000 0 2600 0 0 2600
        FACE 6000 0 0 6000 4400 0 6000 4400 2600 6000 0 2600
        FACE 6000 4400 0 0 4400 0 0 4400 2600 6000 4400 2600
        FACE 0 4400 0 0 0 0 0 0 2600 0 4400 2600
        """;

    // Rendering tests use known answers. MistTests checks them against the Lisp worker.
    internal static StudioRecipe Pulse => Script("pulse").WithInitial("""
        VIEW 6000 4400 2600 20
        MIC 3050 2700 1300 1 0 0 180
        PULSE 1500 1100 1250 0 1 120
        """ + "\n" + SixFaces + "\n");

    internal static async Task<StudioRecipe> Scene(string name)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write((byte)'M');
        writer.Write(2);
        foreach (var item in new[] { "scene", name })
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(item);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        packet.Position = 0;
        var request = await ViewPipe.ReadRequest(packet, default);
        Assert.True(request.Mist);
        Assert.False(request.RunLisp);
        Assert.Null(request.Stereo);
        var path = Assert.Single(request.Paths);
        Assert.Equal(FileName(name), path);
        var recipe = StudioRecipe.Script(LispDesk.ReadSource(path));
        Assert.True(recipe.NeedsLisp);
        return recipe;
    }
}
