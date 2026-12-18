using System.Globalization;
using System.Text.RegularExpressions;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class OrbitTests
{
    private const double Mu = 398600.4418, Inner = 6900, Outer = 10100;
    private static double Rate(double r) => Math.Sqrt(Mu / (r * r * r));

    // Independent check in the frame of the injection ray. Solve Kepler's
    // equation for the ellipse instead of integrating the equations of motion.
    private static double RangeAt(double seconds, double burn, double delay)
    {
        double v = Math.Sqrt(Mu / Inner) + burn / 1000;
        double a = 1 / (2 / Inner - v * v / Mu);
        double e = 1 - Inner / a;
        double mean = Rate(a) * seconds, angle = mean;
        for (int i = 0; i < 8; i++)
            angle -= (angle - e * Math.Sin(angle) - mean) / (1 - e * Math.Cos(angle));
        double target = 0.95 + Rate(Outer) * (seconds + delay) - Rate(Inner) * delay;
        double x = a * (Math.Cos(angle) - e) - Outer * Math.Cos(target);
        double y = a * Math.Sqrt(1 - e * e) * Math.Sin(angle) - Outer * Math.Sin(target);
        return Math.Sqrt(x * x + y * y);
    }

    private static string Readout(Reply reply) =>
        string.Join(" ", reply.View!.Children!.SelectMany(p => p.Lines ?? []));

    private static double Number(Reply reply, string label)
    {
        var match = Regex.Match(Readout(reply), Regex.Escape(label) + @"\s*(-?\d+(?:\.\d+)?)");
        Assert.True(match.Success, $"Missing {label} in {Readout(reply)}");
        return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static void CheckApproach(Reply view, double burn, double delay)
    {
        Assert.Equal(burn, Number(view, "Burn"));
        Assert.Equal(delay, Number(view, "Delay"));
        double when = Number(view, "Closest");
        Assert.InRange(when, 0, 5400);
        double range = RangeAt(when, burn, delay);
        Assert.InRange(Math.Abs(Number(view, "Miss") - range), 0, 0.001);
        Assert.True(range < RangeAt(when - 0.1, burn, delay));
        Assert.True(range < RangeAt(when + 0.1, burn, delay));
        for (int seconds = 0; seconds <= 5400; seconds += 30)
            Assert.True(range <= RangeAt(seconds, burn, delay) + 0.001);
    }

    [Fact]
    public async Task OrbitFindsTheTangentTransferAndKeepsItsCursorAfterEvaluation()
    {
        using var session = new LispSession();
        async Task<Reply> Ask(Request request)
        {
            var reply = await session.Ask(request).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Null(reply.Error);
            return reply;
        }

        string path = Path.Combine(AppContext.BaseDirectory, "samples", "orbit.lisp");
        var initial = await Ask(new("eval", await File.ReadAllTextAsync(path)));
        Assert.True(initial.Handle > 0);
        Assert.Equal("stack", initial.View?.Kind);
        var plot = Assert.Single(initial.View!.Children!, p => p.Kind == "plot");
        Assert.Equal("orbit", plot.Name);
        Assert.Equal(plot.Width * plot.Height, plot.Pixels!.Length);
        Assert.Contains((byte)255, plot.Pixels);
        CheckApproach(initial, 640, 630);
        Assert.DoesNotContain("Capture", Readout(initial));

        async Task<Reply> Key(string key, int x = 0, int y = 0)
        {
            var frame = await Ask(new("event", Handle: initial.Handle, Key: key, X: x, Y: y, Part: plot.Name));
            Assert.Equal(initial.Handle, frame.Handle);
            return frame;
        }

        CheckApproach(await Key("UP"), 650, 630);
        CheckApproach(await Key("PAGEUP"), 650, 660);

        // Independent, closed-form Hohmann transfer for circular endpoints.
        double axis = (Inner + Outer) / 2;
        double flight = Math.PI / Rate(axis);
        double wait = (0.95 + Rate(Outer) * flight - Math.PI) / (Rate(Inner) - Rate(Outer));
        double injection = 1000 * Math.Sqrt(Mu / Inner) * (Math.Sqrt(Outer / axis) - 1);
        double capture = 1000 * Math.Sqrt(Mu / Outer) * (1 - Math.Sqrt(Inner / axis));

        var solved = await Key("SPACE");
        Assert.Equal(injection, Number(solved, "Burn"), 2);
        Assert.Equal(wait, Number(solved, "Delay"), 1);
        Assert.Equal(flight, Number(solved, "Closest"), 1);
        Assert.Equal(0, Number(solved, "Miss"));
        Assert.Equal(capture, Number(solved, "Capture"), 2);
        Assert.Equal(injection + capture, Number(solved, "Total"), 2);
        Assert.False(plot.Pixels.AsSpan().SequenceEqual(solved.View!.Children!.Single(p => p.Kind == "plot").Pixels));

        var scope = await Ask(new("eval", "(inspect-panel *)"));
        Assert.Contains("Capture", scope.Value);
        Assert.Contains("orbit", scope.Value);
        Assert.Equal(2700, Number(await Key("CLICK", 503, 270), "T+"));
        Assert.Equal(2730, Number(await Key("RIGHT"), "T+"));
        Assert.Equal(Readout(solved), Readout(await Key("END")));
        Assert.Equal(Readout(initial), Readout(await Key("HOME")));

        Assert.Equal("released", (await Ask(new("drop", Handle: initial.Handle))).Value);
        Assert.Equal("Instrument released.", (await session.Ask(new("event", Handle: initial.Handle))
            .WaitAsync(TimeSpan.FromSeconds(5))).Error);
    }
}
