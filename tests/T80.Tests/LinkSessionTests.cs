using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Xunit;

namespace T80.Tests;

// Named pipes and status events belong to the testhost PID. Keep other
// hidden terminal windows out of the process for the duration of these tests.
[CollectionDefinition(nameof(LinkIsolation), DisableParallelization = true)]
public sealed class LinkIsolation { }

[Collection(nameof(LinkIsolation))]
public sealed class LinkSessionTests
{
    private static bool? Status()
    {
        if (!EventWaitHandle.TryOpenExisting($@"Local\gsi-t80-link-status-v1-{Environment.ProcessId}", out var status))
            return null;
        using (status) return status.WaitOne(0);
    }

    [Fact]
    public Task AttachingAndRevokingLeaveTheExistingShellIntact() => OnSta(Exercise);

    [Fact]
    public Task LinkLeavesTheWindowMarginBlank() => OnSta(async token =>
    {
        using var window = CreateWindow();
        window.FormBorderStyle = FormBorderStyle.None; // Bitmap coordinates match the client area.
        window.StartSession();
        void CheckMargin()
        {
            using var frame = new Bitmap(window.Width, window.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            window.DrawToBitmap(frame, window.ClientRectangle);
            var area = window.Display.Area;
            for (int y = 0; y < area.Top; y++)
                for (int x = 0; x < area.Left; x++)
                    Assert.Equal(Color.Black.ToArgb(), frame.GetPixel(x, y).ToArgb());
        }

        Assert.False(Status());
        CheckMargin();
        using var peer = new Peer(token);
        await peer.Attach();
        Assert.True(Status());
        CheckMargin();
        window.Desk.Toggle();
        CheckMargin();
        window.ToggleLink();
        await peer.Exit();
    });

    [Theory]
    [InlineData("-Link")]
    [InlineData("-NoLink")]
    public Task ExplicitLaunchFlagsControlInitialAvailability(string option) => OnSta(async token =>
    {
        using var window = CreateWindow(option);
        window.StartSession();
        using var peer = new Peer(token);
        if (option == "-NoLink")
            await EnableWaitingPeer(window, peer, token);
        else
            await peer.Attach();
        Assert.True(window.Linked);
        Assert.True(Status());
        await peer.Send(new { op = "detach" });
        await peer.Receive("bye");
        Assert.Equal(0, await peer.Exit());
    });

    private static async Task OnSta(Func<CancellationToken, Task> exercise)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var ui = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(ui);
            ui.Post(async _ =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                try { await exercise(timeout.Token); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { Application.ExitThread(); }
            }, null);
            Application.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static TerminalWindow CreateWindow(params string[] options)
    {
        // Read data directly from the console. Nothing enters a shell history.
        // Include both PID and a counter so an echo or restarted shell cannot pass.
        const string script = """
            [Console]::WriteLine("SHELL-$PID-READY")
            $n = 0
            while ($null -ne ($s = [Console]::ReadLine())) {
                $n++
                [Console]::WriteLine("SHELL-$PID-$n-$($s.ToUpperInvariant())")
                if ($n -eq 1) {
                    for ($i = 0; $i -lt 6; $i++) {
                        [Console]::Write('.')
                        [Threading.Thread]::Sleep(60)
                    }
                    [Console]::WriteLine('STREAM-END')
                }
            }
            """;
        string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return new TerminalWindow([.. options, "--", shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded]);
    }

    private static async Task<JsonElement> EnableWaitingPeer(TerminalWindow window, Peer peer, CancellationToken token)
    {
        await peer.WaitUntilListening();
        var attachment = peer.Attach();
        await Task.WhenAny(attachment, Task.Delay(250, token));
        Assert.False(attachment.IsCompleted);
        Assert.False(window.Linked);
        Assert.Null(Status());
        window.ToggleLink();
        return await attachment;
    }

    private static async Task Exercise(CancellationToken token)
    {
        using var window = CreateWindow();
        window.StartSession();
        var screen = window.Display.Screen;
        string? Ready() => Enumerable.Range(0, screen.Rows)
            .Select(i => string.Concat(screen.GetLine(screen.TopLine + i).Select(c => c.Text)).TrimEnd())
            .FirstOrDefault(s => s.StartsWith("SHELL-") && s.EndsWith("-READY"));
        while (Ready() == null) await Task.Delay(20, token);
        string ready = Ready()!;
        string prefix = ready[..^"READY".Length];
        Assert.False(window.Linked);
        Assert.False(Status());

        void CheckScreen(JsonElement frame, string expected)
        {
            Assert.Equal("shell", frame.GetProperty("focus").GetString());
            Assert.Equal(screen.Columns, frame.GetProperty("columns").GetInt32());
            Assert.Equal(screen.Rows, frame.GetProperty("rows").GetInt32());
            Assert.Equal(screen.CursorX, frame.GetProperty("cursorX").GetInt32());
            Assert.Equal(screen.CursorY, frame.GetProperty("cursorY").GetInt32());
            Assert.Contains(frame.GetProperty("lines").EnumerateArray(), line => line.GetString()!.Contains(expected));
        }

        // A process that guesses the pipe name must get neither a greeting
        // nor the shell contents, even if it is running under this account.
        using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset,
            $@"Local\gsi-t80-link-wake-v1-{Environment.ProcessId}"))
        using (var impostor = new NamedPipeServerStream($"gsi-t80-link-v1-{Environment.ProcessId}",
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            var connected = impostor.WaitForConnectionAsync(token);
            wake.Set();
            await connected;
            Assert.Equal(0, await impostor.ReadAsync(new byte[1], token));
            Assert.False(window.Linked);
        }

        using (var first = new Peer(token))
        {
            await first.WaitUntilListening();
            var initial = await first.Attach();
            Assert.True(window.Linked);
            Assert.True(Status());
            CheckScreen(initial, ready);
            long revision = initial.GetProperty("revision").GetInt64();
            await first.Send(new { op = "line", id = "a", data = "alpha" });
            await first.Receive("ack", "a");
            await first.ExpectOutput(prefix + "1-ALPHA");
            Assert.True(first.OutputRevision > revision);

            // Keep stdin open while the child is producing output. The rejected
            // line must never reach the shell or consume the next counter value.
            await first.Send(new { op = "line", id = "old", data = "stale", ifRevision = revision });
            var stale = await first.Receive("error", "old");
            Assert.Equal("stale", stale.GetProperty("error").GetString());
            await first.Send(new { op = "write", id = "b", data = "beta" });
            await first.Receive("ack", "b");
            await first.Send(new { op = "key", id = "enter", data = "Enter" });
            await first.Receive("ack", "enter");
            await first.ExpectOutput("STREAM-END");
            await first.ExpectOutput(prefix + "2-BETA");
            await first.Send(new { op = "screen", id = "check" });
            var current = await first.Receive("screen", "check");
            CheckScreen(current, prefix + "2-BETA");

            int oldWidth = screen.Columns;
            window.ClientSize += new Size(128, 64);
            Assert.True(screen.Columns > oldWidth);
            var resized = await first.Receive("screen");
            Assert.True(resized.GetProperty("revision").GetInt64() > current.GetProperty("revision").GetInt64());
            CheckScreen(resized, prefix + "2-BETA");
            await first.Send(new { op = "detach" });
            await first.Receive("bye");
            Assert.Equal(0, await first.Exit());
        }
        while (window.Linked || Status() != false) await Task.Delay(20, token);

        // A normal detach leaves the same terminal available without a gesture.
        using var second = new Peer(token);
        CheckScreen(await second.Attach(), prefix + "2-BETA");
        Assert.True(window.Linked);

        window.Desk.Toggle();
        var editor = await second.Receive("focus");
        Assert.Equal("lisp", editor.GetProperty("focus").GetString());
        await second.Send(new { op = "line", id = "blocked", data = "wrong focus" });
        var blocked = await second.Receive("error", "blocked");
        Assert.Equal("shell-not-focused", blocked.GetProperty("error").GetString());
        Assert.Empty(window.Desk.Editor.Buffer.Text);
        window.Desk.Toggle();
        var restored = await second.Receive("focus");
        Assert.Equal("shell", restored.GetProperty("focus").GetString());
        window.Editor.Open();
        Assert.Equal("vi", (await second.Receive("focus")).GetProperty("focus").GetString());
        await second.Send(new { op = "line", id = "vi", data = "wrong focus" });
        Assert.Equal("shell-not-focused", (await second.Receive("error", "vi")).GetProperty("error").GetString());
        window.Editor.Type(':');
        window.Editor.Type('q');
        window.Editor.Key(Keys.Enter);
        Assert.Equal("shell", (await second.Receive("focus")).GetProperty("focus").GetString());
        await second.Send(new { op = "line", id = "c", data = "gamma" });
        await second.Receive("ack", "c");
        await second.ExpectOutput(prefix + "3-GAMMA");
        await second.Abort();
        while (window.Linked || Status() != false) await Task.Delay(20, token);

        // A lost client also frees the link. A local revocation disables it.
        using (var third = new Peer(token))
        {
            CheckScreen(await third.Attach(), prefix + "3-GAMMA");
            Assert.True(window.Linked);
            window.ToggleLink();
            await third.Exit();
        }
        Assert.False(window.Linked);
        Assert.Null(Status());
        using var waiting = new Peer(token);
        CheckScreen(await EnableWaitingPeer(window, waiting, token), prefix + "3-GAMMA");
        Assert.True(window.Linked);
        await waiting.Send(new { op = "line", id = "d", data = "delta" });
        await waiting.Receive("ack", "d");
        await waiting.ExpectOutput(prefix + "4-DELTA");
        await waiting.Send(new { op = "detach" });
        await waiting.Receive("bye");
        Assert.Equal(0, await waiting.Exit());
        Assert.Equal(ready, Ready());
    }

    private sealed class Peer : IDisposable
    {
        private readonly Process process;
        private readonly Task<string?> listening;
        private readonly CancellationToken token;
        private readonly StringBuilder output = new();
        public long OutputRevision { get; private set; }

        public Peer(CancellationToken token)
        {
            this.token = token;
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "link", "t80-link.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            process = Process.Start(start)!;
            listening = process.StandardError.ReadLineAsync(token).AsTask().WaitAsync(token);
        }

        public async Task WaitUntilListening() => Assert.StartsWith("Waiting for terminal ", await listening);

        public async Task<JsonElement> Attach()
        {
            var hello = await Receive("hello");
            Assert.Equal(Environment.ProcessId, hello.GetProperty("pid").GetInt32());
            return await Receive("screen");
        }

        public Task Send(object request) =>
            process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);

        public async Task<JsonElement> Receive(string type, string? id = null)
        {
            while (true)
            {
                string? line = await process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(token);
                if (line == null) throw new IOException($"Link closed waiting for {type} {id}. {await listening} " +
                    await process.StandardError.ReadToEndAsync(token).WaitAsync(token));
                var message = JsonSerializer.Deserialize<JsonElement>(line);
                string? kind = message.GetProperty("type").GetString();
                if (kind == "out")
                {
                    output.Append(message.GetProperty("data").GetString());
                    OutputRevision = message.GetProperty("revision").GetInt64();
                    if (type != "out") continue;
                }
                Assert.Equal(type, kind);
                if (id != null) Assert.Equal(id, message.GetProperty("id").GetString());
                return message;
            }
        }

        public async Task ExpectOutput(string marker)
        {
            while (!output.ToString().Contains(marker)) await Receive("out");
        }

        public async Task<int> Exit()
        {
            await process.WaitForExitAsync(token);
            return process.ExitCode;
        }

        public async Task Abort()
        {
            process.Kill();
            await process.WaitForExitAsync(token);
        }

        public void Dispose()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            finally { process.Dispose(); }
        }
    }
}
