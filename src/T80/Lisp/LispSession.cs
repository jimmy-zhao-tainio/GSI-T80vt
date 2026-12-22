using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace T80.Lisp;

// A reset invalidates all old handles. Never replay a form on reconnect.
// This process boundary contains crashes, not the authority of Lisp code.
internal sealed partial class LispSession : IDisposable
{
    private readonly SemaphoreSlim turns = new(1), writes = new(1);
    private Process? process;
    private ScopeWire scopes = new();
    private bool closed;
    internal int Generation { get; private set; }
    internal ViHistoryData? History { get; set; }
    private ViHistoryData? deliveredHistory;
    internal string[] EditorBindings { get; private set; } = [];
    internal event Action<Reply>? Replied;
    internal event Action? Resetting;
    internal Func<SearchCall, string>? Search { get; set; }

    internal string? Prepare()
    {
        try { process ??= Start(prepare: true); return null; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return ex.Message; }
    }

    private Process Start(bool prepare = false)
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "lisp", "t80-lisp.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true, StandardInputEncoding = utf8,
            RedirectStandardOutput = true, StandardOutputEncoding = utf8,
            RedirectStandardError = true, StandardErrorEncoding = utf8
        };
        info.ArgumentList.Add("--worker");
        if (prepare) info.ArgumentList.Add("--prepare");
        var worker = Process.Start(info) ?? throw new IOException("Unable to start Lisp.");
        worker.BeginErrorReadLine();
        return worker;
    }

    private async Task Write(Process worker, Request request)
    {
        await writes.WaitAsync();
        try { await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)); }
        finally { writes.Release(); }
    }

    internal async Task<Reply> Ask(Request request, int? generation = null, CancellationToken token = default,
        Action<SweepFrame>? monitor = null)
    {
        int image = generation ?? Generation;
        await turns.WaitAsync(token);
        try
        {
            if (closed || image != Generation) return new Reply(Error: "Lisp image was reset.");
            var worker = process ??= Start();
            // The window retains a cold copy for Up/Down. Send changes only
            // when the running Lisp image needs a new snapshot.
            if (History is { } history && history != deliveredHistory)
                request = request with { History = history };
            if (monitor != null && request.Op == "event") request = request with { Monitor = true };
            await Write(worker, request);
            // Interrupt only while this invocation owns the image. Keep
            // reading through its reply to preserve the protocol framing.
            using var interrupt = token.Register(() => _ = Interrupt());
            while (true)
            {
                string? line = await worker.StandardOutput.ReadLineAsync();
                if (image != Generation) return new Reply(Error: "Lisp image was reset.");
                if (line == null) throw new IOException("Lisp worker exited.");
                var reply = JsonSerializer.Deserialize<Reply>(line) ?? throw new IOException("Invalid Lisp response.");
                if (reply.Sweep is { } frame)
                {
                    if (request.Monitor && !token.IsCancellationRequested) monitor?.Invoke(frame);
                    continue;
                }
                if (reply.Query is { } query)
                {
                    var answer = InvokeSearch(query, request, token);
                    await Write(worker, new Request("search-answer", Answer: answer));
                    continue;
                }
                if (request.History != null && reply.Error == null) deliveredHistory = request.History;
                reply = scopes.Decode(reply);
                if (reply.Bindings != null) EditorBindings = reply.Bindings;
                Replied?.Invoke(reply);
                return reply;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
        {
            if (Generation == image) Reset();
            return new Reply(Error: "Lisp image lost. " + ex.Message);
        }
        finally { turns.Release(); }
    }

    private SearchAnswer InvokeSearch(SearchQuery query, Request request, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested) throw new IOException("Search call interrupted.");
            if (query.Call.Op == "inspect-capture")
                return new(query.Id, JsonSerializer.Serialize(Capture(query.Call.Ref)));
            if (request.Editor == null || Search == null) throw new IOException("Search unavailable.");
            var call = query.Call;
            // The active pane can change while Lisp samples the comparison.
            if (call.Recipe is { } recipe && Path.IsPathFullyQualified(request.Directory))
                call = call with { Recipe = recipe with
                {
                    X = Path.GetFullPath(recipe.X, request.Directory),
                    Y = Path.GetFullPath(recipe.Y, request.Directory)
                }};
            return new(query.Id, Search(call));
        }
        // A host error belongs to this form. Return it before reading more
        // output so the waiting image can unwind and keep its definitions.
        catch (Exception ex) { return new(query.Id, Error: ex.Message); }
    }

    internal async Task Interrupt()
    {
        if (process is not { } worker) return;
        try { await Write(worker, new Request("interrupt")); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    internal void Reset()
    {
        Generation++;
        deliveredHistory = null;
        EditorBindings = [];
        scopes = new ScopeWire();
        Resetting?.Invoke();
        if (process is not { } worker) return;
        process = null;
        try { if (!worker.HasExited) worker.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { worker.Dispose(); }
    }

    public void Dispose()
    {
        closed = true;
        Reset();
    }
}
