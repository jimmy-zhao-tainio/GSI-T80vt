using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using T80.Screen;

namespace T80.Terminal;

// The window dials out to one companion. A new attachment gets a new
// instance, including its own input cancellation, revision and output queue.
// Only the UI thread reads the screen and submits PTY input. A stalled client
// loses the link rather than delaying terminal output or dropping silent gaps.
internal sealed class ShellLink(TerminalScreen screen, TerminalSession shell, Func<string> focus,
    Func<bool> reading, Action changed) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<object> messages = Channel.CreateBounded<object>(
        new BoundedChannelOptions(96) { SingleReader = true, SingleWriter = true });
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false
    };
    private sealed record Command(string Op, string? Data = null, JsonElement? Id = null, long? IfRevision = null);
    private bool closed;
    private Task? pump;
    private long revision;
    private string? lastFocus;
    internal bool Connected { get; private set; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    private static bool IsCompanion(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id)) return false;
        using var peer = Process.GetProcessById((int)id);
        using var here = Process.GetCurrentProcess();
        string companion = Path.Combine(AppContext.BaseDirectory, "link", "t80-link.exe");
        return peer.SessionId == here.SessionId && !peer.HasExited &&
            string.Equals(peer.MainModule?.FileName, companion, StringComparison.OrdinalIgnoreCase);
    }

    internal async Task Run()
    {
        using var pipe = new NamedPipeClientStream(".", $"gsi-t80-link-v1-{Environment.ProcessId}",
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            TokenImpersonationLevel.Identification);
        var token = stop.Token;
        try
        {
            // The companion creates the pipe before signaling. A stale signal
            // must not keep this window busy waiting for a missing server.
            await pipe.ConnectAsync(1000, token);
            if (closed || !IsCompanion(pipe)) return;
            Connected = true;
            lastFocus = focus();
            Send(new { type = "hello", version = 1, pid = Environment.ProcessId });
            Snapshot();
            changed();
            var write = pump = Task.Run(() => Pump(pipe, token));
            var read = Read(pipe, token);
            try
            {
                await Task.WhenAny(read, write);
                if (read.IsCompletedSuccessfully && read.Result)
                {
                    Connected = false;
                    messages.Writer.TryComplete();
                    await write.WaitAsync(TimeSpan.FromSeconds(2), token);
                }
            }
            finally
            {
                Dispose();
                await Task.WhenAll(read, write);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException
            or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or WaitHandleCannotBeOpenedException or JsonException)
        { /* A rejected, cancelled or broken connection ends only this attachment. */ }
        finally { Dispose(); stop.Dispose(); }
    }

    private async Task Pump(Stream wire, CancellationToken token)
    {
        await foreach (var item in messages.Reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(item);
            await wire.WriteAsync(bytes, token).ConfigureAwait(false);
            await wire.WriteAsync("\n"u8.ToArray(), token).ConfigureAwait(false);
        }
    }

    private void Send(object record)
    {
        if (Connected && !messages.Writer.TryWrite(record)) Dispose();
    }

    internal void Output(string data)
    {
        if (!Connected) return;
        Send(new { type = "out", revision = ++revision, data });
    }

    // Let final output and exit status reach a responsive reader without
    // making window shutdown depend on the operator draining the pipe.
    internal async Task Finish(int code)
    {
        if (!Connected || pump == null) return;
        Send(new { type = "exit", revision = ++revision, code });
        Connected = false;
        messages.Writer.TryComplete();
        try { await pump.WaitAsync(TimeSpan.FromMilliseconds(500)); }
        catch (Exception e) when (e is IOException or OperationCanceledException or TimeoutException
            or ObjectDisposedException) { }
    }

    internal void LocalInput()
    {
        // Never mirror keystrokes or clipboard contents to the operator.
        if (Connected) Send(new { type = "local", revision = ++revision });
    }

    internal void FocusChanged()
    {
        if (!Connected || lastFocus == focus()) return;
        lastFocus = focus();
        Send(new { type = "focus", revision = ++revision, focus = lastFocus });
    }

    internal void Resized()
    {
        if (!Connected) return;
        revision++;
        Snapshot();
    }

    private void Snapshot(JsonElement? id = null)
    {
        string[] lines = new string[screen.Rows];
        var text = new StringBuilder(screen.Columns);
        for (int i = 0; i < lines.Length; i++)
        {
            text.Clear();
            foreach (var cell in screen.GetLine(screen.TopLine + i))
                if (!cell.Continuation) text.Append(cell.Text.Length == 0 ? " " : cell.Text);
            lines[i] = text.ToString().TrimEnd(' ');
        }
        Send(new
        {
            type = "screen", id, revision, columns = screen.Columns, rows = screen.Rows, top = screen.TopLine,
            cursorX = screen.CursorX, cursorY = screen.CursorY, visible = screen.CursorVisible,
            alternate = screen.AlternateScreen, applicationCursor = screen.ApplicationCursorKeys,
            bracketedPaste = screen.BracketedPaste, focus = focus(), reading = reading(), lines
        });
    }

    private async Task<bool> Read(Stream wire, CancellationToken token)
    {
        using var reader = new StreamReader(wire, Utf8, false, 4096, leaveOpen: true);
        // The companion caps the size of every operator request before forwarding it.
        while (await reader.ReadLineAsync(token) is { } line)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (!Connected) return false;
            Command? cmd;
            try { cmd = JsonSerializer.Deserialize<Command>(line, Options); }
            catch (JsonException) { Reject(null, "invalid-request"); continue; }
            if (cmd == null || cmd.Id is JsonElement { ValueKind: not (JsonValueKind.String or JsonValueKind.Number) })
            {
                Reject(null, "invalid-request");
                continue;
            }
            if (cmd.Op == "detach")
            {
                Send(new { type = "bye", id = cmd.Id, revision });
                return true;
            }
            if (cmd.Op == "screen") { Snapshot(cmd.Id); continue; }
            if (cmd.IfRevision.HasValue && cmd.IfRevision.Value != revision)
            {
                Reject(cmd.Id, "stale");
                continue;
            }
            if (focus() != "shell") { Reject(cmd.Id, "shell-not-focused"); continue; }
            string? data = Encode(cmd.Op, cmd.Data, screen);
            if (string.IsNullOrEmpty(data)) { Reject(cmd.Id, "invalid-input"); continue; }
            await shell.Submit(data, token);
            token.ThrowIfCancellationRequested();
            Send(new { type = "ack", id = cmd.Id, revision = ++revision });
        }
        return false;
    }

    private void Reject(JsonElement? id, string error) => Send(new { type = "error", id, revision, error });

    internal static string? Encode(string op, string? data, TerminalScreen state)
    {
        if (data == null) return null;
        switch (op)
        {
            case "write": return data;
            case "line": return data.Any(char.IsControl) ? null : data + "\r";
            case "paste": return KeyEncoder.Paste(data, state.BracketedPaste);
            case "key":
                if (data.Equals("Space", StringComparison.OrdinalIgnoreCase)) return " ";
                if (data.Equals("Esc", StringComparison.OrdinalIgnoreCase)) data = "Escape";
                if (data.Equals("Backspace", StringComparison.OrdinalIgnoreCase)) data = "Back";
                Keys mod = Keys.None;
                if (data.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase))
                {
                    mod = Keys.Control;
                    data = data[5..];
                }
                if (!data.All(char.IsAsciiLetterOrDigit) || !char.IsAsciiLetter(data.FirstOrDefault()) ||
                    !Enum.TryParse<Keys>(data, true, out var key)) return null;
                return KeyEncoder.Encode(mod | key, state.ApplicationCursorKeys);
            default: return null;
        }
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Connected = false;
        messages.Writer.TryComplete();
        stop.Cancel();
        changed();
    }
}
