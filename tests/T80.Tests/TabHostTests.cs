using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace T80.Tests;

public sealed class TabHostTests
{
    [Fact]
    public async Task SplitUsesSourceCoordinatesAndSavesWithoutShowingAWindow()
    {
        var folder = Directory.CreateTempSubdirectory("t80 tab ");
        var path = Path.Combine(folder.FullName, "Åsa's [1] & notes.md");
        const string original = "# Heading\r\nab🙂cd\r\n";
        File.WriteAllText(path, original);
        using var session = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "t80.exe"))
            {
                ArgumentList = { "-Tab", "split", path, "1", "4" },
                WorkingDirectory = folder.FullName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false)
            }
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            Assert.True(session.Start());
            void Send(object message) => session.StandardInput.WriteLine(JsonSerializer.Serialize(message));
            void Key(Keys code, string text = "", int mods = 0) => Send(new { type = "key", code, text, mods });
            Send(new { type = "size", x = 920, y = 496, code = 1 });
            var stream = session.StandardOutput.BaseStream;
            var header = new byte[12];
            await stream.ReadExactlyAsync(header, token);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header);
            Assert.InRange(length, 1, 2_000_000);
            Assert.Equal(920, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4)));
            Assert.Equal(496, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)));
            var first = new byte[length];
            await stream.ReadExactlyAsync(first, token);
            using (var png = new MemoryStream(first))
            using (var image = new Bitmap(png))
                Assert.Equal(new Size(920, 496), image.Size);
            Assert.Equal(IntPtr.Zero, session.MainWindowHandle);
            var drain = stream.CopyToAsync(Stream.Null, token);
            Send(new { type = "ack" });
            Send(new { type = "hide" });
            Key(Keys.X, "x");
            Send(new { type = "size", x = 900, y = 496, code = 1 });
            Send(new { type = "focus" });
            Key(Keys.I, "i");
            Key(Keys.X, "X");
            Key(Keys.Escape);
            Key(Keys.S, mods: 2);
            for (int i = 0; i < 2; i++)
            {
                Key(Keys.OemSemicolon, ":");
                Key(Keys.Q, "q");
                Key(Keys.Enter);
            }
            await session.WaitForExitAsync(token);
            await drain;
            Assert.Equal(0, session.ExitCode);
            Assert.Equal("# Heading\r\nab🙂Xcd\r\n", File.ReadAllText(path));
        }
        finally
        {
            if (!session.HasExited)
            {
                session.Kill(entireProcessTree: true);
                await session.WaitForExitAsync();
            }
            folder.Delete(recursive: true);
        }
    }
}
