using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Xunit;

namespace T80.ConPty.Tests;

public sealed class PtySessionTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly string PowerShell = Path.Combine(
        Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("T80 PTY ");

    private PtySession Run(string script, params string[] arguments)
    {
        string path = Path.Combine(_directory.FullName, "session test.ps1");
        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return PtySession.Start(PowerShell,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", path, .. arguments],
            _directory.FullName, 100, 30);
    }

    // ConPTY emits VT control sequences around text. Match short ASCII markers
    // without assuming a particular number or alignment of native pipe reads.
    private static async Task<string> ReadThrough(StreamReader reader, string marker)
    {
        var buffer = new char[1024];
        var text = new StringBuilder();
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory()).AsTask().WaitAsync(timeout.Token);
            if (read == 0)
                throw new EndOfStreamException($"Missing {marker}. Output: {text}");
            text.Append(buffer, 0, read);
            if (text.ToString().Contains(marker, StringComparison.Ordinal))
                return text.ToString();
        }
    }

    [Fact]
    public async Task RunsInRequestedDirectoryPreservesArgumentsAndDrainsFinalOutput()
    {
        using var session = Run("""
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            if ((Get-Location).Path -ne $PSScriptRoot) { exit 91 }
            [Console]::WriteLine("args=<$($args.Count)>:<$($args[0])>:<$($args[1])>:<$($args[2])>")
            [Console]::WriteLine("slut åäö ✓")
            exit 37
            """, @"path with spaces\", "a\"b", "");
        using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
        var output = reader.ReadToEndAsync();
        Assert.Equal(37, await session.ExitCode.WaitAsync(Timeout));
        var text = await output.WaitAsync(Timeout);
        Assert.Contains("args=<3>:<path with spaces\\>:<a\"b>:<>", text);
        Assert.Contains("slut åäö ✓", text);
    }

    [Fact]
    public async Task ConsoleReportsActualSizeAndAcceptsUtf8InputAfterResize()
    {
        using var session = Run("""
            $ErrorActionPreference = 'Stop'
            [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            if ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected) { exit 92 }
            [Console]::WriteLine("before=$([Console]::WindowWidth)x$([Console]::WindowHeight) READY")
            $line = [Console]::ReadLine()
            [Console]::WriteLine("after=$([Console]::WindowWidth)x$([Console]::WindowHeight) received=<$line>")
            """);
        using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
        var before = await ReadThrough(reader, "READY");
        Assert.Contains("before=100x30", before);
        session.Resize(118, 42);
        session.Write("blåbär\r"u8);
        var tail = await reader.ReadToEndAsync().WaitAsync(Timeout);
        Assert.Equal(0, await session.ExitCode.WaitAsync(Timeout));
        Assert.Contains("after=118x42 received=<blåbär>", tail);
    }

    [Fact]
    public async Task DisposeUnblocksTheReaderAndStopsChildAndGrandchild()
    {
        using var session = Run("""
            $ErrorActionPreference = 'Stop'
            $info = [Diagnostics.ProcessStartInfo]::new("$PSHOME\powershell.exe", '-NoLogo -NoProfile -NonInteractive -Command "Start-Sleep -Seconds 45"')
            $info.UseShellExecute = $false
            $info.CreateNoWindow = $true
            $child = [Diagnostics.Process]::Start($info)
            [Console]::WriteLine("pids=$PID,$($child.Id) READY")
            Start-Sleep -Seconds 45
            """);
        using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
        var text = await ReadThrough(reader, "READY");
        var ids = text.Split("pids=")[1].Split(' ')[0].Split(',');
        using var parent = Process.GetProcessById(int.Parse(ids[0]));
        using var child = Process.GetProcessById(int.Parse(ids[1]));
        var processes = Task.WhenAll(parent.WaitForExitAsync(), child.WaitForExitAsync());
        var draining = reader.ReadToEndAsync();
        await Task.Run(session.Dispose).WaitAsync(Timeout);
        session.Dispose();
        await processes.WaitAsync(Timeout);
        await session.ExitCode.WaitAsync(Timeout);
        try { await draining.WaitAsync(Timeout); }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        Assert.Throws<ObjectDisposedException>(() => session.Resize(100, 30));
        Assert.Throws<ObjectDisposedException>(() => session.Write("x"u8));
    }

    [Fact]
    public async Task DisposeDoesNotRequireAnOutputConsumerOrWritableInput()
    {
        using var session = Run("""
            [Console]::WriteLine('START')
            $null = [Console]::ReadLine()
            $end = [DateTime]::UtcNow.AddSeconds(10)
            $line = '1234567890' * 40
            while ([DateTime]::UtcNow -lt $end) { [Console]::WriteLine($line) }
            """);
        using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
        await ReadThrough(reader, "START");
        session.Write("go\r"u8);
        var writing = Task.Run(() =>
        {
            try { session.Write(new byte[1024 * 1024]); }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });
        await Task.Delay(100);
        await Task.Run(session.Dispose).WaitAsync(Timeout);
        await Task.WhenAll(writing, session.ExitCode).WaitAsync(Timeout);
    }

    [Fact]
    public async Task StartupFailureIsVisibleAndDoesNotBreakTheNextSession()
    {
        string missing = Path.Combine(_directory.FullName, "missing.exe");
        var error = Assert.Throws<Win32Exception>(() => PtySession.Start(missing, [], _directory.FullName, 80, 25));
        Assert.Equal(2, error.NativeErrorCode);
        using var session = Run("exit 0");
        var drain = session.Output.CopyToAsync(Stream.Null);
        Assert.Equal(0, await session.ExitCode.WaitAsync(Timeout));
        await drain.WaitAsync(Timeout);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(100, -1)]
    [InlineData(32768, 10)]
    [InlineData(80, 65537)]
    public void InvalidSizesAreRejectedBeforeNativeConversion(int columns, int rows)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PtySession.Start(PowerShell, [], _directory.FullName, columns, rows));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
