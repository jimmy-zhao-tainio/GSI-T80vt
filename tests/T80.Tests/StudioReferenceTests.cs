using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioReferenceTests
{
    // One point and its mirror. Even the shortest trip via the rim of
    // this 40 m square exceeds 39 m. The entire record ends before 16 m.
    private const string Face = "FACE 0 0 0 0 40000 0 0 40000 40000 0 0 40000";

    private static double Pulse(double seconds)
    {
        double u = Math.PI * 1000 * (seconds - .003);
        return (1 - 2*u*u) * Math.Exp(-u*u) / 8;
    }

    [Theory]
    [InlineData(44100, 0)]
    [InlineData(48000, 0)]
    [InlineData(44100, 923)]
    [InlineData(48000, 923)]
    [InlineData(96000, 923)]
    public void OneRigidWallReproducesRetardedPulseAtTheInputClock(int rate, int offset)
    {
        var dir = Directory.CreateTempSubdirectory("mist-wall-");
        try
        {
            string file = Path.Combine(dir.FullName, "pulse.wav");
            var pulse = Enumerable.Range(0, (int)Math.Ceiling(.006*rate))
                .Select(i => Pulse((double)i/rate)).ToArray();
            StudioAudio.Save(file, rate, pulse);
            int clock = StudioAudio.Clock(file);
            Assert.Equal(rate, clock);
            var view = $"""
                VIEW 7000 40000 40000 40
                MIC 5145 {20000+offset} 20000 0 1 0 0
                SOURCE 1715 20000 20000 0
                """;
            double[] Take(string name, string walls)
            {
                var recording = new StudioRecording(StudioScene.Read(view + "\n" + walls, clock), null);
                string output = Path.Combine(dir.FullName, name + ".wav");
                recording.Record([new(file, 0, 1)], output, capsule: 0);
                Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Read(output, 1));
                var (samples, hz) = StudioAudio.Read(output);
                Assert.Equal(rate, hz);
                Assert.Equal(pulse.Length + 40*rate/1000 - 1, samples.Length);
                return samples;
            }
            var free = Take("free", "");
            var wall = Take("wall", Face);
            double y = offset / 1000d;
            double direct = Math.Sqrt(3.43*3.43 + y*y), echo = Math.Sqrt(6.86*6.86 + y*y);
            // Compare every signed sample to the continuous waveform, without
            // fitting the lag, choosing a peak or using the solver's delay filter.
            double limit = offset == 0 ? 2e-7 : .001;
            for (int i = 0; i < wall.Length; i++)
            {
                double t = (i-2d)/rate; // common two-sample renderer latency
                double a = direct * free[i];
                double b = echo * (wall[i] - free[i]);
                Assert.InRange(Math.Abs(a - Pulse(t-direct/343))*8, 0, limit);
                Assert.InRange(Math.Abs(b - Pulse(t-echo/343))*8, 0, limit);
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void SelectingOneCapsuleDoesNotFoldStereoOrChangeItsGain()
    {
        var scene = StudioScene.Read("""
            VIEW 7000 40000 40000 40
            MIC 5145 20000 20000 1 0 0 686
            SOURCE 1715 20000 20000 0
            """, 48000);
        var bank = new StudioRecording(scene, null);
        var dir = Directory.CreateTempSubdirectory("mist-mono-");
        try
        {
            string stereo = Path.Combine(dir.FullName, "both.wav");
            bank.Record([new(null,0,-.5)], stereo);
            foreach (int side in new[]{0,1})
            {
                string one = Path.Combine(dir.FullName, side + ".wav");
                bank.Record([new(null,0,-.5)], one, capsule: side);
                var actual = StudioAudio.Read(one).Samples;
                Assert.Equal(StudioAudio.Read(stereo, side).Samples, actual);
                Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Read(one, 1));
                int index = (side == 0 ? 432 : 528) + 2;
                Assert.InRange(Math.Abs(actual[index] + .5/(side == 0 ? 3.087 : 3.773)), 0, 1e-7);
            }
        }
        finally { dir.Delete(true); }
    }
}
