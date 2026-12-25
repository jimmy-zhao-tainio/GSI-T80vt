using T80.Audio;
using Xunit;
using static System.Math;

namespace T80.Tests;

public sealed class StereoSweepReportTests
{
    private static SweepReport Read(double median, Func<double, double> level)
    {
        var points = Enumerable.Range(0, 241).Select(i =>
        {
            double hz = 20 * Pow(1000, i / 240d);
            return (hz, level(hz) - median);
        }).ToArray();
        return SweepReport.Read(points, null, medianDb: median);
    }

    [Fact]
    public void RestoresBothOffsetsAndUsesOnlySoloChannelsForTheReference()
    {
        var left = Read(-34, _ => -30);
        var right = Read(-18, _ => -10);
        var both = Read(-3, _ => 10 * Log10(.001 + .1));
        var report = new StereoSweepReport(left, right, both);
        Assert.Equal(new[] { left, right, both }, report.Channels);
        Assert.Equal(-30, left.ReferenceDb, 10);
        Assert.Equal(-10, right.ReferenceDb, 10);
        foreach (var levels in new[] { report.Levels, report.ThirdLevels })
        {
            Assert.All(levels[0], db => Assert.Equal(-10, db, 10));
            Assert.All(levels[1], db => Assert.Equal(10, db, 10));
            Assert.All(levels[2], db => Assert.Equal(20 + 10 * Log10(.101), db, 10));
        }
        Assert.All(report.Interaction, db => Assert.Equal(0, db, 10));
        Assert.All(report.ThirdInteraction, db => Assert.Equal(0, db, 10));
        Assert.Equal(12, report.Range);
    }

    [Fact]
    public void SharedDipAndDestructiveInterferenceAreDistinct()
    {
        static double Solo(double hz) => hz < 150 ? -18 : 0;
        var left = Read(0, Solo);
        var right = Read(0, Solo);
        var both = Read(6, hz => Solo(hz) + (hz is >= 800 and <= 1250 ? -12 : 20 * Log10(2)));
        var report = new StereoSweepReport(left, right, both);
        int bass = Array.FindIndex(left.Thirds, b => b.Hz == 100);
        int mid = Array.FindIndex(left.Thirds, b => b.Hz == 1000);
        Assert.Equal(10 * Log10(2), report.ThirdInteraction[bass], 10);
        Assert.Equal(-12 - 10 * Log10(2), report.ThirdInteraction[mid], 10);
        Assert.Equal(-18, report.ThirdLevels[0][bass] - report.ThirdLevels[0][mid], 10);
        Assert.True(report.Range >= report.Levels.SelectMany(x => x).Max(Abs));
        Assert.Equal(0, report.Range % 6);
    }

    [Fact]
    public void MissingEvidenceIsNotCancellation()
    {
        var left = Read(0, f => f < 250 ? double.NaN : 0);
        var right = Read(0, f => f > 2500 ? double.NaN : 0);
        var both = Read(0, f => f is >= 800 and <= 1250 ? double.NaN : 0);
        var report = new StereoSweepReport(left, right, both);
        Assert.True(double.IsNaN(report.Interaction[0]));
        Assert.True(double.IsNaN(report.Interaction[^1]));
        Assert.True(double.IsNaN(report.ThirdInteraction[Array.FindIndex(left.Thirds, b => b.Hz == 1000)]));
        Assert.True(double.IsFinite(report.ThirdInteraction[Array.FindIndex(left.Thirds, b => b.Hz == 400)]));
        Assert.Equal(0, report.Levels[1][0]);
        Assert.Throws<IOException>(() => new StereoSweepReport(left, right, SweepReport.Read([(42, 0)], null)));
    }

    [Fact]
    public void MeasuredDelayedSumHasItsOwnFrequencyDependentInteraction()
    {
        const int rate = 16000;
        var sweep = new ListenSweep(rate);
        Assert.True(double.IsNaN(sweep.MedianDb));
        SweepReport Pass(double l, double r)
        {
            var mic = new float[8 * rate];
            for (int i = 0; i < sweep.Signal.Length; i++)
            {
                mic[i + rate] += (float)l * sweep.Signal[i];
                mic[i + rate + rate / 200] += (float)r * sweep.Signal[i];
            }
            var bands = sweep.Analyze(mic);
            return SweepReport.Read(bands, sweep.BassTailDb, sweep.Decay, sweep.MedianDb);
        }
        var report = new StereoSweepReport(Pass(1, 0), Pass(0, .7), Pass(1, .7));
        Assert.Equal(20 * Log10(.7), report.Levels[1][0] - report.Levels[0][0], 5);
        // Opposite phase at 100 Hz, in phase at 200 Hz. Allow for the
        // finite band width and offset of the closest log-frequency bin.
        foreach (var (hz, gain) in new[] { (100, .3), (200, 1.7) })
        {
            var axis = report.Channels[0].Fine;
            int k = Array.IndexOf(axis, axis.MinBy(v => Abs(v.Hz - hz)));
            double expected = 10 * Log10(gain * gain / (1 + .7 * .7));
            Assert.InRange(Abs(report.Interaction[k] - expected), 0, .25);
        }
        Assert.Throws<IOException>(() => sweep.Analyze([]));
        Assert.True(double.IsNaN(sweep.MedianDb));
    }
}
