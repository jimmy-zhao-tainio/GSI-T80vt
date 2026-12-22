using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class LispSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static Task<Reply> Ask(LispSession session, Request request, int? generation = null) =>
        session.Ask(request, generation).WaitAsync(Timeout);

    private static async Task<Reply> Eval(LispSession session, string source)
    {
        var reply = await Ask(session, new("eval", source));
        Assert.Null(reply.Error);
        return reply;
    }

    [Fact]
    public async Task ChartModulesLoadOnDemandWithoutChangingTheCallersPackage()
    {
        using var session = new LispSession();
        Assert.Equal("NIL", (await Eval(session, "*bi-loaded*")).Value);
        const string chart = """
            (let ((*package* (find-package :cl)))
              (bi :line '((:values (3 1 4)) (:values (1 5 9))))
              (list (package-name *package*) *bi-loaded*))
            """;
        const string expected = """("COMMON-LISP" ("bi-profiles" "bi-common"))""";
        Assert.Equal(expected, (await Eval(session, chart)).Value);
        Assert.Equal(expected, (await Eval(session, chart)).Value);
        Assert.Equal("42", (await Eval(session, "(defun answer () 42) (answer)")).Value);
    }

    [Fact]
    public async Task DefinitionsMacrosInstrumentsAndEditorBindingsSurviveTheirCreatingForm()
    {
        using var session = new LispSession();
        var original = await Eval(session, """
            (defmacro twice (form) `(+ ,form ,form))
            (defun bump (x) (1+ x))
            (defun score (x) (twice (bump x)))
            (score 2)
            """);
        Assert.Equal("6", original.Value);
        Assert.Equal("24", (await Eval(session, "(defun bump (x) (+ 10 x)) (score 2)")).Value);

        var created = await Eval(session, """
            (let ((c (cursor 2)))
              (row (live (lambda () (text (cursor-value c))))
                   (live (lambda () (dim (score (cursor-value c))))
                         (lambda (key x y part)
                           (when (and (eq key :right) (equal part "probe"))
                             (incf (cursor-value c) (+ x y)))))))
            """);
        Assert.True(created.Handle > 0);
        static void Check(Reply reply, string value, string score)
        {
            Assert.Null(reply.Error);
            Assert.Equal("row", reply.View?.Kind);
            Assert.Collection(reply.View!.Children!,
                left => Assert.Equal(value, Assert.Single(left.Lines!)),
                right => Assert.Equal(score, Assert.Single(right.Lines!)));
        }
        Check(created, "2", "24");

        var binding = await Eval(session, """
            (bind-editor :f2 (lambda (s) (concatenate 'string "[" s "]")))
            """);
        Assert.Contains("F2", binding.Bindings!);
        var edit = await Ask(session, new("edit", "(+ 1\n   2)", Key: "F2"));
        Assert.Null(edit.Error);
        Assert.Equal("[(+ 1\n   2)]", edit.Replacement);
        Assert.DoesNotContain("F2", (await Eval(session, "(bind-editor :f2 nil)")).Bindings!);

        int id = created.Handle;
        Check(await Ask(session, new("event", Handle: id, Key: "RIGHT", X: 2, Y: 3, Part: "probe")), "7", "34");
        Check(await Ask(session, new("event", Handle: id)), "7", "34");
        Check(created, "2", "24");
        Assert.Equal("released", (await Ask(session, new("drop", Handle: id))).Value);
        Assert.Equal("Instrument released.", (await Ask(session, new("event", Handle: id))).Error);
        Assert.Equal("absent", (await Ask(session, new("drop", Handle: id))).Value);
        var saved = await Eval(session, """
            (let* ((p (plot 3 2))
                   (copy (snapshot (dot p 1 1))))
              (dot p 0 0)
              (row p copy))
            """);
        var plots = saved.View!.Children!;
        Assert.Equal(new byte[] { 255, 0, 0, 0, 255, 0 }, plots[0].Pixels);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 255, 0 }, plots[1].Pixels);
    }

    [Fact]
    public async Task ErrorsAndInterruptPreserveEarlierDefinitionsButResetInvalidatesQueuedWork()
    {
        using var session = new LispSession();
        int generation = session.Generation;
        var cold = Ask(session, new("eval", "(loop)"));
        await session.Interrupt().WaitAsync(Timeout);
        Assert.Contains("interrupt", (await cold).Error, StringComparison.OrdinalIgnoreCase);
        const string failed = "(defparameter *sentinel* 42)\n(error \"broken\")\n(setf *sentinel* 0)";
        var evaluation = await Ask(session, new("eval", failed));
        Assert.Contains("broken", evaluation.Error);
        Assert.Equal("(error \"broken\")", failed[evaluation.Offset..evaluation.End].Trim());

        const string malformed = "(incf *sentinel*)\n(missing-close";
        var reader = await Ask(session, new("eval", malformed));
        Assert.False(string.IsNullOrWhiteSpace(reader.Error));
        Assert.Equal(malformed.LastIndexOf('('), reader.Offset);
        Assert.Equal(reader.Offset, reader.End);
        Assert.Equal("43", (await Eval(session, "*sentinel*")).Value);

        var loop = Ask(session, new("eval", "(loop)"));
        await Task.Delay(150);
        Assert.False(loop.IsCompleted);
        await session.Interrupt().WaitAsync(Timeout);
        var stopped = await loop;
        Assert.Contains("interrupt", stopped.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(generation, session.Generation);
        Assert.Equal("44", (await Eval(session, "(incf *sentinel*)")).Value);

        var outstanding = Ask(session, new("eval", "(loop)"));
        var queued = Ask(session, new("eval", "(defparameter *queued* 1)"));
        session.Reset();
        Assert.Equal(generation + 1, session.Generation);
        Assert.NotNull((await outstanding).Error);
        Assert.Equal("Lisp image was reset.", (await queued).Error);
        var stale = await Ask(session, new("event", Handle: 1), generation);
        Assert.Equal("Lisp image was reset.", stale.Error);
        Assert.Equal("NIL", (await Eval(session, "(or (boundp '*sentinel*) (boundp '*queued*))")).Value);
    }
}
