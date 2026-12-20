using System.Text.Json;
using T80.Correlation;

namespace T80.Lisp;

// A batch or a named session owns one Lisp image and its search references.
// The output stream, observation mode and script arguments belong to a call.
internal sealed class Batch : IDisposable
{
    private readonly SearchBook book = new();
    private Image? image;
    private Action<string>? emit;

    internal static int Run(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        void Interrupt(object? sender, ConsoleCancelEventArgs e)
        {
            cancel.Cancel();
            DotCL.ConditionSystem.RequestInterrupt();
            e.Cancel = true;
        }
        Console.CancelKeyPress += Interrupt;
        try
        {
            using var batch = new Batch();
            batch.Execute(args, Console.WriteLine, cancel.Token);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message.ReplaceLineEndings(" "));
            return 2;
        }
        finally { Console.CancelKeyPress -= Interrupt; }
    }

    private string Search(SearchCall call)
    {
        string json = book.Call(call, Environment.CurrentDirectory);
        if (emit != null && call.Op is "page" or "members" or "inspect")
        {
            using var response = JsonDocument.Parse(json);
            emit(JsonSerializer.Serialize(new
                { instrument = "correlator", operation = call.Op, result = response.RootElement }));
        }
        return json;
    }

    internal void Execute(string[] args, Action<string> write, CancellationToken token)
    {
        if (args is not ["--eval" or "--run" or "--observe", var input, .. var events])
            throw new ArgumentException("Expected --eval FORM, --run FILE or --observe FILE.");
        bool observe = args[0] == "--observe";
        int split = Array.IndexOf(events, "--");
        var arguments = split < 0 ? [] : events[(split + 1)..];
        if (split >= 0) events = events[..split];
        if (observe && events.Length > 0) throw new ArgumentException("Expected -- before script arguments.");
        string file = args[0] == "--eval" ? "" : Path.GetFullPath(input);
        string source = file.Length == 0 ? input : File.ReadAllText(file);
        string directory = file.Length == 0 ? Environment.CurrentDirectory : Path.GetDirectoryName(file)!;
        int records = 0, handle = 0;
        image ??= new Image(new Output(), Search, batch: true);
        token.ThrowIfCancellationRequested();
        image.BeginBatch(arguments);
        try
        {
            emit = observe ? line => { write(line); records++; } : null;
            var reply = image.Run(new Request("eval", source,
                Directory: Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar),
                token, emit);
            handle = reply.Handle;
            token.ThrowIfCancellationRequested();
            if (observe)
            {
                if (reply.Error != null) throw new InvalidOperationException(reply.Error);
                if (records == 0) throw new InvalidOperationException("The script returned no observations.");
                return;
            }
            Emit(reply, "EVAL", write);
            foreach (var ev in events)
            {
                token.ThrowIfCancellationRequested();
                if (handle == 0) throw new InvalidOperationException("The result has no instrument.");
                Request request = ev.Split(',') switch
                {
                    [var key] => new("event", Handle: handle, Key: key.ToUpperInvariant()),
                    ["click" or "CLICK", var part, var x, var y] =>
                        new("event", Handle: handle, Key: "CLICK", Part: part, X: int.Parse(x), Y: int.Parse(y)),
                    _ => throw new ArgumentException("Expected KEY or click,part,x,y.")
                };
                Emit(image.Run(request, token), ev, write);
            }
        }
        finally
        {
            emit = null;
            if (handle != 0) image.Run(new Request("drop", Handle: handle));
        }
    }

    private static void Emit(Reply reply, string command, Action<string> write)
    {
        if (reply.Error != null) throw new InvalidOperationException(reply.Error);
        if (!string.IsNullOrEmpty(reply.Value)) write(reply.Value);
        if (reply.View != null) EmitPanel(reply.View, command, "0", write);
    }

    private static void EmitPanel(Panel p, string command, string address, Action<string> write)
    {
        if (p.Lines != null)
            foreach (var line in p.Lines) write($"{command}\t{address}\t{p.Kind}\t{line}");
        if (p.Pixels != null || p.Layers != null)
            write($"{command}\t{address}\t{p.Kind}\t{p.Name}\t{p.Width}\t{p.Height}");
        if (p.Children != null)
            for (int i = 0; i < p.Children.Length; i++) EmitPanel(p.Children[i], command, $"{address}.{i}", write);
    }

    public void Dispose() => book.Dispose();
}
