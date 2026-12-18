using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViAiTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;
    private string Text => Pane.Document.Text.ToString();

    public ViAiTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Assistant = (_, _, _, _) => throw new InvalidOperationException("Unexpected question");
        vi.Open();
    }

    private void Feed(string input)
    {
        foreach (char c in input)
            if (c == '\n') vi.Key(Keys.Enter);
            else if (c == '\e') vi.Key(Keys.Escape);
            else vi.Type(c);
    }

    private async Task Run(string keys)
    {
        Feed(keys);
        await vi.AiPending.WaitAsync(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task TheQuestionUsesTheUnsavedSourceEvenInReadingModeAndOpensACleanAnswer()
    {
        vi.Paste("# Test\n\n**North** 20.02\nSouth 39.99");
        var origin = Pane;
        var text = Text;
        long revision = origin.Document.Revision;
        string? prompt = null;
        vi.Assistant = (request, _, _, _) =>
        {
            prompt = request;
            return Task.FromResult("Percent\n\n```t80-bars\n0.100 North\n-0.025 South\n```");
        };
        Feed("gg0 m");
        await Run(":ai plot $x, (1+2) ; 'three'  receivers\n");
        Assert.Null(vi.Message);
        Assert.EndsWith(text, prompt);
        Assert.Contains("plot $x, (1+2) ; 'three'  receivers", prompt);
        Assert.Contains("read-only Markdown", prompt);
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.True(origin.Markdown && Pane.Markdown && Pane.Document.IsAnswer);
        Assert.False(Pane.Document.Dirty);
        Assert.Equal(revision, origin.Document.Revision);
        Assert.Contains("0.100 North", Text);
        Feed("q");
        Assert.Same(origin, Pane);
        Assert.True(Pane.Markdown);
        Assert.Equal(text, Text);
        Feed(":ai\n");
        Assert.True(Pane.Document.IsAnswer);
        Feed("\e");
        Assert.Same(origin, Pane);
        Feed("qu");
        Assert.Equal("", Text);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public async Task VisualAndLineRangesSendOnlySelectedDataInTheInitialRequest()
    {
        vi.Paste("untouched\nabcde\nsecond\nhidden");
        var sent = new List<string>();
        vi.Assistant = (prompt, _, _, _) => { sent.Add(prompt); return Task.FromResult("Done"); };
        await Run("gg0jlvll:ai inspect\n");
        Feed("q");
        await Run(":2,3ai inspect\n");
        Assert.Equal(2, sent.Count);
        Assert.EndsWith("\nbcd", sent[0]);
        Assert.EndsWith("\nabcde\nsecond", sent[1]);
        Assert.All(sent, s => { Assert.DoesNotContain("untouched", s); Assert.DoesNotContain("hidden", s); });
    }

    [Fact]
    public async Task LispUsesTheExistingImageAndRetainsANativeInteractiveResult()
    {
        vi.Paste("wrong\nNorth\nelse");
        var doc = Pane.Document;
        Feed(":eval (defparameter *calibration* 17)\n");
        await vi.Pending;
        Assert.DoesNotContain("error", vi.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Result? output = null;
        vi.DisplayResult = view => output = view;
        vi.Assistant = async (_, eval, _, token) =>
        {
            Assert.Equal("42", await eval("(+ *calibration* 25)", token));
            var status = await eval("""
                (let ((n 0) (name (vi-region-string)))
                  (live (lambda () (stack (text name n) (plot 80 20 "deviation")))
                        (lambda (k x y part) (incf n))))
                """, token);
            Assert.Contains("North", status);
            Assert.Contains("Plot deviation 80x20", status);
            return "Measured.";
        };
        await Run(":2ai plot\n");
        Assert.Null(vi.Message);
        Assert.False(vi.Visible);
        using var result = Assert.IsType<Result>(output);
        Assert.Equal("stack", result.Frame!.Kind);
        Assert.Equal(new[] { "North", "0" }, result.Frame.Children![0].Lines);
        await result.Send("RIGHT");
        Assert.Equal(new[] { "North", "1" }, result.Frame.Children![0].Lines);
        vi.Toggle();
        Feed(":aicode\n");
        Assert.Contains("(vi-region-string)", Text);
        Assert.False(Pane.Markdown);
        Assert.False(Pane.Document.Dirty);
        Feed(":q\n");
        Assert.Same(doc, Pane.Document);
    }

    [Fact]
    public async Task SeveralToolCallsShareStagedSplicesAndCommitOneUndo()
    {
        vi.Paste("before\nabc\nend");
        var original = Text;
        vi.Assistant = async (_, eval, _, token) =>
        {
            await eval("(vi-replace (vi-region-beginning) (vi-region-end) \"first\")", token);
            Assert.Equal(original, Text);
            Assert.Equal("\"first\"", await eval("(vi-region-string)", token));
            await Assert.ThrowsAsync<IOException>(() => eval("(vi-insert \"bad\") (error \"failed\")", token));
            await eval("(vi-goto (vi-region-end)) (vi-insert \"!\") (vi-status \"OK\")", token);
            return "Done";
        };
        await Run(":2ai edit\n");
        Assert.Null(vi.Message);
        Assert.Equal("before\nfirst!\nend", Text);
        Assert.Equal("OK", Pane.Document.Status);
        Assert.Single(vi.Panes.All);
        Feed("u");
        Assert.Equal(original, Text);
        Feed(":ai\n");
        Assert.Equal("Done", Text);
    }

    [Fact]
    public async Task LateAnswerDoesNotTakeFocusOrApplyItsStaleChanges()
    {
        vi.Paste("origin");
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        vi.Assistant = async (_, eval, _, token) =>
        {
            await eval("(vi-replace 0 6 \"assistant\")", token);
            staged.SetResult();
            return await complete.Task;
        };
        Feed(":ai change\n");
        await staged.Task.WaitAsync(TimeSpan.FromSeconds(45));
        Feed("A!");
        complete.SetResult("answer");
        await vi.AiPending;
        Assert.True(vi.Inserting);
        Assert.Equal("origin!", Text);
        Assert.Single(vi.Panes.All);
        Feed("\e:ai\n");
        Assert.Equal("answer", Text);
        Assert.Contains("discarded", vi.Message);
    }

    [Fact]
    public async Task CancelAndQuitEndRequestsAndKeepTheSourceIntact()
    {
        vi.Assistant = async (_, _, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "late";
        };
        Feed(":ai wait\n");
        Assert.False(vi.AiPending.IsCompleted);
        Feed(":ai again\n");
        Assert.Equal("AI busy", vi.Message);
        await Run(":aistop\n");
        Assert.Null(vi.Message);
        Assert.Equal("", Text);
        Feed(":ai wait\n");
        await Run(":q\n");
        Assert.False(vi.Visible);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public async Task DeniedReadingModeEditAndFailedTurnCannotChangeTheDocument()
    {
        vi.Paste("one");
        var original = Pane.Document.Text;
        vi.Assistant = async (_, eval, _, token) =>
        {
            var error = await Assert.ThrowsAsync<IOException>(() => eval("(vi-replace 0 3 \"bad\")", token));
            Assert.Contains("read-only", error.Message);
            Assert.Equal("\"one\"", await eval("(vi-buffer-string)", token));
            return "OK";
        };
        await Run(" m:ai inspect\n");
        Feed("qq");
        Assert.False(Pane.Markdown);
        Assert.Same(original, Pane.Document.Text);
        vi.Assistant = async (_, eval, _, token) =>
        {
            await eval("(vi-insert \"bad\")", token);
            throw new IOException("lost connection");
        };
        await Run(":ai edit\n");
        Assert.Contains("lost connection", vi.Message);
        Assert.Same(original, Pane.Document.Text);
    }

    [Fact]
    public async Task SavedAndModifiedAnswersAreNeverReplaced()
    {
        vi.Assistant = (q, _, _, _) => Task.FromResult("First");
        await Run(":ai ask\n");
        var first = Pane.Document;
        Feed(" mA!\e");
        Assert.True(first.Dirty);
        vi.Assistant = (q, _, _, _) => Task.FromResult("Second");
        await Run(":ai ask again\n");
        Assert.Equal("First!", first.Text.ToString());
        Assert.Equal("Second", Text);
        var second = Pane.Document;
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.md");
        try
        {
            Feed(":w " + path + "\n");
            Assert.Equal("Second", File.ReadAllText(path));
            vi.Assistant = (q, _, _, _) => Task.FromResult("Third");
            await Run(":ai ask again\n");
            Assert.Contains(vi.Panes.All, p => p.Document == second);
            Assert.Equal("Third", Text);
            Assert.Equal("Second", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ARecordedCommandCannotSubmitAnotherBufferDuringReplay()
    {
        int calls = 0;
        vi.Assistant = (_, _, _, _) => { calls++; return Task.FromResult("answer"); };
        await Run("qa:ai report\n");
        Feed("qq");
        Assert.Equal(1, calls);
        Feed("@a");
        Assert.Equal(1, calls);
        Assert.Contains("macro", vi.Message);
    }

    [Fact]
    public async Task RejectedQuestionAndBackendFailureNeverReplaceSource()
    {
        vi.Paste(new string('x', 131073));
        var old = Pane.Document.Text;
        int n = 0;
        vi.Assistant = (prompt, _, _, _) =>
        {
            n++;
            if (n == 1)
            {
                Assert.Contains("Excerpt [1,131073)", prompt);
                Assert.EndsWith(new string('x', 131072), prompt);
            }
            else Assert.EndsWith("\nxx", prompt);
            throw new IOException("offline");
        };
        vi.Type(':');
        vi.Paste("ai " + new string('x', 8193));
        await Run("\n");
        Assert.Contains("exceeds", vi.Message);
        Assert.Equal(0, n);
        await Run(":ai explain\n");
        Assert.Equal(1, n);
        await Run("gg0vl:ai explain\n");
        Assert.Equal(2, n);
        Assert.Contains("offline", vi.Message);
        Assert.Same(old, Pane.Document.Text);
        Assert.Single(vi.Panes.All);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
