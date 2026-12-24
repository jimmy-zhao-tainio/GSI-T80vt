using NAudio.Wave;
using T80.Acoustics;
using Xunit;

namespace T80.Tests;

public sealed class StudioAudioTests
{
    [Fact]
    public void ExportKeepsSignedPressureClockAndChannelOrderAndRefusesOverwrite()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
        try
        {
            double[] left = [0, 0, -2.25, 1.125, -1.0 / 3];
            double[] right = [-.125, 0, 0, 0, 3.75];
            StudioAudio.Save(path, 44100, left, right);
            using (var independent = new WaveFileReader(path))
            {
                Assert.Equal(WaveFormatEncoding.IeeeFloat, independent.WaveFormat.Encoding);
                Assert.Equal(44100, independent.WaveFormat.SampleRate);
                Assert.Equal(32, independent.WaveFormat.BitsPerSample);
                Assert.Equal(2, independent.WaveFormat.Channels);
                Assert.Equal((long)left.Length, independent.SampleCount);
                for (int i = 0; i < left.Length; i++)
                    Assert.Equal(new[] { (float)left[i], (float)right[i] }, independent.ReadNextSampleFrame());
            }

            Assert.Throws<IOException>(() => StudioAudio.Save(path, 48000, right, left));
            var (samples, rate) = StudioAudio.Read(path);
            Assert.Equal(44100, rate);
            Assert.Equal(Array.ConvertAll(left, x => (double)(float)x), samples);
            Assert.Equal(right, StudioAudio.Read(path, 1).Samples);
            Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Read(path, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Read(path, -1));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ImportDecodesSignedPcmAndExtensibleFloatAcrossPaddedChunks()
    {
        string path = Path.GetTempFileName();
        try
        {
            void Check(byte[] file, params double[] expected)
            {
                File.WriteAllBytes(path, file);
                var (samples, rate) = StudioAudio.Read(path);
                Assert.Equal(48000, rate);
                Assert.Equal(expected, samples);
                Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Read(path, 1));
            }
            Check(WaveInputTests.Wave(1, 16, [0, 128, 1, 0, 255, 127]), -1, 1d / 32768, 32767d / 32768);
            Check(WaveInputTests.Wave(1, 24, [0, 0, 128, 255, 255, 255, 0, 0, 64], fmtSize: 40),
                  -1, -1d / 8388608, .5);
            Check(WaveInputTests.Wave(1, 32, [0, 0, 0, 128, 1, 0, 0, 0], fmtSize: 18),
                  -1, 1d / 2147483648);
            Check(WaveInputTests.Wave(3, 32, BitConverter.GetBytes(-8.25f), fmtSize: 40), -8.25);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PackedStereoPcmHasNoDriftAtReadBlockBoundaries()
    {
        const int frames = 1437;
        byte[] pairs = new byte[frames * 6];
        for (int i = 0; i < frames; i++)
        {
            pairs[6 * i + 2] = 128;
            pairs[6 * i + 3] = (byte)i;
            pairs[6 * i + 4] = (byte)(i >> 8);
        }
        var file = WaveInputTests.Wave(1, 24, pairs);
        file[22] = 2;
        BitConverter.GetBytes(48000 * 6).CopyTo(file, 28);
        file[32] = 6;
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, file);
            Assert.Equal(Enumerable.Repeat(-1d, frames), StudioAudio.Read(path).Samples);
            Assert.Equal(Enumerable.Range(0, frames).Select(i => i / 8388608d), StudioAudio.Read(path, 1).Samples);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MalformedInputAndUnrepresentableOutputAreRejected()
    {
        string path = Path.GetTempFileName();
        try
        {
            foreach (var file in new[] {
                WaveInputTests.Wave(1, 24, [0, 1]),
                WaveInputTests.Wave(1, 16, [0, 1], duplicate: true),
                WaveInputTests.Wave(1, 16, [0, 1])[..^1],
                WaveInputTests.Wave(3, 32, BitConverter.GetBytes(float.NaN))
            })
            {
                File.WriteAllBytes(path, file);
                Assert.Throws<InvalidDataException>(() => StudioAudio.Read(path));
            }
        }
        finally { File.Delete(path); }
        Assert.Throws<InvalidDataException>(() => StudioAudio.Save(path, 48000, [1], [double.MaxValue]));
        Assert.Throws<ArgumentException>(() => StudioAudio.Save(path, 48000, [1], [0, 1]));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void CausalConvolutionStartsFromRestAndPadsToTheRequestedLength()
    {
        double[] x = [0, 1, 2, -1], h = [0, 0, 3, 2, -1];
        Assert.Equal(new double[] { 0, 0, 0, 3, 8, 0, -4, 1, 0, 0 }, StudioAudio.Convolve(x, h, 10));
        Assert.Equal(new double[] { 0, 0, 0, 3 }, StudioAudio.Convolve(x, h, 4));
        Assert.Equal(new double[8], StudioAudio.Convolve([], h, 8));
        Assert.Equal(new double[7], StudioAudio.Convolve(x, [0], 7));
        Assert.Empty(StudioAudio.Convolve(x, h, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StudioAudio.Convolve(x, h, -1));
    }

    [Theory]
    [InlineData(250)]
    [InlineData(1009)]
    [InlineData(1431)]
    public void FftConvolutionAgreesWithDirectSummationAcrossBlocksAndTail(int length)
    {
        var random = new Random(1984);
        var x = new double[1081];
        var h = new double[147];
        for (int i = 11; i < x.Length; i++) x[i] = random.NextDouble() - .5;
        for (int i = 19; i < h.Length; i++) h[i] = random.NextDouble() - .5;
        var expected = new double[length];
        for (int t = 0; t < length; t++)
            for (int j = Math.Max(0, t - x.Length + 1); j <= Math.Min(h.Length - 1, t); j++)
                expected[t] += x[t - j] * h[j];

        foreach (var actual in new[] { StudioAudio.Convolve(x, h, length), StudioAudio.Convolve(h, x, length) })
        {
            Assert.Equal(length, actual.Length);
            Assert.Equal(new double[30], actual[..30]);
            for (int i = 0; i < length; i++)
                Assert.InRange(Math.Abs(expected[i] - actual[i]), 0, 1e-12);
        }
    }
}
