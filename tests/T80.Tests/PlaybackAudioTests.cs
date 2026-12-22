using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class PlaybackAudioTests
{
    [Fact]
    public void MixAveragesFramesWithoutAmplifyingCoherentStereo()
    {
        var mono = new float[4];
        PlaybackAudio.Mix([1, 1, -.5f, 0, -.75f, .75f, float.NaN, 0], 2, mono);
        Assert.Equal(new float[] { 1, -.25f, 0, 0 }, mono);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public void IdlePollsAndReturningAudioAccountForTheGapExactlyOnce(int rate)
    {
        const long start = 123456789012;
        var clock = new PlaybackAudio.SampleClock(rate, start);
        int frames = rate / 100;
        Assert.Equal(0, clock.Gap(start, frames));
        int idle = 0;
        for (long t = start; t < start + TimeSpan.TicksPerSecond; t += 103317)
            idle += clock.Gap(t, 0);
        Assert.InRange(idle, rate * 9 / 10, rate - frames);
        idle += clock.Gap(start + TimeSpan.TicksPerSecond, frames);
        Assert.Equal(rate - frames, idle);
        Assert.Equal(0, clock.Gap(start + TimeSpan.TicksPerSecond + TimeSpan.TicksPerMillisecond * 10, frames));
    }

    [Fact]
    public void BriefDelaysDoNotAddSilenceAndSuspensionIsBoundedByHistory()
    {
        var clock = new PlaybackAudio.SampleClock(48000, 0);
        Assert.Equal(0, clock.Gap(0, 480));
        Assert.Equal(0, clock.Gap(500000, 0));
        Assert.Equal(0, clock.Gap(100000, 480));
        Assert.Equal(60 * 48000, clock.Gap(TimeSpan.TicksPerHour, 0));
    }
}
