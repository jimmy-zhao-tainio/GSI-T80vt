using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace T80.ConPty;

/// <summary>A single Windows pseudoconsole and its process tree. Read and write on separate workers.</summary>
public sealed class PtySession : IDisposable
{
    private readonly SafeFileHandle _job;
    private readonly Win32.ConsoleHandle _console;
    private readonly FileStream _input;
    private int _disposed;

    /// <summary>Raw UTF-8/VT bytes. Use one reader and drain through EOF, including during normal exit.</summary>
    public Stream Output { get; }

    /// <summary>The shell's exit status. Output can still contain unread bytes when this completes.</summary>
    public Task<int> ExitCode { get; }

    private PtySession(SafeFileHandle job, Win32.ConsoleHandle console, SafeProcessHandle process,
                       FileStream input, FileStream output)
    {
        _job = job;
        _console = console;
        _input = input;
        Output = output;
        // ClosePseudoConsole can wait on conhost's final writes before Windows 11 24H2.
        // Never close it on the output reader, input worker, or UI thread.
        ExitCode = Task.Factory.StartNew(() => WaitForExit(process, job, input, console),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static PtySession Start(string executable, IReadOnlyList<string> arguments,
                                   string workingDirectory, int columns, int rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        if (executable.Contains('"') || executable.Contains('\0'))
            throw new ArgumentException("Expected an unquoted executable path.", nameof(executable));
        string directory = Path.GetFullPath(workingDirectory);
        var size = Size(columns, rows);
        var command = BuildCommandLine(executable, arguments);

        var job = Win32.CreateSessionJob();
        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        FileStream? input = null, output = null;
        Win32.ConsoleHandle? console = null;
        SafeProcessHandle? process = null;
        try
        {
            // ConPTY requires synchronous handles. Null security attributes keep all
            // four endpoints non-inheritable. Only the host ends survive startup.
            if (!Win32.CreatePipe(out inputRead, out inputWrite, 0, 0) ||
                !Win32.CreatePipe(out outputRead, out outputWrite, 0, 0))
                throw Win32.Error(nameof(Win32.CreatePipe));

            input = new FileStream(inputWrite, FileAccess.Write, 1, isAsync: false);
            output = new FileStream(outputRead, FileAccess.Read, 1, isAsync: false);
            Marshal.ThrowExceptionForHR(Win32.CreatePseudoConsole(size, inputRead, outputWrite, 0, out console));
            process = Win32.Spawn(console, job, executable, command, directory);
            return new PtySession(job, console, process, input, output);
        }
        catch
        {
            job.Dispose();
            process?.Dispose();
            output?.Dispose();
            outputRead?.Dispose();
            input?.Dispose();
            inputWrite?.Dispose();
            console?.Dispose();
            throw;
        }
        finally
        {
            inputRead?.Dispose();
            outputWrite?.Dispose();
        }
    }

    /// <summary>Writes the bytes unchanged. The caller serializes writes on its own worker.</summary>
    public void Write(ReadOnlySpan<byte> bytes)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _input.Write(bytes);
    }

    public void Resize(int columns, int rows)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Marshal.ThrowExceptionForHR(Win32.ResizePseudoConsole(_console, Size(columns, rows)));
    }

    /// <summary>Ends the session and all its descendants. Pending output is discarded.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _job.Dispose();
        Output.Dispose();
        _input.Dispose();
    }

    private static int WaitForExit(SafeProcessHandle process, SafeFileHandle job,
                                   FileStream input, Win32.ConsoleHandle console)
    {
        using (process)
        using (console)
        using (input)
        using (job)
        {
            if (Win32.WaitForSingleObject(process, uint.MaxValue) != 0)
                throw Win32.Error(nameof(Win32.WaitForSingleObject));
            if (!Win32.GetExitCodeProcess(process, out int code))
                throw Win32.Error(nameof(Win32.GetExitCodeProcess));
            return code;
        }
    }

    private static Win32.Coord Size(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, short.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, short.MaxValue);
        return new Win32.Coord((short)columns, (short)rows);
    }

    // Quote each argv element using Windows backslash/quote rules, including
    // empty arguments and runs of backslashes before the closing quote.
    private static StringBuilder BuildCommandLine(string executable, IReadOnlyList<string> arguments)
    {
        var line = new StringBuilder().Append('"').Append(executable).Append('"');
        foreach (var argument in arguments)
        {
            if (argument is null || argument.Contains('\0'))
                throw new ArgumentException("Arguments must be non-null and cannot contain NUL.", nameof(arguments));
            line.Append(" \"");
            int slashes = 0;
            foreach (char ch in argument)
            {
                if (ch == '\\')
                {
                    slashes++;
                    continue;
                }
                line.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
                line.Append(ch);
                slashes = 0;
            }
            line.Append('\\', slashes * 2).Append('"');
        }
        return line;
    }
}
