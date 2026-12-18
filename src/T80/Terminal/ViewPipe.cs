using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using T80.Screen;

namespace T80.Terminal;

internal sealed record ListingEntry(string Path, string Label, bool Directory);
internal sealed record ViewRequest(string[] Paths, bool Inspect, ListingEntry[]? Entries = null,
    bool Edit = false, bool Scratch = false, bool RunLisp = false);

// File access is never triggered by escape sequences in untrusted terminal
// output. Only a client of this session's local, current-user pipe can ask.
internal sealed class ViewPipe : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly NamedPipeServerStream server;
    private readonly Func<ViewRequest, Task<bool>> display;
    private sealed record Pending(string Marker, ViewRequest Request, TaskCompletionSource<Task<bool>> Started);
    private Pending? pending;
    private volatile bool reading;
    private sealed record Navigation(ListingEntry Entry, long Until);
    private Navigation? navigation;
    internal bool Reading => reading;
    internal bool Navigate(ListingEntry entry)
    {
        if (!reading || entry.Path.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return false;
        Volatile.Write(ref navigation, new Navigation(entry, Environment.TickCount64 + 1500));
        return true;
    }

    // R/B delimit live PSReadLine input. D consumes at most one click and
    // returns its listing type and original path, independent of the label.
    private async Task HandlePrompt(byte kind, CancellationToken token)
    {
        var click = Interlocked.Exchange(ref navigation, null);
        string selection = "";
        if (kind == 'R') reading = true;
        else if (kind == 'B') reading = false;
        else if (reading && click != null && Environment.TickCount64 < click.Until)
            selection = (click.Entry.Directory ? "D" : "F") + click.Entry.Path;
        byte[] response = new byte[4 + Encoding.UTF8.GetByteCount(selection)];
        BinaryPrimitives.WriteInt32LittleEndian(response, response.Length - 4);
        Encoding.UTF8.GetBytes(selection, response.AsSpan(4));
        await server.WriteAsync(response, token).ConfigureAwait(false);
    }
    public string Name { get; } = $"gsi-t80-{Guid.NewGuid():N}";

    internal ViewPipe(Action<ViewRequest> display) : this(request =>
    {
        display(request);
        return Task.FromResult(true);
    }) { }

    internal ViewPipe(Func<ViewRequest, Task<bool>> display)
    {
        this.display = display;
        server = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        _ = Listen();
    }

    // ConPTY can forward an OSC *before* repainting the preceding line.
    // Match a transient cell marker in the actual screen instead. PowerShell
    // holds the cursor here until acknowledged, then erases the same cells.
    // The marker is only a rendezvous. All file paths come from the pipe.
    internal void AfterOutput(TerminalScreen screen)
    {
        var item = Volatile.Read(ref pending);
        if (item == null || screen.CursorX != item.Marker.Length) return;
        var line = screen.GetLine(screen.TopLine + screen.CursorY);
        for (int i = 0; i < item.Marker.Length; i++)
            if (line[i].Text.Length != 1 || line[i].Text[0] != item.Marker[i]) return;
        if (Interlocked.CompareExchange(ref pending, null, item) != item) return;
        try
        {
            screen.Feed("\r\u001b[K");
            if (screen.AlternateScreen) throw new InvalidDataException("A viewer needs the main screen.");
            item.Started.TrySetResult(display(item.Request));
        }
        catch (Exception ex) { item.Started.TrySetException(ex); }
    }

    private async Task Listen()
    {
        while (!stop.IsCancellationRequested)
        {
            bool connected = false;
            try
            {
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                connected = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var kind = new byte[1];
                await server.ReadExactlyAsync(kind, timeout.Token).ConfigureAwait(false);
                if (kind[0] is 82 or 66 or 68)
                {
                    await HandlePrompt(kind[0], timeout.Token).ConfigureAwait(false);
                    await server.ReadAsync(kind, timeout.Token).ConfigureAwait(false);
                    continue;
                }
                var request = await ReadBody(server, kind[0], timeout.Token).ConfigureAwait(false);
                // Fit even the minimum supported window at maximum font scale.
                var marker = Guid.NewGuid().ToString("N")[..6];
                var started = new TaskCompletionSource<Task<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref pending, new Pending(marker, request, started));
                await server.WriteAsync(Encoding.ASCII.GetBytes(marker), timeout.Token).ConfigureAwait(false);
                var completion = await started.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                // Hold the shell at the insertion row while Lisp evaluates.
                // The connection deadline must not become a program time limit.
                timeout.CancelAfter(Timeout.Infinite);
                bool accepted = await completion.WaitAsync(stop.Token).ConfigureAwait(false);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, timeout.Token).ConfigureAwait(false);
                // The client closes its end after reading the acknowledgement.
                await server.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false);
            }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException
                or ArgumentException) { /* Discard an incomplete or malformed request. */ }
            finally
            {
                Interlocked.Exchange(ref pending, null);
                if (connected && !stop.IsCancellationRequested)
                {
                    try { server.Disconnect(); }
                    catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
                }
            }
        }
    }

    internal static async Task<ViewRequest> ReadRequest(Stream source, CancellationToken token)
    {
        var kind = new byte[1];
        await source.ReadExactlyAsync(kind, token);
        return await ReadBody(source, kind[0], token);
    }

    private static async Task<ViewRequest> ReadBody(Stream source, byte kind, CancellationToken token)
    {
        bool listing = kind == 'L';
        var length = new byte[4];
        await source.ReadExactlyAsync(length, token);
        int count = BinaryPrimitives.ReadInt32LittleEndian(length);
        bool edit = kind is 69 or 78; // E = edit file, N = new buffer in directory
        bool runLisp = kind == 'F'; // Explicit Lisp file evaluation
        if ((!listing && !edit && !runLisp && kind > 1) || count < 1 || count > (listing ? 128 : 32) ||
            ((edit || runLisp) && count != 1))
            throw new InvalidDataException();
        var paths = new string[count];
        var entries = listing ? new ListingEntry[count] : null;
        var utf8 = new UTF8Encoding(false, true);
        async Task<string> ReadText()
        {
            await source.ReadExactlyAsync(length, token);
            int size = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (size is < 1 or > 131072) throw new InvalidDataException();
            byte[] path = new byte[size];
            await source.ReadExactlyAsync(path, token);
            return utf8.GetString(path);
        }
        for (int i = 0; i < count; i++)
        {
            paths[i] = await ReadText();
            if (!Path.IsPathFullyQualified(paths[i]) || paths[i].Contains('\0'))
                throw new InvalidDataException();
            if (entries != null)
            {
                await source.ReadExactlyAsync(length.AsMemory(0, 1), token);
                bool directory = length[0] == 1;
                entries[i] = new(paths[i], await ReadText(), directory);
            }
        }
        return new ViewRequest(paths, kind == 1, entries, edit, kind == 'N', runLisp);
    }

    public void Dispose()
    {
        stop.Cancel();
        server.Dispose();
    }
}
