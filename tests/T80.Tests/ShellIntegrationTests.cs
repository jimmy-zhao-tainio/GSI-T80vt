using System.Collections.Concurrent;
using System.Text;
using T80.ConPty;
using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class ShellIntegrationTests
{
    [Fact]
    public async Task PowerShellGroupsPipelineFilesThenInspectsOneInTheSameSession()
    {
        var directory = Directory.CreateTempSubdirectory("T80 view ");
        try
        {
            string first = Path.Combine(directory.FullName, "a.txt");
            string second = Path.Combine(directory.FullName, "b blå.txt");
            File.WriteAllText(first, "one");
            File.WriteAllText(second, "two");
            var requests = new ConcurrentQueue<ViewRequest>();
            var screen = new TerminalScreen(100, 30);
            var anchors = new ConcurrentQueue<(int Row, int Column)>();
            using var pipe = new ViewPipe(request =>
            {
                anchors.Enqueue((screen.CursorY, screen.CursorX));
                requests.Enqueue(request);
            });
            var shell = Shell.PowerShell(pipe.Name, noProfile: true);
            // Extend the real bootstrap. Never submit input to the user's command history.
            string script = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));
            script += """

                $ErrorActionPreference = 'Stop'
                if (Get-Command Set-PSReadLineOption -ErrorAction SilentlyContinue) {
                    Set-PSReadLineOption -HistorySaveStyle SaveNothing
                }
                Write-Host 'two files'
                Get-ChildItem -File *.txt | Sort-Object Name | view
                Write-Host 'one file'
                inspect 'b blå.txt'
                exit 17
                """;
            shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            using var session = PtySession.Start(shell.Executable, shell.Arguments, directory.FullName, 100, 30);
            async Task Drain()
            {
                // Simulate a busy UI receiving the pipe message before it has
                // consumed even the first line of terminal output.
                await Task.Delay(1500);
                using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
                char[] buffer = new char[29];
                int n;
                while ((n = await reader.ReadAsync(buffer)) > 0)
                {
                    screen.Feed(buffer.AsSpan(0, n));
                    pipe.AfterOutput(screen);
                }
            }
            var output = Drain();
            await Task.WhenAll(output, session.ExitCode).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(17, await session.ExitCode);
            Assert.Equal(new[] { (1, 0), (2, 0) }, anchors);

            Assert.Collection(requests,
                gallery =>
                {
                    Assert.False(gallery.Inspect);
                    Assert.Equal(new[] { first, second }, gallery.Paths);
                },
                inspect =>
                {
                    Assert.True(inspect.Inspect);
                    Assert.Equal(second, Assert.Single(inspect.Paths));
                });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
