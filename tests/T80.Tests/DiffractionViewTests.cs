using System.Diagnostics;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class DiffractionViewTests
{
    // Both capsules are in the shadow of a single, free-standing panel.
    private const string Screen = """
        VIEW 6000 2000 1000 16
        MIC 5400 1000 500 1 0 0 100
        PULSE 600 1000 500 0 1 120
        FACE 3000 800 0 3000 1200 0 3000 1200 1000 3000 800 1000
        """;

    private static void Wait(StudioView view)
    {
        var clock=Stopwatch.StartNew();
        while (view.Animating && clock.Elapsed.TotalSeconds<45)
        {
            view.Update();
            Thread.Sleep(2);
        }
        Assert.Equal("",view.Status);
        Assert.False(view.Animating);
        Assert.NotNull(view.Cloud);
        Assert.NotNull(view.Take);
    }

    [Fact]
    public void ToggleKeepsVisibleInstantAndPlacementAndReplacesBothResults()
    {
        using var v=new StudioView(StudioRecipe.Pulse);
        v.ApplySource("panel",Screen);
        v.Key(Keys.End);
        v.Key(Keys.D);
        v.Key(Keys.D);
        v.Key(Keys.M);
        Wait(v);
        var pair=v.Microphone;
        var first=v.Cloud!;
        Assert.Equal(48,first.Nx);
        Assert.Equal(0,v.Take!.Peak);

        // The Home request hasn't reached the display yet.
        v.Key(Keys.Home);
        v.Key(Keys.E);
        Assert.Null(v.Cloud);
        Assert.Null(v.Take);
        Wait(v);
        Assert.Equal(first.Frame,v.Cloud!.Frame);
        Assert.Equal(32,v.Cloud.Nx);
        Assert.Equal(pair,v.Microphone);
        Assert.True(v.Take!.Peak>1e-4);

        // Switch back with an expensive recomputation still outstanding.
        v.Key(Keys.D);
        v.Key(Keys.E);
        Assert.Null(v.Cloud);
        Assert.Null(v.Take);
        Wait(v);
        Assert.Equal(pair,v.Microphone);
        Assert.Equal(first.Frame,v.Cloud!.Frame);
        Assert.Equal(first.Nx,v.Cloud.Nx);
        Assert.Equal(first.Slice,v.Cloud.Slice);
        Assert.Equal(0,v.Take!.Peak);
    }

    [Fact]
    public void EdgeSceneHoldsAndProbeUsesTheActualMidpointPressure()
    {
        var source=Screen+"\nDIFFRACTION 1";
        using var v=new StudioView(StudioRecipe.Geometry.WithInitial(source));
        Wait(v);
        Assert.Equal(710,v.Cloud!.Frame);
        Assert.Equal(32,v.Cloud.Nx);
        v.Key(Keys.I);
        using var screen=new VgaSurface(new(800,400),1);
        v.Draw(screen,new(Point.Empty,screen.Size));
        Wait(v);
        v.Draw(screen,new(Point.Empty,screen.Size));
        Assert.False(v.Animating);
        var s=StudioScene.Read(source);
        var pressure=s.Field.PressureAt(s.Mic.Center,710d/s.Field.Rate);
        Assert.True(Math.Abs(pressure)>1e-4);
        using var expected=new VgaSurface(new(800,16),1);
        expected.Clear();
        expected.Print(FormattableString.Invariant($" P {pressure:G4} Pa"),0,0,800,VgaSurface.White);
        Assert.True(screen.Pixels.Slice(800*(400-32),800*16).SequenceEqual(expected.Pixels));
        expected.Print(" EDGE 1 ",0,0,800,VgaSurface.Black,VgaSurface.White);
        for (int line=0;line<16;line++)
            Assert.True(screen.Pixels.Slice(800*(400-16+line),64).SequenceEqual(expected.Pixels.Slice(800*line,64)));
    }

    [Fact]
    public void EdgeResolutionAndRapidSwitchesLeaveTheLastRequestedField()
    {
        using var v=new StudioView(StudioRecipe.Pulse);
        v.ApplySource("short",Screen.Replace("1000 16","1000 1")+"\nDIFFRACTION 1");
        Wait(v);
        Assert.Equal(47,v.Cloud!.Frame);
        var take=v.Take;
        v.Key(Keys.Home);
        foreach (int side in new[]{48,96,144,32})
        {
            v.Key(Keys.D);
            Wait(v);
            Assert.Equal(0,v.Cloud!.Frame);
            Assert.Equal(side,v.Cloud.Nx);
            Assert.Same(take,v.Take);
        }

        v.Key(Keys.E);
        v.Key(Keys.E);
        Wait(v);
        Assert.Equal(32,v.Cloud!.Nx);
        Assert.Equal(0,v.Cloud.Frame);
        v.ApplySource("box",StudioRecipe.Pulse.Initial);
        v.Key(Keys.Home);
        Wait(v);
        var before=v.Take;
        v.Key(Keys.E);
        Assert.False(v.Animating);
        Assert.Same(before,v.Take);
        Assert.Equal(96,v.Cloud!.Nx);
    }
}
