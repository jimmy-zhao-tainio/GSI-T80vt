using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

// Substitute only the remote operator. These callbacks drive the actual
// pane tree, Vi command parser, key map and window's Lisp worker.
public sealed class ViAiEditorTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;
    private string Body => Pane.Document.Text.ToString();

    public ViAiEditorTests()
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

    private async Task Ask(string question)
    {
        Feed(":ai " + question + "\n");
        await vi.AiPending.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task SplitAndEnterMdModeProducesTheLivePreviewWithoutAnAnswerPane()
    {
        const string question = "could you please split and enter md mode";
        vi.Paste("# Station\n\n**unpublished**");
        var source = Pane;
        var original = source.Document.Text;
        vi.Assistant = async (prompt, _, editor, token) =>
        {
            Assert.Contains(question, prompt);
            Assert.Contains("mdsplit", await editor("commands", "", token));
            Assert.Single(vi.Panes.All);
            await editor("ex", "mdsplit", token);
            Assert.NotSame(source, Pane);
            Assert.True(Pane.Markdown);
            Assert.Contains("markdown", await editor("state", "", token), StringComparison.OrdinalIgnoreCase);
            return "Done";
        };
        await Ask(question);
        Assert.Null(vi.Message);
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.Same(source, vi.Panes.All[0]);
        Assert.Same(Pane, vi.Panes.All[1]);
        Assert.True(Pane.Bounds.Left >= source.Bounds.Right);
        Assert.False(source.Markdown);
        Assert.True(Pane.Markdown);
        Assert.Same(source.Document, Pane.Document);
        Assert.Same(original, Pane.Document.Text);
    }

    [Fact]
    public async Task PaneNavigationAndWrapAreVisibleToTheNextCall()
    {
        vi.Paste("one\ntwo\nthree");
        var source = Pane;
        vi.Assistant = async (_, _, editor, token) =>
        {
            await editor("ex", ":mdsplit", token);
            var preview = Pane;
            await editor("keys", "<C-w>h", token);
            Assert.Same(source, Pane);
            await editor("ex", "set wrap", token);
            await editor("keys", "gg0j", token);
            Assert.Equal(4, source.Caret);
            Assert.True(source.SoftWrap);
            Assert.False(preview.SoftWrap);
            await editor("focus", "2", token);
            Assert.Same(preview, Pane);
            Assert.True(Pane.Markdown);
            return "Done";
        };
        await Ask("Wrap the left pane and leave focus on the preview");
        Assert.Equal(2, vi.Panes.All.Count);
        Assert.Same(vi.Panes.All[1], Pane);
        Assert.True(Pane.Markdown);
        Assert.Equal(4, source.Caret);
    }

    [Fact]
    public async Task LispAfterFocusUsesTheNewDocumentAndStagesEditsThere()
    {
        vi.Paste("left\nline");
        var left = Pane;
        Feed(":vnew\n");
        vi.Paste("right");
        var right = Pane;
        vi.Assistant = async (_, eval, editor, token) =>
        {
            await editor("focus", "1", token);
            await editor("keys", "gg0j", token);
            Assert.Same(left, Pane);
            Assert.Equal(left.Document.Id.ToString(), await eval("(vi-buffer-id)", token));
            Assert.Equal("5", await eval("(vi-point)", token));
            await eval("""(vi-insert "new ")""", token);
            Assert.Equal("left\nline", Body);
            Assert.Equal("\"new line\"", await eval("(vi-substring (vi-line-beginning) (vi-line-end))", token));
            return "Edited";
        };
        await Ask("Insert a word on the second line of the first pane");
        Assert.Same(left, Pane);
        Assert.Equal("left\nnew line", Body);
        Assert.Equal("right", right.Document.Text.ToString());
        Feed("u");
        Assert.Equal("left\nline", Body);
    }

    [Fact]
    public async Task ReadOnlyToolCallsStillAllowAnAnswer()
    {
        vi.Paste("the source");
        vi.Assistant = async (_, _, editor, token) =>
        {
            Assert.NotEmpty(await editor("state", "", token));
            Assert.Contains("mdsplit", await editor("commands", "", token));
            return "Try the Markdown split.";
        };
        await Ask("How can I see two views?");
        Assert.True(Pane.Document.IsAnswer);
        Assert.Equal("Try the Markdown split.", Body);
        Feed("q");
        Assert.Equal("the source", Body);
    }

    [Fact]
    public async Task APreviewUsesPriorLispEditsExactlyOnceAndRejectsFurtherWrites()
    {
        vi.Paste("Title");
        Feed("gg0");
        var source = Pane;
        vi.Assistant = async (_, eval, editor, token) =>
        {
            await eval("""(vi-insert "# ")""", token);
            Assert.Equal("Title", Body);
            await editor("ex", "mdsplit", token);
            Assert.True(Pane.Markdown);
            Assert.Equal("# Title", Body);
            Assert.Equal("\"# Title\"", await eval("(vi-buffer-string)", token));
            await Assert.ThrowsAsync<IOException>(() => eval("""(vi-insert "ignored")""", token));
            return "Done";
        };
        await Ask("Add heading markup and open a preview");
        Assert.Equal("# Title", Body);
        Assert.True(Pane.Markdown);
        Feed(":q\nu");
        Assert.Same(source, Pane);
        Assert.Equal("Title", Body);
    }

    [Fact]
    public async Task LoadedLispCommandsRunToCompletionAcrossToolCalls()
    {
        vi.Paste("List\n- [ ] One\n- [ ] Two");
        Feed("gg0:runtime vi-tasks\n");
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(vi.Message);
        vi.Assistant = async (_, _, editor, token) =>
        {
            Assert.Contains("next-task", await editor("commands", "", token));
            await editor("ex", "next-task", token);
            Assert.Equal(8, Pane.Caret);
            await editor("keys", "gt", token);
            Assert.Equal("List\n- [x] One\n- [ ] Two", Body);
            Assert.Equal("TODO 1/2", Pane.Document.Status);
            return "Done";
        };
        await Ask("Complete the first task");
        Assert.Single(vi.Panes.All);
        Assert.Equal("List\n- [x] One\n- [ ] Two", Body);
        Feed("u");
        Assert.Equal("List\n- [ ] One\n- [ ] Two", Body);
    }

    [Fact]
    public async Task InvalidAndRecursiveRequestsAreRejectedWithoutMovingFocus()
    {
        vi.Paste("unchanged");
        var source = Pane;
        int calls = 0;
        vi.Assistant = async (_, _, editor, token) =>
        {
            Assert.Equal(1, ++calls);
            await Assert.ThrowsAsync<IOException>(() => editor("unknown", "", token));
            await Assert.ThrowsAsync<IOException>(() => editor("focus", "0", token));
            await Assert.ThrowsAsync<IOException>(() => editor("focus", "2", token));
            await Assert.ThrowsAsync<IOException>(() => editor("ex", "unknown-command", token));
            await Assert.ThrowsAsync<IOException>(() => editor("ex", ":ai recurse", token));
            Assert.Same(source, Assert.Single(vi.Panes.All));
            Assert.Equal("unchanged", Body);
            await editor("ex", "set wrap", token);
            return "Recovered";
        };
        await Ask("Check errors");
        Assert.Equal(1, calls);
        Assert.True(source.SoftWrap);
        Assert.Equal("unchanged", source.Document.Text.ToString());
    }

    [Fact]
    public async Task FurtherInputPreventsALateToolFromStealingFocus()
    {
        vi.Paste("manual");
        var source = Pane;
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool refused = false;
        vi.Assistant = async (_, _, editor, token) =>
        {
            await proceed.Task;
            await Assert.ThrowsAsync<IOException>(() => editor("ex", "mdsplit", token));
            refused = true;
            return "No change";
        };
        Feed(":ai split\n");
        Assert.False(vi.AiPending.IsCompleted);
        Feed("A!");
        proceed.SetResult();
        await vi.AiPending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(refused);
        Assert.Same(source, Assert.Single(vi.Panes.All));
        Assert.True(vi.Inserting);
        Assert.Equal("manual!", Body);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
