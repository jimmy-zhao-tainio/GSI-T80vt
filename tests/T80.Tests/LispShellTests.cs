using System.Text;
using T80.ConPty;
using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class LispShellTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("T80 Lisp shell ");

    [Fact]
    public async Task BareLispAndTheIdlePromptUseTheShellsCurrentFilesystemDirectory()
    {
        var folder = root.CreateSubdirectory("blå [one] ' $");
        var requests = await Run("""
            Set-PSReadLineOption -HistorySaveStyle SaveNothing
            Set-Location -LiteralPath 'blå [one] '' $'
            """, input: async (pipe, session) =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                async Task Ready(string? directory)
                {
                    while (!pipe.Reading || pipe.PromptDirectory != directory)
                        await Task.Delay(20, timeout.Token);
                }
                void Send(string command) => session.Write(Encoding.UTF8.GetBytes(command + "\r"));

                await Ready(folder.FullName);
                Send("lisp; Push-Location Env:");
                await Ready(null);
                Send("Pop-Location; Set-Location ..");
                await Ready(root.FullName);
                Send("Invoke-T80Lisp; exit 17");
                await session.ExitCode.WaitAsync(timeout.Token);
                Assert.False(pipe.Reading);
                Assert.Null(pipe.PromptDirectory);
            });

        Assert.Collection(requests,
            first => Check(first, folder.FullName, runLisp: false, prompt: true),
            second => Check(second, root.FullName, runLisp: false, prompt: true));
    }

    [Fact]
    public async Task OnlyExplicitRunResolvesALiteralLispFileAgainstTheShellDirectory()
    {
        const string name = "blå's $probe [3].lisp";
        var folder = root.CreateSubdirectory("source [one]");
        string path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, "(+ 2 3)");
        File.WriteAllText(Path.Combine(root.FullName, name), "different file");

        var requests = await Run("""
            if ((Get-Alias lisp).Definition -ne 'Invoke-T80Lisp') { exit 29 }
            Set-Location -LiteralPath 'source [one]'
            lisp '.\blå''s $probe [3].lisp'
            view *.lisp
            inspect 'blå''s $probe [3].lisp'
            """);

        Assert.Collection(requests,
            run => Check(run, path, runLisp: true),
            view => Check(view, path, runLisp: false),
            inspect => Check(inspect, path, runLisp: false, inspect: true));
        Assert.Equal("(+ 2 3)", File.ReadAllText(path));
    }

    [Fact]
    public async Task PowerShellPrintsTheNextLineOnlyAfterLispFinishes()
    {
        string path = Path.Combine(root.FullName, "hold.lisp");
        File.WriteAllText(path, "42");
        var printed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Hold the callback for 200 ms. An early acknowledgement lets the next line win the race.
        bool printedEarly = false;
        var requests = await Run("""
            lisp 'hold.lisp'
            Write-Host 'AFTER-LISP'
            """,
            display: async () =>
            {
                printedEarly = await Task.WhenAny(printed.Task, Task.Delay(200)) == printed.Task;
                return true;
            },
            observe: text => { if (text.Contains("AFTER-LISP")) printed.TrySetResult(); });

        Check(Assert.Single(requests), path, runLisp: true);
        Assert.False(printedEarly);
        Assert.True(printed.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task RejectedEvaluationReportsFailureAndLeavesTheNextCommandUsable()
    {
        string path = Path.Combine(root.FullName, "failed.lisp");
        File.WriteAllText(path, "(error \"stop\")");
        int calls = 0;
        var requests = await Run("""
            try { lisp 'failed.lisp'; exit 33 } catch {
                if ($_.Exception.Message -ne 'T80 could not run the Lisp file.') { exit 34 }
            }
            view 'failed.lisp'
            """, display: () => Task.FromResult(++calls > 1));

        Assert.Collection(requests,
            run => Check(run, path, runLisp: true),
            view => Check(view, path, runLisp: false));
    }

    [Fact]
    public async Task InvalidPathsAndExtraArgumentsNeverReachTheBroker()
    {
        root.CreateSubdirectory("folder.lisp");
        string path = Path.Combine(root.FullName, "code1.lisp");
        File.WriteAllText(path, "42");
        File.WriteAllText(Path.Combine(root.FullName, "PATH"), "42");

        var requests = await Run("""
            foreach ($name in 'absent.lisp', 'folder.lisp', 'code[1].lisp', '*.lisp', '', $null, 'Env:PATH') {
                try { lisp $name; exit 30 } catch {}
            }
            try { lisp 'code1.lisp' 'code1.lisp'; exit 31 } catch {}
            Push-Location Env:
            try { lisp; exit 32 } catch {}
            Pop-Location
            lisp 'code1.lisp'
            """);

        Check(Assert.Single(requests), path, runLisp: true);
        Assert.False(File.Exists(Path.Combine(root.FullName, "absent.lisp")));
    }

    [Theory]
    [InlineData('F', 0)]
    [InlineData('F', 2)]
    [InlineData('P', 0)]
    [InlineData('P', 2)]
    public async Task BrokerRequiresOneLispTargetBeforeReadingAnyPaths(char action, byte count)
    {
        using var wire = new MemoryStream([(byte)action, count, 0, 0, 0]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ViewPipe.ReadRequest(wire, CancellationToken.None));
    }

    [Theory]
    [InlineData("Set-Alias lisp Write-Output -Scope Global")]
    [InlineData("function global:lisp { $args[0] }")]
    public async Task ExistingCommandSurvivesAndLongNameStillWorks(string setup)
    {
        string path = Path.Combine(root.FullName, "test.lisp");
        File.WriteAllText(path, "42");
        var requests = await Run("""
            if ((lisp 'unchanged') -ne 'unchanged') { exit 32 }
            Invoke-T80Lisp
            Invoke-T80Lisp 'test.lisp'
            """, setup);

        Assert.Collection(requests,
            prompt => Check(prompt, root.FullName, runLisp: false, prompt: true),
            run => Check(run, path, runLisp: true));
    }

    private static void Check(ViewRequest request, string path, bool runLisp, bool inspect = false, bool prompt = false)
    {
        Assert.Equal(path, Assert.Single(request.Paths));
        Assert.Equal(runLisp, request.RunLisp);
        Assert.Equal(prompt, request.LispPrompt);
        Assert.Equal(inspect, request.Inspect);
        Assert.False(request.Edit);
        Assert.False(request.Scratch);
        Assert.Null(request.Entries);
    }

    private async Task<List<ViewRequest>> Run(string commands, string setup = "",
        Func<Task<bool>>? display = null, Action<string>? observe = null, Func<ViewPipe, PtySession, Task>? input = null)
    {
        var requests = new List<ViewRequest>();
        using var pipe = new ViewPipe(request =>
        {
            requests.Add(request);
            return display?.Invoke() ?? Task.FromResult(true);
        });
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        string bootstrap = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));
        // Exercise the real session bootstrap without touching a profile,
        // command history or an installed Lisp executable on the host PATH.
        string script = $$"""
            $env:PATH = $PWD.ProviderPath
            trap { Write-Host $_ $_.InvocationInfo.Line; exit 28 }
            {{setup}}
            {{bootstrap}}
            $ErrorActionPreference = 'Stop'
            {{commands}}
            {{(input == null ? "exit 17" : "")}}
            """;
        shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var session = PtySession.Start(shell.Executable, shell.Arguments, root.FullName, 100, 30);
        var output = new StringBuilder();
        async Task Drain()
        {
            var screen = new TerminalScreen(100, 30);
            using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
            var buffer = new char[23];
            int n;
            while ((n = await reader.ReadAsync(buffer)) > 0)
            {
                output.Append(buffer, 0, n);
                observe?.Invoke(output.ToString());
                screen.Feed(buffer.AsSpan(0, n));
                pipe.AfterOutput(screen);
            }
        }

        await Task.WhenAll(Drain(), session.ExitCode, input?.Invoke(pipe, session) ?? Task.CompletedTask)
            .WaitAsync(TimeSpan.FromSeconds(20));
        int exitCode = await session.ExitCode;
        Assert.True(exitCode == 17, $"PowerShell exited {exitCode}. {output}");
        return requests;
    }

    public void Dispose() => root.Delete(recursive: true);
}
