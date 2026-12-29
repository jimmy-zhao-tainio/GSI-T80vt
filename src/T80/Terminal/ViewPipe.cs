using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using T80.Lisp;
using T80.Screen;

namespace T80.Terminal;

internal sealed record ListingEntry(string Path, string Label, bool Directory);
internal sealed record ViewRequest(string[] Paths, bool Inspect, ListingEntry[]? Entries = null,
    bool Edit = false, bool Scratch = false, bool RunLisp = false, bool LispPrompt = false,
    InspectionData? Data = null, string? Weather = null, Audio.ListenSource? Listen = null, string? Pulse = null,
    string? Room = null, bool Setup = false, int? ReplaySubs = null, bool Flex = false, bool Mist = false,
    Acoustics.StudioRecipe? Stereo = null, string? SweepFile = null);

// File access is never triggered by escape sequences in untrusted terminal
// output. Only a client of this session's local, current-user pipe can ask.
internal sealed class ViewPipe : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly NamedPipeServerStream server;
    private readonly Func<ViewRequest, Task<bool>> display;
    private sealed record Pending(string Marker, ViewRequest Request, TaskCompletionSource<Task<bool>> Started);
    private Pending? pending;
    // Null while busy, empty while reading from a non-filesystem location.
    private volatile string? promptDirectory;
    private sealed record Navigation(ListingEntry Entry, long Until);
    private Navigation? navigation;
    internal bool Reading => promptDirectory != null;
    internal string? PromptDirectory => promptDirectory is { Length: > 0 } path ? path : null;
    internal bool Navigate(ListingEntry entry)
    {
        if (!Reading || entry.Path.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')) return false;
        Volatile.Write(ref navigation, new Navigation(entry, Environment.TickCount64 + 1500));
        return true;
    }

    // C (with directory) or R starts PSReadLine input, B ends it.
    // D consumes at most one click and returns its type and original path.
    private async Task HandlePrompt(byte kind, CancellationToken token)
    {
        var click = Interlocked.Exchange(ref navigation, null);
        string selection = "";
        if (kind == 'C') promptDirectory = await ReadPath(server, new byte[4], token).ConfigureAwait(false);
        else if (kind == 'R') promptDirectory = "";
        else if (kind == 'B') promptDirectory = null;
        else if (Reading && click != null && Environment.TickCount64 < click.Until)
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
                if ((char)kind[0] is 'C' or 'R' or 'B' or 'D')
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

    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static async Task<string> ReadText(Stream source, byte[] length, CancellationToken token)
    {
        await source.ReadExactlyAsync(length, token);
        int size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is < 1 or > 131072) throw new InvalidDataException();
        byte[] bytes = new byte[size];
        await source.ReadExactlyAsync(bytes, token);
        return Utf8.GetString(bytes);
    }

    private static async Task<string> ReadPath(Stream source, byte[] length, CancellationToken token)
    {
        string path = await ReadText(source, length, token);
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) throw new InvalidDataException();
        return path;
    }

    // One bounded binary snapshot. Rows use the column count known at the
    // moment PowerShell saw them. The final schema follows all the rows.
    private static InspectionData DecodeSnapshot(byte[] bytes)
    {
        using var buffer = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(buffer, Utf8);
        string Field()
        {
            int length = reader.Read7BitEncodedInt();
            int start = (int)buffer.Position;
            if ((uint)length > bytes.Length - start) throw new InvalidDataException();
            buffer.Position += length;
            return Utf8.GetString(bytes, start, length);
        }

        try
        {
            int height = reader.ReadInt32(), width = reader.ReadInt32();
            if (height is < 1 or > 100_000 || width is < 1 or > 128 || height * width > 2_000_000)
                throw new InvalidDataException();
            var rows = new string?[height][];
            int known = 0;
            for (int i = 0; i < height; i++)
            {
                int count = reader.ReadByte();
                if (count < known || count > width) throw new InvalidDataException();
                known = count;
                var row = rows[i] = new string?[width];
                for (int j = 0; j < count; j++)
                {
                    string value = Field();
                    if (value.Length == 0) continue;
                    if (value[0] != 's' && value is not ("btrue" or "bfalse") &&
                        !(value[0] == 'n' && decimal.TryParse(value.AsSpan(1), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out _)))
                        throw new InvalidDataException();
                    row[j] = value;
                }
            }
            if (known != width) throw new InvalidDataException();
            var names = new string[width];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < width; i++)
            {
                string name = names[i] = Field();
                if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || !seen.Add(name))
                    throw new InvalidDataException();
            }
            if (buffer.Position != bytes.Length) throw new InvalidDataException();
            return new InspectionData(names, rows);
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException or DecoderFallbackException)
        {
            throw new InvalidDataException("Malformed inspection data.", ex);
        }
    }

    private static async Task<ViewRequest> ReadBody(Stream source, byte kind, CancellationToken token)
    {
        bool listing = kind == 'L';
        var length = new byte[4];
        await source.ReadExactlyAsync(length, token);
        int count = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (kind is (byte)'U' or (byte)'O' or (byte)'J' or (byte)'K')
        {
            if (count != 1) throw new InvalidDataException();
            string path = await ReadText(source, length, token);
            if (kind == 'O' && (path == "simulate" || path.StartsWith("simulate:", StringComparison.Ordinal)))
            {
                int? subs = null;
                if (path != "simulate")
                {
                    if (path.Length != 10 || path[^1] is < '1' or > '6')
                        throw new InvalidDataException("Expected 1..6 subwoofers.");
                    subs = path[^1] - '0';
                }
                return new ViewRequest([Path.Combine(AppContext.BaseDirectory, "samples", "room-replay.lisp")],
                    Inspect: false, RunLisp: true, ReplaySubs: subs);
            }
            if ((path != "demo" || kind == 'J' || kind == 'K') && (!Path.IsPathFullyQualified(path) || path.Contains('"') || path.Any(char.IsControl)))
                throw new InvalidDataException("Expected a literal measurement path.");
            if (kind != 'U') return new ViewRequest([], Inspect: false, Room: path, Setup: kind == 'J' || kind == 'K', Flex: kind == 'K');
            return new ViewRequest([], Inspect: false, Pulse: path);
        }
        if (kind == 'M')
        {
            if (count == 2)
            {
                if (await ReadText(source,length,token) != "scene") throw new InvalidDataException();
                string file = await ReadText(source,length,token);
                // Only explicit .lisp paths come from the shell's working directory.
                if (!Path.IsPathFullyQualified(file))
                {
                    if (!char.IsAsciiLetterOrDigit(file[0]) ||
                        file.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                        throw new InvalidDataException("Expected a MIST scene name");
                    file = Path.Combine(AppContext.BaseDirectory, "samples", $"mist-{file.ToLowerInvariant()}.lisp");
                }
                if (!file.EndsWith(".lisp",StringComparison.OrdinalIgnoreCase) || file.Contains('"') ||
                    file.Any(char.IsControl)) throw new InvalidDataException("Expected a Lisp scene file");
                return new ViewRequest([file], Inspect:false, Mist:true);
            }
            if (count == 3)
            {
                string file = await ReadPath(source,length,token);
                if (!file.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) || file.Contains('"') ||
                    file.Any(char.IsControl) ||
                    !int.TryParse(await ReadText(source,length,token),out int start) || start is < 0 or >= 16777216 ||
                    !int.TryParse(await ReadText(source,length,token),out int gain) || gain is < 1 or > 1000000)
                    throw new InvalidDataException("Expected a WAV, start frame and gain");
                return new ViewRequest([], Inspect:false, Mist:true, Stereo:new(file,start,gain));
            }
            throw new InvalidDataException();
        }
        if (kind == 'A')
        {
            if (count == 2)
            {
                if (await ReadText(source,length,token) != "sweep-file") throw new InvalidDataException();
                string file = await ReadPath(source,length,token);
                if (!file.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) || file.Contains('"') ||
                    file.Any(char.IsControl)) throw new InvalidDataException("Expected a sweep WAV file");
                return new ViewRequest([], Inspect:false, SweepFile:file);
            }
            if (count != 1) throw new InvalidDataException();
            string sourceName = await ReadText(source, length, token);
            return new ViewRequest([], Inspect: false, Listen: sourceName switch
            {
                "playback" => Audio.ListenSource.Playback,
                "demo" => Audio.ListenSource.Demo,
                "mic" => Audio.ListenSource.Mic,
                "sweep" => Audio.ListenSource.Sweep,
                _ => throw new InvalidDataException()
            });
        }
        if (kind == 'W')
        {
            // Zero locations asks the window to resume the last station.
            if (count == 0) return new ViewRequest([], Inspect: false, Weather: "");
            if (count != 1) throw new InvalidDataException();
            var place = await ReadText(source, length, token);
            if (string.IsNullOrWhiteSpace(place) || place.Length > 160 || place.Any(char.IsControl))
                throw new InvalidDataException("Invalid location.");
            return new ViewRequest([], Inspect: false, Weather: place);
        }
        if (kind == 'I')
        {
            if (count is < 1 or > 32 * 1024 * 1024) throw new InvalidDataException();
            var payload = new byte[count];
            await source.ReadExactlyAsync(payload, token);
            return new ViewRequest([], Inspect: true, Data: DecodeSnapshot(payload));
        }
        bool edit = kind is 69 or 78; // E = edit file, N = new buffer in directory
        bool runLisp = kind == 'F'; // Explicit Lisp file evaluation
        bool lispPrompt = kind == 'P'; // Interactive prompt in directory
        bool single = edit || runLisp || lispPrompt;
        if ((!listing && !single && kind > 1) || count < 1 || count > (listing ? 128 : 32) ||
            (single && count != 1))
            throw new InvalidDataException();
        var paths = new string[count];
        var entries = listing ? new ListingEntry[count] : null;
        for (int i = 0; i < count; i++)
        {
            paths[i] = await ReadPath(source, length, token);
            if (entries != null)
            {
                await source.ReadExactlyAsync(length.AsMemory(0, 1), token);
                bool directory = length[0] == 1;
                entries[i] = new(paths[i], await ReadText(source, length, token), directory);
            }
        }
        return new ViewRequest(paths, kind == 1, entries, edit, kind == 'N', runLisp, lispPrompt);
    }

    public void Dispose()
    {
        stop.Cancel();
        server.Dispose();
    }
}
