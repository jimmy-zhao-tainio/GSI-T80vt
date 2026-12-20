using System.Text;
using T80.ConPty;
using T80.Lisp;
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

    [Fact]
    public async Task InspectKeepsTypedPipelineRowsSeparateFromFileGalleries()
    {
        for (int i = 1; i <= 40; i++)
            File.WriteAllBytes(Path.Combine(root.FullName, $"{i:D2}.bin"), new byte[i]);
        var requests = await Run("""
            Get-ChildItem . -File -Recurse | Sort-Object Name | inspect
            Get-Item 01.bin | inspect -Property Name,Length
            Get-Item 01.bin | view -FullScreen
            Get-Process -Id $PID | inspect
            """);

        Assert.Equal(4, requests.Count);
        Assert.True(requests[0].Inspect);
        Assert.Empty(requests[0].Paths);
        var files = Assert.IsType<InspectionData>(requests[0].Data);
        Assert.Equal(["DirectoryName", "Name", "Length", "Extension", "LastWriteTime", "FullName"], files.Columns);
        Assert.Equal(40, files.Rows.Length);
        for (int i = 1; i <= files.Rows.Length; i++)
        {
            string name = $"{i:D2}.bin";
            var row = files.Rows[i - 1];
            Assert.Equal<string?[]>(["s" + root.FullName, "s" + name, "n" + i, "s.bin"], row[..4]);
            Assert.StartsWith("s", row[4]);
            Assert.Equal("s" + Path.Combine(root.FullName, name), row[5]);
        }
        var projection = Assert.IsType<InspectionData>(requests[1].Data);
        Assert.Equal(["Name", "Length"], projection.Columns);
        Assert.Equal<string?[]>(["s01.bin", "n1"], Assert.Single(projection.Rows));
        Check(requests[2], Path.Combine(root.FullName, "01.bin"), runLisp: false, inspect: true);
        Assert.Null(requests[2].Data);
        var processes = Assert.IsType<InspectionData>(requests[3].Data);
        Assert.Equal(["ProcessName", "Id", "CPU", "WorkingSet64", "PrivateMemorySize64", "Handles"], processes.Columns);
        var process = Assert.Single(processes.Rows);
        Assert.StartsWith("s", process[0]);
        Assert.StartsWith("n", process[1]);
        Assert.StartsWith("n", process[3]);
    }

    [Fact]
    public async Task InspectKeepsMissingEmptyAndLiteralTextDistinctAndUnionsColumnsByName()
    {
        var requests = await Run("""
            @() | inspect
            [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo('sv-SE')
            $a = [pscustomobject]@{A=''; B=12.25; Tag=$false}
            $b = [pscustomobject]@{b=$null; C='#.(error "stop")'; Tag=$true}
            $a, $b, @{C='blå'; A='12.25'} | inspect
            12,'12',$false,$null,'',[uint64]::MaxValue | inspect
            $wide = @{}
            foreach ($i in 0..128) { $wide["Column$i"] = $i }
            try { $wide | inspect; exit 31 } catch {}
            try { 1 | inspect -Property Name,NAME; exit 32 } catch {}
            'ok' | inspect
            """);

        Assert.Equal(3, requests.Count);
        var data = Assert.IsType<InspectionData>(requests[0].Data);
        Assert.Equal(["A", "B", "Tag", "C"], data.Columns);
        Assert.Equal<string?[]>(["s", "n12.25", "bfalse", null], data.Rows[0]);
        Assert.Equal<string?[]>([null, null, "btrue", "s#.(error \"stop\")"], data.Rows[1]);
        Assert.Equal<string?[]>(["s12.25", null, null, "sblå"], data.Rows[2]);
        var values = Assert.IsType<InspectionData>(requests[1].Data);
        Assert.Equal(["Value"], values.Columns);
        Assert.Equal(["n12", "s12", "bfalse", null, "s", "n18446744073709551615"], values.Rows.Select(row => row[0]));
        Assert.Equal("sok", requests[2].Data!.Rows[0][0]);
    }

    [Fact]
    public async Task InspectionPipeRejectsMalformedOrOversizeSnapshots()
    {
        async Task Reject(int height, int width, byte[] payload, int? length = null)
        {
            using var wire = new MemoryStream();
            using var writer = new BinaryWriter(wire);
            writer.Write((byte)'I');
            writer.Write(length ?? payload.Length + 8);
            writer.Write(height);
            writer.Write(width);
            writer.Write(payload);
            wire.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => ViewPipe.ReadRequest(wire, CancellationToken.None));
        }
        await Reject(1, 1, [], 32 * 1024 * 1024 + 1);
        await Reject(100_001, 1, []);
        await Reject(1, 129, []);
        await Reject(100_000, 21, []);
        await Reject(1, 1, [2, 0, 0, 1, 65]); // More fields than declared.
        await Reject(1, 1, [1, 2, 110, 97, 1, 65]); // Invalid number.
        await Reject(1, 1, [1, 2, 115, 255, 1, 65]); // Invalid UTF-8.
        await Reject(1, 1, [1, 0, 1, 65, 1]); // Trailing bytes.
        await Reject(1, 2, [2, 0, 0, 1, 65, 1, 97]); // Duplicate headers.
        await Reject(1, 1, [1, 255, 255, 255, 255, 127]); // Invalid string length.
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
        string bootstrap = shell.Arguments[^1];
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
        shell.Arguments[^1] = script;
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
