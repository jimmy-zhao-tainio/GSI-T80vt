using System.Collections.Concurrent;
using System.Text;
using T80.ConPty;
using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class ViShellTests
{
    [Fact]
    public async Task PowerShellViResolvesFilesAndScratchAgainstTheCurrentDirectory()
    {
        var root = Directory.CreateTempSubdirectory("T80 vi ");
        try
        {
            var folder = root.CreateSubdirectory("source [one]");
            string existing = Path.Combine(folder.FullName, "blå [1].lisp");
            string draft = Path.Combine(folder.FullName, "draft's $file.txt");
            File.WriteAllText(existing, "(+ 2 3)");
            var requests = new ConcurrentQueue<ViewRequest>();
            using var pipe = new ViewPipe(requests.Enqueue);
            var shell = Shell.PowerShell(pipe.Name, noProfile: true);
            string bootstrap = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));

            // Restrict only this child's executable search path so an installed
            // vi cannot shadow the alias. No interactive input enters history.
            string script = $$"""
                $env:PATH = $PWD.ProviderPath
                trap { Write-Host $_; exit 28 }
                {{bootstrap}}
                $ErrorActionPreference = 'Stop'
                if ((Get-Alias vi).Definition -ne 'Edit-T80') { exit 29 }
                Set-Location -LiteralPath 'source [one]'
                vi '.\blå [1].lisp'
                vim 'draft''s $file.txt'
                vi
                exit 17
                """;
            shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            using var session = PtySession.Start(shell.Executable, shell.Arguments, root.FullName, 100, 30);
            async Task Drain()
            {
                var screen = new TerminalScreen(100, 30);
                using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
                var buffer = new char[23];
                int n;
                while ((n = await reader.ReadAsync(buffer)) > 0)
                {
                    screen.Feed(buffer.AsSpan(0, n));
                    pipe.AfterOutput(screen);
                }
            }

            await Task.WhenAll(Drain(), session.ExitCode).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(17, await session.ExitCode);
            static void Check(ViewRequest message, string path, bool scratch)
            {
                Assert.True(message.Edit);
                Assert.Equal(scratch, message.Scratch);
                Assert.False(message.Inspect);
                Assert.Null(message.Entries);
                Assert.Null(message.Address);
                Assert.Equal(path, Assert.Single(message.Paths));
            }
            Assert.Collection(requests,
                file => Check(file, existing, false),
                file => Check(file, draft, false),
                scratch => Check(scratch, folder.FullName, true));
            Assert.Equal("(+ 2 3)", File.ReadAllText(existing));
            Assert.False(File.Exists(draft));
        }
        finally { root.Delete(recursive: true); }
    }
}
