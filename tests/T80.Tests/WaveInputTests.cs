using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class WaveInputTests
{
    internal static byte[] Wave(int format, int bits, byte[] data, bool duplicate = false, int fmtSize = 16)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(fmtSize);
        writer.Write((ushort)(fmtSize == 40 ? 0xfffe : format));
        writer.Write((short)1);
        writer.Write(48000);
        writer.Write(48000 * (bits / 8));
        writer.Write((short)(bits / 8));
        writer.Write((short)bits);
        if (fmtSize == 18) writer.Write((short)0);
        if (fmtSize == 40)
        {
            writer.Write((short)22);
            writer.Write((short)bits);
            writer.Write(4); // Front center
            writer.Write(new Guid($"{format:x8}-0000-0010-8000-00aa00389b71").ToByteArray());
        }
        writer.Write("JUNK"u8);
        writer.Write(1);
        writer.Write((short)0);
        for (int i = 0; i < (duplicate ? 2 : 1); i++)
        {
            writer.Write("data"u8);
            writer.Write(data.Length);
            writer.Write(data);
            if (data.Length % 2 != 0) writer.Write((byte)0);
        }
        buffer.Position = 4;
        writer.Write((int)buffer.Length - 8);
        return buffer.ToArray();
    }

    [Fact]
    public async Task LispReadsUnscaledMonoSamplesAndRejectsAmbiguousOrCorruptWaves()
    {
        using var image = new LispSession();
        string path = Path.GetTempFileName();
        try
        {
            async Task<Reply> Read(byte[] file, string expected = "#()")
            {
                File.WriteAllBytes(path, file);
                return await image.Ask(new("eval", $$"""
                    (let ((pair (%read-wave "{{path.Replace('\\', '/')}}")))
                      (if (and (= (aref pair 0) 48000)
                               (equalp (aref pair 1) {{expected}})) 1 0))
                    """)).WaitAsync(TimeSpan.FromSeconds(45));
            }
            async Task Check(byte[] file, string expected)
            {
                var reply = await Read(file, expected);
                Assert.Null(reply.Error);
                Assert.Equal("1", reply.Value);
            }
            await Check(Wave(1, 16, [0, 0, 0, 128, 0, 64]), "#(0 -1 1/2)");
            await Check(Wave(1, 24, [0, 0, 0, 255, 255, 255, 0, 0, 64]), "#(0 -1/8388608 1/2)");
            await Check(Wave(1, 32, [0, 0, 0, 128, 1, 0, 0, 0]), "#(-1 1/2147483648)");
            await Check(Wave(3, 32, BitConverter.GetBytes(1.25f)), "#(5/4)");
            foreach (int size in new[] { 18, 40 })
            {
                await Check(Wave(1, 24, [0, 0, 64], fmtSize: size), "#(1/2)");
                var floats = Wave(3, 32, BitConverter.GetBytes(-1.25f), fmtSize: size);
                await Check(floats, "#(-5/4)");
                floats[36] += 2;
                Assert.NotNull((await Read(floats)).Error);
            }

            byte[] stereo = Wave(1, 16, [0, 0, 0, 0]);
            stereo[22] = 2;
            foreach (var bad in new[] {
                stereo, Wave(1, 24, [0, 0]), Wave(1, 16, [0, 0], true),
                Wave(3, 32, BitConverter.GetBytes(float.NaN)),
                Wave(1, 16, [0, 0])[..^1], Wave(1, 16, new byte[2 * 1048577])
            })
                Assert.NotNull((await Read(bad)).Error);
        }
        finally { File.Delete(path); }
    }
}
