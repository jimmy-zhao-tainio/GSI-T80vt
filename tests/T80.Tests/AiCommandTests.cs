using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace T80.Tests;

public sealed class AiCommandTests
{
    [Fact]
    public async Task InvokedInstallerLeavesAQuietCommandThatQueuesOnlyNonemptyMessages()
    {
        var result = await Run("""
            ai
            ai '   '
            ai check 'two  words' "Jimmy's" 'blå $x; (literal)'
            """);
        Assert.True(result.ExitCode == 0, result.Errors);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Output);
        Assert.Equal(new[] { "queue", "--thread", result.Thread, "--message", "check two  words Jimmy's blå $x; (literal)" },
            Assert.Single(result.Calls));
    }

    [Fact]
    public async Task CommasInAnUnquotedMessageKeepTheWordsOnBothSides()
    {
        var result = await Run("""
            ai good, this could turn out to be useful
            ai well, yes, please check red, green, blue
            ai 'x,y' and 'x,  y'
            """);
        Assert.True(result.ExitCode == 0, result.Errors);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Output);
        Assert.Equal(new[]
        {
            "good, this could turn out to be useful",
            "well, yes, please check red, green, blue",
            "x,y and x,  y"
        }, result.Calls.Select(call => call[4]));
    }

    [Fact]
    public async Task FailedEnqueueShowsTheDiagnosticAndExitCode()
    {
        var result = await Run("ai try again", fail: true);
        Assert.Equal(new[] { "queue", "--thread", result.Thread, "--message", "try again" }, Assert.Single(result.Calls));
        Assert.Contains("stub rejected the message", result.Output);
        Assert.Contains("exit 27", result.Errors);
    }

    private sealed record Result(string Thread, int ExitCode, string Output, string Errors, string[][] Calls);

    private static async Task<Result> Run(string commands, bool fail = false)
    {
        string installer = Path.Combine(AppContext.BaseDirectory, "link", "ai.ps1");
        Assert.True(File.Exists(installer), installer);
        var folder = Directory.CreateTempSubdirectory("T80 ai test ");
        try
        {
            string thread = Guid.NewGuid().ToString();
            string stub = Path.Combine(folder.FullName, "queue stub.ps1");
            string capture = Path.Combine(folder.FullName, "calls.txt");
            string script = Path.Combine(folder.FullName, "exercise.ps1");
            File.WriteAllText(stub, """
                $line = ConvertTo-Json -Compress -InputObject $args
                [IO.File]::AppendAllText($env:T80_CAPTURE, $line + [Environment]::NewLine)
                if ($env:T80_FAIL -eq 'yes') {
                    $global:LASTEXITCODE = 27
                    'stub rejected the message'
                } else {
                    $global:LASTEXITCODE = 0
                    'stub receipt'
                }
                """, Encoding.UTF8);
            File.WriteAllText(script, """
                & $env:T80_INSTALL -Thread $env:T80_THREAD -Codex $env:T80_STUB
                if (-not (Test-Path Function:ai)) { throw 'ai was not installed in the calling session.' }
                """ + "\n" + commands, Encoding.UTF8);

            // The executable path is absolute. Even an accidental lookup of the
            // default Codex command cannot reach a real installation via PATH.
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder.FullName,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script }
            };
            start.Environment["PATH"] = folder.FullName;
            start.Environment["CODEX_HOME"] = folder.FullName;
            start.Environment["T80_INSTALL"] = installer;
            start.Environment["T80_THREAD"] = thread;
            start.Environment["T80_STUB"] = stub;
            start.Environment["T80_CAPTURE"] = capture;
            start.Environment["T80_FAIL"] = fail ? "yes" : "no";
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
            }
            string[][] calls = File.Exists(capture)
                ? File.ReadLines(capture).Select(s => JsonSerializer.Deserialize<string[]>(s)!).ToArray() : [];
            return new(thread, child.ExitCode, await output, await errors, calls);
        }
        finally { folder.Delete(recursive: true); }
    }
}
