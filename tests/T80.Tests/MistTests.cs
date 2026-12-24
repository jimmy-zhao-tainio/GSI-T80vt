using System.Numerics;
using T80.Acoustics;
using T80.Lisp;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class MistTests
{
    [Fact]
    public void DiagonalIsSilentAtEveryPhaseAndCentralVelocityIsMaximal()
    {
        for (int n = 1; n <= 5; n++)
            for (int i = 0; i <= 37; i++)
            {
                var r = Cube.At(new Vector3(i / 37f), n, 1);
                Assert.Equal(0, r.Pressure);
                Assert.Equal(0, r.Instant(.73));
                Assert.Equal(Vector3.Zero, r.Intensity);
            }
        var center = Cube.At(new Vector3(.5f), 1, 1);
        for (int i = 0; i < 32; i++)
        {
            var v = Cube.Velocity(new(.5f), 1, 1, Math.Tau * i / 32);
            Assert.InRange(v.LengthSquared(), 1.499999f, 1.500001f);
            Assert.InRange(Math.Abs(v.X + v.Y + v.Z), 0, 1e-6);
        }
        Assert.Equal(3, center.SpeedSquared, 12);
        Assert.Equal(3, center.Energy, 12);
    }

    [Fact]
    public void PhasorConjugationReversesOnlyTransport()
    {
        var p = new Vector3(.125f, .25f, .75f);
        var a = Cube.At(p, 1, 1);
        var b = Cube.At(p, 1, -1);
        Assert.Equal(a.Pressure, b.Pressure);
        Assert.Equal(a.Energy, b.Energy);
        Assert.Equal(a.SpeedSquared, b.SpeedSquared);
        Assert.Equal(a.Instant(.37), b.Instant(-.37), 12);
        Assert.True(a.Intensity.X > 0 && a.Intensity.Y < 0);
        Assert.Equal(-a.Intensity, b.Intensity);
        // Independently integrate the real pressure and velocity over one cycle.
        var sum = Vector3.Zero;
        for (int i = 0; i < 64; i++)
        {
            double t = Math.Tau * i / 64;
            double u(double x, int j) => Math.Sin(Math.PI * x) * Math.Sin(t - Math.Tau * j / 3);
            sum += new Vector3((float)u(p.X, 0), (float)u(p.Y, 1), (float)u(p.Z, 2)) * (float)(a.Instant(t) / 32);
        }
        Assert.True(Vector3.Distance(sum, a.Intensity) < 1e-6);
        Assert.Equal(0, Cube.At(p with { X = 0 }, 1, 1).Intensity.X);
        Assert.True(Math.Abs(Cube.At(p with { Y = 1 }, 1, 1).Intensity.Y) < 1e-12);
    }

    [Fact]
    public async Task MistAcceptsCubeAndPulseAndUpdatesItsLiveLispRecipe()
    {
        static Task<ViewRequest> Read(string name)
        {
            var s = new MemoryStream();
            var w = new BinaryWriter(s);
            w.Write((byte)'M'); w.Write(1); w.Write(name.Length); w.Write(name.ToCharArray());
            s.Position = 0;
            return ViewPipe.ReadRequest(s, CancellationToken.None);
        }
        Assert.True((await Read("cube")).Mist);
        Assert.Equal(StudioRecipe.Pulse,(await Read("pulse")).Stereo);
        await Assert.ThrowsAsync<InvalidDataException>(() => Read("noop"));
        using var image = new LispSession();
        using var view = new MistView();
        string source = view.Source.Replace("(mode 1)", "(mode (+ 1 2))");
        var answer = await image.Ask(new("mist", source)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(answer.Error);
        view.ApplySource(source, answer.Value);
        Assert.Equal(new MistPlan(3, 6000, 3000, 0), view.Plan);
        Assert.Throws<IOException>(() => view.ApplySource("bad", "1 0 0 0"));
        Assert.Equal(source, view.Source);
        var pulse = await image.Ask(new("mist", StudioRecipe.Pulse.Lisp)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(pulse.Error);
        Assert.Equal(StudioRecipe.Pulse.Initial.ReplaceLineEndings(),pulse.Value.ReplaceLineEndings());
    }

    [Fact]
    public void SoftwareRayIntegratesARealFieldAndIgnoresHandednessAtFixedAmplitude()
    {
        var frame = new ViewFrame(new(0, 0, 180, 180), Rectangle.Empty, .6f, .37f, 1, new(.5f),
            Quantity.Pressure, new(1, 6000, 3000, 0), 0, 1);
        var a = new byte[180 * 180]; var b = new byte[a.Length];
        MistSoftware.Render(frame, new(180, 180), a);
        MistSoftware.Render(frame with { Sense = -1 }, new(180, 180), b);
        Assert.Equal(a, b);
        Assert.True(a.Distinct().Count() > 150);
    }

    [Fact]
    public void NativeVolumeAndSectionHandleProbeReversalPauseAndResize()
    {
        using var view = new MistView();
        using var screen = new VgaSurface(new(1056, 576), 1);
        void Draw() => view.Draw(screen, new(Point.Empty, screen.Size));
        view.Key(Keys.Space);
        Draw();
        Assert.False(view.Animating);
        if (!view.Software)
        {
            // Compare a horizontal section against the independent CPU
            // evaluation, away from the contour ink, on a non-square frame.
            using var gl = new MistGl();
            var size = new Size(440, 220);
            var f = new ViewFrame(new(0, 0, 220, 220), new(220, 0, 220, 220), .68f, .44f, 1,
                new(.5f, .5f, .35f), Quantity.Pressure, new(1, 6000, 3000, 0), .68f, 1);
            var a = new byte[size.Width * size.Height];
            var b = new byte[a.Length];
            gl.Render(f, size, a);
            gl.Render(f with { Sense = -1 }, size, b);
            Assert.Equal(a, b);
            int inspected = 0;
            for (int i = 7; i < 216; i += 13)
                for (int j = 7; j < 216; j += 13)
                {
                    var p = new Vector3((i + .5f) / 220, 1 - (j + .5f) / 220, .35f);
                    double t = Cube.At(p, 1, 1).Pressure / 2;
                    if (Math.Abs(t * 10 - Math.Round(t * 10)) < .38) continue;
                    Assert.InRange(Math.Abs(a[j * 440 + i + 220] / 255d - (.025 + .55 * t)), 0, .006);
                    inspected++;
                }
            Assert.True(inspected > 25);
        }
        view.Press(new(880, 150), false);
        var selected = view.Probe;
        Assert.NotEqual(selected.X, selected.Y);
        view.Key(Keys.R);
        Assert.Equal(-1, view.Sense);
        Assert.Equal(selected, view.Probe);
        view.Key(Keys.Up);
        Assert.Equal(selected.X, view.Probe.X);
        Assert.True(selected.Z < view.Probe.Z);
        view.Key(Keys.F);
        Assert.Equal(new Vector3(view.Probe.Z), view.Probe);
        view.Key(Keys.Space);
        Assert.True(view.Animating);
        view.SetFocus(false);
        Assert.False(view.Animating);
        view.Draw(screen, new(0, -25, 220, 170));
        view.SetFocus(true);
        view.Draw(screen, new(15, 9, 430, 210));
    }
}
