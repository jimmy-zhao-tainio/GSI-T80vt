using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class PlanarSceneTests
{
    private const string Open = """
        VIEW 4000 3000 3000 8
        MIC 1500 1500 1500 1 0 0 180
        PULSE 500 1500 1500 0 1 120
        """;

    [Fact]
    public async Task GeometryCommandAndEditedLispMoveTheOpeningAcrossTheDirectPath()
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write((byte)'M');
        writer.Write(1);
        writer.Write(8);
        writer.Write("geometry"u8);
        packet.Position=0;
        var request = await ViewPipe.ReadRequest(packet, CancellationToken.None);
        Assert.True(request.Mist);
        var recipe = Assert.IsType<StudioRecipe>(request.Stereo);
        Assert.True(recipe.NeedsLisp);
        Assert.Throws<IOException>(()=>recipe.Initial);
        Assert.False(StudioRecipe.Pulse.NeedsLisp);
        Assert.False(new StudioRecipe(@"C:\data\voice.wav",0,1).NeedsLisp);

        using var image = new LispSession();
        var answer = await image.Ask(new("mist",recipe.Lisp)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(answer.Error);
        var ready = recipe.WithInitial(answer.Value);
        Assert.False(ready.NeedsLisp);
        Assert.Equal(recipe.Lisp,ready.Lisp);
        var scene = StudioScene.Read(ready.Initial);
        Assert.True(scene.Sweep);
        Assert.Equal(13,scene.Field.World!.Faces.Length);
        var source = Assert.Single(scene.Field.Sources);
        var point = scene.Mic.Center;
        double d = (point-source.Position).Length;
        // The direct pulse peaks 42 samples after arrival. The first
        // possible reflected wave is still in flight at this instant.
        double t = d/343 + 42d/48000;
        Assert.Equal(1/d,scene.Field.At(point,t).Pressure,10);
        var edited = recipe.Lisp.Replace("(opening 1900)","(opening 400)");
        var revision = await image.Ask(new("mist",edited)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(revision.Error);
        var shifted = StudioScene.Read(revision.Value);
        Assert.Equal(scene.Mic,shifted.Mic);
        Assert.Equal(0,shifted.Field.At(point,t).Pressure,10);

        // Seal the doorway in Lisp. No specular path to either ear can
        // cross the divider, even after contacts with the other surfaces.
        var sealedRoom=await image.Ask(new("mist",recipe.Lisp.Replace("(span 1400)","(span 0)")))
            .WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(sealedRoom.Error);
        var closed=StudioScene.Read(sealedRoom.Value);
        Assert.Equal(11,closed.Field.World!.Faces.Length);
        Assert.Equal(0,closed.Capture(closed.Mic).Peak);
        Assert.True(scene.Capture(scene.Mic).Peak>.2);
    }

    [Fact]
    public void EmptyViewAddsNoWalls()
    {
        var scene = StudioScene.Read(Open);
        Assert.Empty(scene.Field.World!.Faces);
        var box = StudioScene.Read(Open.Replace("VIEW","BOX"));
        Assert.Null(box.Field.World);
        double t=2d/343+42d/48000;
        Assert.Equal(0,scene.Field.At(scene.Mic.Center,t).Pressure,10);
        Assert.Equal(.5,box.Field.At(scene.Mic.Center,t).Pressure,10);
    }

    [Fact]
    public void FacesAndIndependentSourcesCanBeInterleaved()
    {
        var scene=StudioScene.Read(Open+"\nFACE 0 0 0 4000 0 50.5 0 3000 0\nPULSE 900 1900 900 50 -2 120");
        var face=Assert.Single(scene.Field.World!.Faces);
        Assert.Contains(new Metres(4,0,.0505),face.Vertices);
        Assert.Equal(2,scene.Field.Sources.Length);
        var other=scene.Field.Sources[1];
        Assert.Equal(.00005,other.Delay,12);
        Assert.Equal(-2,other.Drive.At(42),10);
    }

    [Theory]
    [InlineData("FACE 10 20 30 50 60 70")]
    [InlineData("FACE 10 20 30 50 60 70 0 0 0 1")]
    [InlineData("FACE 10 20 30 50 60 70 0 0 NaN")]
    [InlineData("FACE 10 20 30 50 60 70 0 0 0 0 40 20")]
    public void InvalidFaceNamesItsOrdinal(string bad)
    {
        string prefix=Open+"\nFACE 0 0 0 1000 0 0 0 1000 0\n";
        var error=Assert.Throws<IOException>(()=>StudioScene.Read(prefix+bad));
        Assert.Contains("FACE 2",error.Message);
        Assert.Throws<IOException>(()=>StudioScene.Read(prefix.Replace("VIEW","BOX")));
    }
}
