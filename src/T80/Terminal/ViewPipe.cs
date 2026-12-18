using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using T80.Screen;

namespace T80.Terminal;

internal sealed record ListingEntry(string Path, string Label, bool Directory);
internal sealed record ViewRequest(string[] Paths, bool Inspect, ListingEntry[]? Entries = null,
    string? Address = null, bool Edit = false, bool Scratch = false);

// File access is never triggered by escape sequences in untrusted terminal
// output. Only a client of this session's local, current-user pipe can ask.
internal sealed class ViewPipe : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly NamedPipeServerStream server;
    private readonly Action<ViewRequest> display;
    private sealed record Pending(string Marker, ViewRequest Request, TaskCompletionSource Acknowledged);
    private Pending? pending;
    private volatile bool reading;
    private sealed record Navigation(string Path, long Until);
    private Navigation? navigation;
    internal bool Reading => reading;
    internal bool Navigate(string path)
    {
        if (!reading) return false;
        Volatile.Write(ref navigation, new Navigation(path, Environment.TickCount64 + 1500));
        return true;
    }

    // R/B delimit live PSReadLine input. D fetches the path for a click. A
    // path is always data and is never embedded in a shell command string.
    private async Task HandlePrompt(byte kind, CancellationToken token)
    {
        var click = Interlocked.Exchange(ref navigation, null);
        string path = "";
        if (kind == 'R') reading = true;
        else if (kind == 'B') reading = false;
        else if (reading && click != null && Environment.TickCount64 < click.Until) path = click.Path;
        byte[] response = new byte[4 + Encoding.UTF8.GetByteCount(path)];
        BinaryPrimitives.WriteInt32LittleEndian(response, response.Length - 4);
        Encoding.UTF8.GetBytes(path, response.AsSpan(4));
        await server.WriteAsync(response, token).ConfigureAwait(false);
    }
    public string Name { get; } = $"gsi-t80-{Guid.NewGuid():N}";

    internal ViewPipe(Action<ViewRequest> display)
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
            display(item.Request);
            item.Acknowledged.TrySetResult();
        }
        catch (Exception ex) { item.Acknowledged.TrySetException(ex); }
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
                var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref pending, new Pending(marker, request, acknowledged));
                await server.WriteAsync(Encoding.ASCII.GetBytes(marker), timeout.Token).ConfigureAwait(false);
                await acknowledged.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                await server.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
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
        bool addressed = kind is 80 or 81;
        bool edit = kind is 69 or 78; // E = edit file, N = new buffer in directory
        if ((!listing && !addressed && !edit && kind > 1) || count < 1 || count > (listing ? 128 : 32) ||
            ((addressed || edit) && count != 1))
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
        if (addressed && !Path.GetExtension(paths[0]).Equals(".gsi", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        return new ViewRequest(paths, kind is 1 or 81, entries, addressed ? await ReadText() : null, edit, kind == 'N');
    }

    public void Dispose()
    {
        stop.Cancel();
        server.Dispose();
    }
}
