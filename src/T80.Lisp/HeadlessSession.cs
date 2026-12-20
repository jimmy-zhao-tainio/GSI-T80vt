using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace T80.Lisp;

// A client lives for one shell command. Only the local, same-account host
// keeps DotCL loaded. No files are created for the session or its data.
internal static class HeadlessSession
{
    private sealed record Call(string Directory, string[] Arguments);
    private sealed record Frame(string? Text = null, int? Exit = null);
    private static readonly UTF8Encoding Utf8 = new(false);
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private static string Endpoint(string name)
    {
        if (name.Length is < 1 or > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("Session names take 1 to 64 ASCII letters, digits, hyphens or underscores.");
        // Separate installations may have different Lisp images and protocols.
        string key = $"{Environment.UserName}\n{AppContext.BaseDirectory}\n{name}";
        return "gsi-t80-lisp-v1-" + Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(key)).AsSpan(0, 16));
    }

    private static bool Close(string[] args) => args is ["--close" or "--reset"];

    internal static int Send(string name, string[] args)
    {
        try
        {
            if (!Close(args) && args is not ["--eval" or "--run" or "--observe", _, ..])
                throw new ArgumentException("Expected --eval FORM, --run FILE, --observe FILE, --reset or --close.");
            if (args is ["--eval", "-", ..])
            {
                string form = Console.In.ReadToEnd();
                args[1] = form.StartsWith('\uFEFF') ? form[1..] : form;
            }
            string endpoint = Endpoint(name);
            // Serialize startup and requests. Never replay a possibly mutating
            // operation on another host if the connection breaks mid-call.
            using var gate = new Mutex(false, endpoint);
            try
            {
                if (!gate.WaitOne(TimeSpan.FromSeconds(60))) throw new TimeoutException("Lisp session busy.");
            }
            catch (AbandonedMutexException) { }
            try { return Exchange(endpoint, name, args); }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message.ReplaceLineEndings(" "));
            return 2;
        }
    }

    // Process.Start redirects the child's standard handles but on Windows
    // also inherits other inheritable handles. A duplicate of the invoking
    // shell's pipe would keep ReadToEnd blocked until the session exited.
    private static void DetachStreams()
    {
        [DllImport("kernel32.dll")]
        static extern nint GetStdHandle(int id);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
        if (!OperatingSystem.IsWindows()) return;
        for (int id = -10; id >= -12; id--)
        {
            nint handle = GetStdHandle(id);
            if (handle != 0 && handle != -1 && !SetHandleInformation(handle, 1, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static int Exchange(string endpoint, string name, string[] args)
    {
        using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, Options,
            TokenImpersonationLevel.Identification);
        try { pipe.Connect(100); }
        catch (TimeoutException)
        {
            if (Close(args)) return 0;
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--session-host");
            start.ArgumentList.Add(name);
            DetachStreams();
            using var host = Process.Start(start) ?? throw new IOException("Unable to start Lisp session.");
            pipe.Connect(10000);
        }

        using var reader = new StreamReader(pipe, Utf8, leaveOpen: true);
        // Write the two client messages directly. A StreamWriter disposed after
        // the disconnect can flush a broken pipe and replace a completed result.
        var request = new Call(Environment.CurrentDirectory, args);
        pipe.Write(Utf8.GetBytes(JsonSerializer.Serialize(request) + "\n"));
        while (reader.ReadLine() is { } line)
        {
            var frame = JsonSerializer.Deserialize<Frame>(line) ?? throw new IOException("Invalid session reply.");
            if (frame.Exit is not int exit)
            {
                Console.WriteLine(frame.Text);
                continue;
            }
            if (frame.Text != null) Console.Error.WriteLine(frame.Text);
            // The server can now disconnect without discarding buffered data.
            pipe.WriteByte((byte)'\n');
            reader.ReadLine();
            return exit;
        }
        throw new EndOfStreamException("Lisp session ended before completing the request.");
    }

    internal static int Serve(string name)
    {
        Console.SetIn(TextReader.Null);
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
        using var pipe = new NamedPipeServerStream(Endpoint(name), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, Options | PipeOptions.FirstPipeInstance);
        using var batch = new Batch();
        var idle = TimeSpan.FromSeconds(15);
        while (true)
        {
            using var wait = new CancellationTokenSource(idle);
            try { pipe.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { return 0; }
            idle = TimeSpan.FromMinutes(15);
            try
            {
                if (Execute(pipe, batch)) return 0;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or TimeoutException)
            { /* Interrupted transport. The next client gets a new connection. */ }
            finally
            {
                Environment.CurrentDirectory = AppContext.BaseDirectory;
                pipe.Disconnect();
            }
        }
    }

    private static bool Execute(NamedPipeServerStream pipe, Batch batch)
    {
        using var reader = new StreamReader(pipe, Utf8, leaveOpen: true);
        using var writer = new StreamWriter(pipe, Utf8, leaveOpen: true) { AutoFlush = true };
        using var receive = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? line = reader.ReadLineAsync(receive.Token).AsTask().GetAwaiter().GetResult();
        if (line == null || JsonSerializer.Deserialize<Call>(line) is not { Arguments: not null } call) return false;
        void Send(Frame frame) => writer.WriteLine(JsonSerializer.Serialize(frame));
        using var cancel = new CancellationTokenSource();
        using var acknowledgement = new CancellationTokenSource();
        // One evaluation thread owns DotCL. EOF before the final acknowledgement
        // means that the operator interrupted or lost the calling process.
        async Task Watch()
        {
            try { if (await reader.ReadLineAsync(acknowledgement.Token).ConfigureAwait(false) != null) return; }
            catch (OperationCanceledException) when (acknowledgement.IsCancellationRequested) { return; }
            catch (IOException) { }
            cancel.Cancel();
            DotCL.ConditionSystem.RequestInterrupt();
        }
        var watch = Watch();
        bool close = Close(call.Arguments);
        try
        {
            try
            {
                if (!close)
                {
                    Environment.CurrentDirectory = call.Directory;
                    batch.Execute(call.Arguments, text => Send(new Frame(text)), cancel.Token);
                }
                Send(new Frame(Exit: 0));
            }
            catch (Exception ex)
            {
                if (!cancel.IsCancellationRequested)
                    Send(new Frame(ex.Message.ReplaceLineEndings(" "), 2));
            }
        }
        finally
        {
            // Cancel and join the read before reusing the pipe. A late EOF
            // from this client must never interrupt the next evaluation.
            acknowledgement.CancelAfter(TimeSpan.FromSeconds(5));
            try { watch.GetAwaiter().GetResult(); }
            finally { DotCL.ConditionSystem.DiscardInterrupt(); }
        }
        return close;
    }
}
