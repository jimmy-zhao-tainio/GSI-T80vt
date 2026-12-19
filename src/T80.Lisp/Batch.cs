using System.Text.Json;
using T80.Correlation;

namespace T80.Lisp;

// A second operator can exercise the same callbacks without a window or
// screen scraping. Report the logical surface, excluding pixels and paths.
internal static class Batch
{
    internal static int Run(string path, string[] events, bool observe = false)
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
            string file = Path.GetFullPath(path);
            string source = File.ReadAllText(file);
            int split = Array.IndexOf(events, "--");
            using var book = new SearchBook();
            int records = 0;
            void EmitRecord(string json)
            {
                Console.WriteLine(json);
                records++;
            }
            string Search(SearchCall call)
            {
                string json = book.Call(call, Environment.CurrentDirectory);
                if (observe && call.Op is "page" or "members" or "inspect")
                {
                    using var response = JsonDocument.Parse(json);
                    EmitRecord(JsonSerializer.Serialize(new
                        { instrument = "correlator", operation = call.Op, result = response.RootElement }));
                }
                return json;
            }
            var image = new Image(new Output(), split < 0 ? [] : events[(split + 1)..],
                Search, observe ? EmitRecord : null);
            if (split >= 0) events = events[..split];
            if (observe && events.Length > 0) throw new ArgumentException("Expected -- before script arguments.");
            var reply = image.Run(new Request("eval", source,
                Directory: Path.GetDirectoryName(file) + Path.DirectorySeparatorChar), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (observe)
            {
                if (reply.Error != null) throw new InvalidOperationException(reply.Error);
                if (records == 0) throw new InvalidOperationException("The script returned no observations.");
                return 0;
            }
            Emit(reply, "EVAL");
            foreach (var ev in events)
            {
                if (reply.Handle == 0) throw new InvalidOperationException("The result has no instrument.");
                Request input = ev.Split(',') switch
                {
                    [var key] => new("event", Handle: reply.Handle, Key: key.ToUpperInvariant()),
                    ["click" or "CLICK", var part, var x, var y] =>
                        new("event", Handle: reply.Handle, Key: "CLICK", Part: part, X: int.Parse(x), Y: int.Parse(y)),
                    _ => throw new ArgumentException("Expected KEY or click,part,x,y.")
                };
                reply = image.Run(input, cancel.Token);
                Emit(reply, ev);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message.ReplaceLineEndings(" "));
            return 2;
        }
        finally { Console.CancelKeyPress -= Interrupt; }
    }

    private static void Emit(Reply reply, string command)
    {
        if (reply.Error != null) throw new InvalidOperationException(reply.Error);
        if (!string.IsNullOrEmpty(reply.Value)) Console.WriteLine(reply.Value);
        if (reply.View != null) EmitPanel(reply.View, command, "0");
    }

    private static void EmitPanel(Panel p, string command, string address)
    {
        if (p.Lines != null)
            foreach (var line in p.Lines) Console.WriteLine($"{command}\t{address}\t{p.Kind}\t{line}");
        if (p.Pixels != null || p.Layers != null)
            Console.WriteLine($"{command}\t{address}\t{p.Kind}\t{p.Name}\t{p.Width}\t{p.Height}");
        if (p.Children != null)
            for (int i = 0; i < p.Children.Length; i++) EmitPanel(p.Children[i], command, $"{address}.{i}");
    }
}
