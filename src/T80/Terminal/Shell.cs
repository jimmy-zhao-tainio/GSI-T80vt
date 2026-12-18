using System.Text;
using System.Threading.Channels;
using T80.ConPty;

namespace T80.Terminal;

internal sealed record Shell(string Executable, string[] Arguments)
{
    internal static Shell PowerShell(string pipeName, bool noProfile, bool demo = false, string? open = null)
    {
        var core = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "PowerShell", "7", "pwsh.exe");
        var windows = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        static string Read(string name)
        {
            using var source = typeof(Shell).Assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(source);
            // The encoded bootstrap shares the Windows command line with
            // the startup path. Keep indentation in the sources only.
            var code = new StringBuilder();
            while (reader.ReadLine() is { } line) code.Append(line.TrimStart()).Append('\n');
            return code.ToString();
        }
        var script = (Read("View.ps1") + "\n" + Read("Listing.ps1")).Replace("__PIPE__", pipeName);
        if (demo)
            script += """

                Get-Item .\samples\Aperture.stl, .\samples\Nautilus.stl, .\samples\Trefoil.stl | view
                """;
        if (open != null)
        {
            static string Literal(string value) =>
                $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";
            script += $"\r\ninspect -Path (Get-Item -LiteralPath {Literal(open)})\r\n";
        }
        var command = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string[] flags = noProfile ? ["-NoProfile"] : [];
        return new Shell(File.Exists(core) ? core : windows,
            ["-NoLogo", .. flags, "-NoExit", "-EncodedCommand", command]);
    }
}

// One writer keeps key sequences and paste operations ordered. Backpressure
// on output bounds the number of unpainted chunks queued to the UI thread.
internal sealed class TerminalSession : IDisposable
{
    private readonly PtySession pty;
    private readonly CancellationTokenSource stop = new();
    private readonly record struct Submission(string Text, TaskCompletionSource? Receipt, CancellationToken Cancel);
    private readonly Channel<Submission> input = Channel.CreateUnbounded<Submission>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Channel<(int Columns, int Rows)> sizes =
        Channel.CreateBounded<(int, int)>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    private readonly SemaphoreSlim capacity = new(32);
    private readonly SynchronizationContext ui;
    private readonly Action<string> receive;
    private readonly Action<int> exited;

    internal TerminalSession(Shell shell, string cwd, int cols, int rows, SynchronizationContext ui,
        Action<string> receive, Action<int> exited)
    {
        this.ui = ui;
        this.receive = receive;
        this.exited = exited;
        pty = PtySession.Start(shell.Executable, shell.Arguments, cwd, cols, rows);
        _ = Task.Run(ReadOutput);
        _ = Task.Run(WriteInput);
        _ = Task.Run(ResizeWorker);
    }

    internal void Send(string value) => input.Writer.TryWrite(new(value, null, default));

    // The operator waits for the PTY write before issuing more input. Human
    // keys and device replies continue to use the same ordered writer.
    internal Task Submit(string value, CancellationToken cancel)
    {
        var receipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!input.Writer.TryWrite(new(value, receipt, cancel)))
            receipt.TrySetException(new IOException("Shell input ended."));
        return receipt.Task.WaitAsync(cancel);
    }
    internal void Resize(int cols, int rows) => sizes.Writer.TryWrite((cols, rows));

    // ResizePseudoConsole can wait on conhost's output pipe. Keep the UI
    // available to drain it, and coalesce obsolete sizes during live resize.
    private async Task ResizeWorker()
    {
        try
        {
            await foreach (var size in sizes.Reader.ReadAllAsync(stop.Token))
            {
                if (pty.ExitCode.IsCompleted) return;
                pty.Resize(size.Columns, size.Rows);
            }
        }
        catch (Exception ex) { if (!pty.ExitCode.IsCompleted) Report(ex); }
    }

    private async Task ReadOutput()
    {
        var buf = new char[8192];
        try
        {
            using var reader = new StreamReader(pty.Output, new UTF8Encoding(false), false, buf.Length, true);
            while (!stop.IsCancellationRequested)
            {
                int n = reader.Read(buf);
                if (n == 0) break;
                await capacity.WaitAsync(stop.Token);
                var chunk = new string(buf, 0, n);
                ui.Post(_ =>
                {
                    try { if (!stop.IsCancellationRequested) receive(chunk); }
                    finally { capacity.Release(); }
                }, null);
            }
            if (stop.IsCancellationRequested) return;
            int code = await pty.ExitCode;
            ui.Post(_ => { if (!stop.IsCancellationRequested) exited(code); }, null);
        }
        catch (Exception ex) { Report(ex); }
    }

    private async Task WriteInput()
    {
        try
        {
            await foreach (var item in input.Reader.ReadAllAsync(stop.Token))
            {
                if (item.Cancel.IsCancellationRequested) continue;
                try
                {
                    pty.Write(Encoding.UTF8.GetBytes(item.Text));
                    item.Receipt?.TrySetResult();
                }
                catch (Exception ex) { item.Receipt?.TrySetException(ex); throw; }
            }
        }
        catch (Exception ex) { Report(ex); }
        finally
        {
            input.Writer.TryComplete();
            while (input.Reader.TryRead(out var pending)) pending.Receipt?.TrySetCanceled();
        }
    }

    private void Report(Exception ex)
    {
        if (!stop.IsCancellationRequested)
            ui.Post(_ =>
            {
                if (stop.IsCancellationRequested) return;
                receive("\r\nT80: " + ex.Message);
                exited(-1);
            }, null);
    }

    public void Dispose()
    {
        stop.Cancel();
        input.Writer.TryComplete();
        sizes.Writer.TryComplete();
        pty.Dispose();
    }
}
