using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// A single evaluation thread owns the entire image. The reader can handle
// interrupts and answers to reverse calls even while that thread is busy.
internal static class Program
{
    private static readonly object gate = new();
    private static bool evaluating;
    private static CancellationTokenSource? active;
    private static int received, cancelled;
    public static int Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--session-host", var name]) return HeadlessSession.Serve(name);
        if (args is ["--session", var session, .. var command]) return HeadlessSession.Send(session, command);
        if (args is ["--run" or "--observe", _, ..]) return Batch.Run(args);
        bool preparing = args is ["--worker", "--prepare"];
        if (!preparing && args is not ["--worker"])
        {
            Console.Error.WriteLine("t80-lisp --run FILE [EVENT ...] [-- ARG ...]");
            Console.Error.WriteLine("t80-lisp --observe FILE [-- ARG ...]");
            Console.Error.WriteLine("t80-lisp --session NAME (--eval FORM | --run FILE | --observe FILE | --reset | --close)");
            return 2;
        }
        var input = Console.In;
        var wire = Console.Out;
        var writer = new Output();
        Console.SetIn(TextReader.Null);
        Console.SetOut(writer);
        Console.SetError(writer);
        using var queue = new BlockingCollection<(int, Request)>();
        using var answers = new BlockingCollection<SearchAnswer>();
        var reader = new Thread(() =>
        {
            try
            {
                while (input.ReadLine() is { } line)
                {
                    var request = JsonSerializer.Deserialize<Request>(line);
                    if (request == null) break;
                    lock (gate)
                    {
                        if (request.Op == "interrupt")
                        {
                            cancelled = received;
                            if (evaluating)
                            {
                                active?.Cancel();
                                ConditionSystem.RequestInterrupt();
                            }
                        }
                        else if (request.Op == "search-answer" && request.Answer is { } answer)
                            answers.Add(answer);
                        else queue.Add((++received, request));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
            finally { answers.CompleteAdding(); queue.CompleteAdding(); }
        }) { IsBackground = true };
        reader.Start();
        try
        {
            int nextQuery = 0;
            void Sweep(SweepFrame frame) => wire.WriteLine(JsonSerializer.Serialize(new Reply(Sweep: frame)));

            string Search(SearchCall call)
            {
                var query = new SearchQuery(++nextQuery, call);
                wire.WriteLine(JsonSerializer.Serialize(new Reply(Query: query)));
                var answer = answers.Take();
                if (answer.Id != query.Id) throw new InvalidDataException("Mismatched search answer.");
                if (answer.Error != null) throw new IOException(answer.Error);
                return answer.Json ?? throw new InvalidDataException("Missing search answer.");
            }

            var host = new Image(writer, search: Search);
            // A prompt or source buffer can open before the first evaluation.
            // Prepare the compiler only on the owning thread, before user code.
            if (preparing && queue.Count == 0 && !queue.IsAddingCompleted)
                EvalString("(let ((*gensym-counter* *gensym-counter*)) (eval '(loop for i below 2 sum i)))");
            var scopes = new ScopeWire();
            foreach (var (sequence, request) in queue.GetConsumingEnumerable())
            {
                using var interrupt = new CancellationTokenSource();
                lock (gate)
                {
                    evaluating = sequence > cancelled;
                    active = interrupt;
                }
                Reply reply;
                try
                {
                    reply = evaluating ? host.Run(request, interrupt.Token, sweep: Sweep)
                                       : new Reply(Error: "Interrupted before evaluation.");
                }
                finally
                {
                    lock (gate)
                    {
                        evaluating = false;
                        active = null;
                        ConditionSystem.DiscardInterrupt();
                    }
                }
                wire.WriteLine(JsonSerializer.Serialize(scopes.Encode(reply)));
            }
        }
        catch (Exception ex)
        {
            wire.WriteLine(JsonSerializer.Serialize(new Reply(Error: ex.Message)));
            return 2;
        }
        return 0;
    }
}

internal sealed class Output : TextWriter
{
    private readonly StringBuilder text = new();
    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value)
    {
        lock (text) { if (text.Length < 65536) text.Append(value); }
    }
    public string Take()
    {
        lock (text)
        {
            string s = text.ToString();
            text.Clear();
            return s;
        }
    }
}

internal sealed class Image
{
    private readonly Output output;
    private readonly Dictionary<int, object> views = [];
    private readonly HashSet<string> bindings = [];
    private readonly ViBindings vi = new();
    private readonly Listening listening = new();
    private ViInvocation? editor;
    private ViHistoryData history = new([], []);
    private CancellationToken cancellation;
    private int next, start, end;

    private readonly Func<SearchCall, string>? search;

    private Action<string>? emit;
    private Action<SweepFrame>? monitor;

    public Image(Output writer, Func<SearchCall, string>? search = null, bool batch = false)
    {
        output = writer;
        this.search = search;
        Initialize();
        LoadCore(Path.Combine(AppContext.BaseDirectory, "dotcl.core"));
        SetThrowingDebuggerHook();
        SetStandardOutput(output);
        SetErrorOutput(output);
        Instruments.Register();
        Register("%observe", args => Surveys.Invoke(args, batch, emit, editor, cancellation));
        Register("%expect-report", args => Expectations.Report(args, emit, editor));
        Register("%vi-editor", args =>
        {
            if (editor != null) return editor.Call(args);
            if (batch && search != null && args is ["search", .. var query])
                return ViSearch.Invoke(query, search);
            throw new InvalidOperationException("This function needs an active Vi invocation.");
        });
        Register("%bounds", a =>
        {
            start = Convert.ToInt32(a[0]);
            end = Convert.ToInt32(a[1]);
            return null;
        });
        Register("%editor-key", a =>
        {
            if (a[1] == null) bindings.Remove((string)a[0]!);
            else bindings.Add((string)a[0]!);
            return null;
        });
        LispLibrary.Load("instrument");
        Inspections.Install(search);
        LispLibrary.Load("inspection");
        LispLibrary.Load("graph");
        Numerics.Install();
        Interpolation.Install();
        Calculus.Install(() => cancellation);
        SurveyAudio.Install(() => cancellation, () => monitor);
        RoomFit.Install(() => cancellation);
        RoomFlex.Install();
        Mist.Install(() => cancellation);
        LispLibrary.Load("mist");
        LispLibrary.Load("interpolation");
        LispLibrary.Load("calculus");
        LispLibrary.Load("numerics");
        LispLibrary.Load("pulse");
        LispLibrary.Load("room");
        LispLibrary.Load("room-design");
        LispLibrary.Load("room-paths");
        LispLibrary.Load("audition");
        Register("%bi-load", args =>
        {
            if (args is not [string module] ||
                module is not ("bi-common" or "bi-bands" or "bi-profiles" or "bi-special" or "bi-measures"))
                throw new ArgumentException("Unknown chart module.");
            LispLibrary.Load(module);
            return null;
        });
        LispLibrary.Load("bi");
        LispLibrary.Load("observations");
        LispLibrary.Load("expect");
        Register("%vi-history", a => ToLispList(a is ["search"] ? history.Searches : history.Commands));
        LispLibrary.Load("vi-history");
        vi.Install();
        LispLibrary.Load("weather-api");
        listening.Install(() => cancellation);
        LispLibrary.Load("listen-api");
    }

    internal void BeginBatch(string[] arguments)
    {
        SetSpecial("*arguments*", ToLispList(arguments));
        SetSpecial("*default-pathname-defaults*", Call("pathname", Environment.CurrentDirectory + Path.DirectorySeparatorChar));
    }

    public Reply Run(Request r, CancellationToken token = default, Action<string>? observe = null,
                     Action<SweepFrame>? sweep = null)
    {
        emit = observe;
        monitor = r is { Op: "event", Monitor: true } ? sweep : null;
        cancellation = token;
        start = end = 0;
        output.Take();
        Reply answer;
        try
        {
            if (r.History != null) history = r.History;
            if (r.Editor != null) editor = new ViInvocation(r.Editor, r.Source, search);
            answer = r.Op switch
            {
                "eval" or "prompt" or "weather" or "listen" or "mist" => Evaluate(r),
                "inspect" => Retain(ToClr(Call("cl-user::%inspect-last"))!),
                "event" => Event(r),
                "drop" => new Reply(views.Remove(r.Handle) ? "released" : "absent"),
                "edit" => new Reply(Replacement: ToClr<string>(Call("cl-user::%transform", r.Key, r.Source))),
                "vi-history" => new Reply(ToClr<string>(Call("cl-user::%vi-history-window", r.Key, r.Source))),
                "vi" => new Reply(Replacement: vi.Transform(r.Key, r.Source)),
                "vi-interactive" when editor != null => Invoke(r),
                _ => throw new ArgumentException("Unknown Lisp operation.")
            };
            if (editor != null) answer = answer with { Editor = editor.Finish() };
        }
        catch (Exception e)
        {
            string reason = e.Message.ReplaceLineEndings(" ").Trim();
            answer = new Reply(Value: output.Take(), Error: reason[..Math.Min(1024, reason.Length)],
                Offset: start, End: end);
        }
        finally { editor = null; cancellation = default; emit = null; monitor = null; }
        return answer with { Bindings = [.. bindings], Vi = vi.TakeChanges() };
    }

    private Reply Invoke(Request request)
    {
        SetSpecial("*source-directory*", request.Directory);
        var result = vi.Invoke(request.Key);
        return Instruments.IsView(result) ? Retain(result!) : new Reply(output.Take());
    }

    private Reply Event(Request r)
    {
        if (!views.TryGetValue(r.Handle, out var view)) throw new ArgumentException("Instrument released.");
        if (r.Key.Length != 0) Instruments.Operate(view, r.Key, r.X, r.Y, r.Part);
        return new Reply(output.Take(), Instruments.Render(view), r.Handle);
    }

    private Reply Retain(object value)
    {
        var panel = Instruments.Render(value);
        int id = ++next;
        views.Add(id, value);
        return new Reply(output.Take(), panel, id);
    }

    private Reply Evaluate(Request r)
    {
        if (r.Op == "listen" && r.Audio != null) listening.Select(r.Audio);
        var result = Call(r.Op == "prompt" ? "cl-user::%run-prompt" : "cl-user::%run-source",
            r.Source, r.Directory);
        if (emit != null) return new Reply();
        var values = ToClrArray<object>(result);
        if (r.Op is "weather" or "listen" or "mist")
        {
            if (values.Length == 0 || values[0] is not string plan)
                throw new ArgumentException(r.Op switch
                {
                    "listen" => "Expected an EAR:LISTEN program",
                    "mist" => "Expected a MIST parameter string",
                    _ => "Expected a WX:WEATHER program"
                });
            return new Reply(plan);
        }
        if (values.Length > 0 && Instruments.IsView(values[0])) return Retain(values[0]);
        var shown = new StringBuilder(output.Take());
        foreach (object? item in values.Take(64))
        {
            if (shown.Length > 0 && shown[^1] != '\n') shown.AppendLine();
            shown.Append(ToClr<string>(Call("cl-user::%show", item)));
        }
        if (shown.Length > 65536) shown.Length = 65536;
        if (shown.Length == 65536 || values.Length > 64) shown.Append("\n...");
        return new Reply(shown.ToString());
    }
}
