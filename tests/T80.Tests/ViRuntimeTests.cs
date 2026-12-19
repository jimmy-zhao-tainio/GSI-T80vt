using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViRuntimeTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;
    private string Body => Pane.Document.Text.ToString();

    public ViRuntimeTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
    }

    private void KeysIn(string input)
    {
        foreach (char ch in input)
            if (ch == '\n') vi.Key(Keys.Enter);
            else if (ch == '\e') vi.Key(Keys.Escape);
            else vi.Type(ch);
    }

    private async Task Run(string keys)
    {
        KeysIn(keys);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private Task Eval(string code) => Run(":eval " + code + "\n");

    [Fact]
    public async Task RepeatedF5KeepsTheOriginalEvaluationAndAllowsANewRunAfterCompletion()
    {
        vi.Paste("""(progn (defvar *runs* 0) (sleep 0.1) (vi-message "Run ~d" (incf *runs*)))""");
        vi.Key(Keys.F5);
        var first = vi.Pending;
        Assert.False(first.IsCompleted);
        vi.Key(Keys.F5);
        vi.Key(Keys.F5);
        Assert.Same(first, vi.Pending);
        await first.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Equal("Run 1", vi.Message);

        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Equal("Run 2", vi.Message);
    }

    [Fact]
    public async Task InteractiveCommandsSeeLiveSelectionsAndMakeOneUndoableChange()
    {
        vi.Paste("one two\nthree");
        KeysIn("gg0");
        await Eval(@"(vi-command ""braces"" (vi-interactive (lambda () (vi-goto (vi-region-end)) (vi-insert ""}"") (vi-goto (vi-region-beginning)) (vi-insert ""{"") (vi-message ""~a ~d"" (vi-argument) (vi-point)))))");
        Assert.Equal("\"braces\"", vi.Message);
        await Run("viw:braces selected\n");
        Assert.Equal("selected 1", vi.Message);
        Assert.Equal("{one} two\nthree", Body);
        Assert.Equal(1, Pane.Caret);
        KeysIn("u");
        Assert.Equal("one two\nthree", Body);
        Assert.Equal(2, Pane.Caret);
        vi.Key(Keys.Control | Keys.R);
        Assert.Equal("{one} two\nthree", Body);
        Assert.Equal(1, Pane.Caret);
    }

    [Fact]
    public async Task ClosuresCanNavigateAndObserveCountsWithoutEvaluatingBufferText()
    {
        const string text = "#.(error \"must not run\")\nnext";
        vi.Paste(text);
        KeysIn("gg0");
        await Eval("""(vi-command "step" (vi-interactive (let ((n 0)) (lambda () (incf n) (vi-goto (+ (vi-point) (vi-count))) (vi-message "~d ~a" n (vi-region-string))))))""");
        await Eval("""(vi-bind "gx" (vi-command "step"))""");
        await Run("3gx");
        Assert.Equal(3, Pane.Caret);
        Assert.Equal("1 #.(error \"must not run\")", vi.Message);
        await Run(":step\n");
        Assert.Equal(4, Pane.Caret);
        Assert.Equal("2 #.(error \"must not run\")", vi.Message);
        Assert.Equal(text, Body);
        image.Reset();
        await Run(":step\n");
        Assert.Contains("Unknown command", vi.Message);
    }

    [Fact]
    public async Task ErrorsAndLaterKeystrokesDiscardTheEntireEditorTransaction()
    {
        vi.Paste("a\U0001F680bc");
        KeysIn("gg0");
        await Eval("""(progn (vi-insert "bad") (vi-goto 5))""");
        Assert.Contains("position", vi.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("a\U0001F680bc", Body);
        Assert.Equal(0, Pane.Caret);
        await Eval("""(progn (vi-insert "bad") (error "stop"))""");
        Assert.Contains("stop", vi.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("a\U0001F680bc", Body);
        KeysIn(":eval (progn (sleep 0.1) (vi-insert \"stale\") (vi-message \"stale\"))\nA!\e");
        await vi.Pending;
        Assert.Equal("a\U0001F680bc!", Body);
        Assert.Null(vi.Message);
        KeysIn("u");
        Assert.Equal("a\U0001F680bc", Body);
    }

    [Fact]
    public async Task ShippedTaskModeCanBeLoadedIntoALiveBufferAndRebound()
    {
        const string text = "List\n- [ ] One\n  - [x] Two\n- [ ] Three";
        vi.Paste(text);
        KeysIn("gg0");
        await Run(":runtime\n");
        Assert.Contains("vi-tasks", vi.Message);
        await Run(":runtime vi-tasks\n");
        Assert.Null(vi.Message);
        await Run(":tasks\n");
        Assert.Equal("TODO 1/3", Pane.Document.Status);
        Assert.Equal(0, Pane.Caret);
        await Run("]t");
        Assert.Equal(8, Pane.Caret);
        await Run("gt");
        Assert.Equal(text.Replace("[ ] One", "[x] One"), Body);
        Assert.Equal("TODO 2/3", Pane.Document.Status);
        Assert.Equal(8, Pane.Caret);
        await Run("[t");
        Assert.Equal(text.LastIndexOf("[ ]", StringComparison.Ordinal) + 1, Pane.Caret);
        KeysIn("u");
        Assert.Equal(text, Body);
        Assert.Null(Pane.Document.Status);
        await Eval("(vi-bind \"<F9>\" (vi-command \"tasks\"))");
        vi.Key(Keys.F9);
        await vi.Pending;
        Assert.Equal("TODO 1/3", Pane.Document.Status);
        image.Reset();
        Assert.Null(Pane.Document.Status);
    }

    [Fact]
    public async Task EvaluationsSeeCurrentLineAndShareOnlyTheIntendedBufferState()
    {
        vi.Paste("a\U0001f600\nchild");
        await Eval("""(vi-message "~d ~a" (vi-line-number) (vi-substring (vi-line-beginning) (vi-line-end)))""");
        Assert.Equal("2 child", vi.Message);
        await Eval("""(progn (vi-status "TEST") (vi-wrap t) (vi-message "~d" (vi-buffer-id)))""");
        string? identity = vi.Message;
        var first = Pane;
        Assert.Equal("TEST", first.Document.Status);
        Assert.True(first.SoftWrap);
        KeysIn(":vsplit\n");
        await Eval("""(vi-message "~d" (vi-buffer-id))""");
        Assert.Equal(identity, vi.Message);
        Assert.Equal("TEST", Pane.Document.Status);
        KeysIn(":enew\n");
        await Eval("""(vi-message "~d" (vi-buffer-id))""");
        Assert.NotEqual(identity, vi.Message);
        Assert.Null(Pane.Document.Status);
        Assert.Equal("TEST", first.Document.Status);
    }

    [Fact]
    public async Task SelectionCanStartExactlyAtTheLineSeparator()
    {
        vi.Paste("abc\ndef");
        await Eval("(vi-select 3 4)");
        KeysIn("d");
        Assert.Equal("abcdef", Body);
        KeysIn("u");
        await Eval("(vi-select 3 6)");
        KeysIn("d");
        Assert.Equal("abcf", Body);
    }

    [Fact]
    public async Task EvaluatingOneDefinitionLeavesOtherFormsAlone()
    {
        const string text = "(error \"unrelated\")\n(defun answer ()\n  (+ 40 2))\n(answer)\n(+ 1";
        vi.Paste(text);
        KeysIn("3G");
        await Run(" e");
        Assert.Contains("ANSWER", vi.Message);
        await Run("4G:evalform\n");
        Assert.Equal("42", vi.Message);
        await Run("5G:evalform\n");
        Assert.Contains("Incomplete", vi.Message);
        Assert.Equal(text, Body);
    }

    [Fact]
    public async Task DirectEvaluationSeesUnsavedTextAndCanSelectIt()
    {
        vi.Paste("start end");
        await Eval("""(progn (vi-select 6 9) (vi-message "~a" (vi-buffer-string)))""");
        Assert.Equal("start end", vi.Message);
        KeysIn("cfinish\e");
        Assert.Equal("start finish", Body);
        KeysIn("u");
        Assert.Equal("start end", Body);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
