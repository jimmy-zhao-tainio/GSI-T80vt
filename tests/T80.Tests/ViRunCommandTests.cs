using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViRunCommandTests
{
    [Fact]
    public async Task InvokedTasksSharePointAndEditsAndAreOneUndo()
    {
        using var image = new LispSession();
        using var vi = new ViDesk(image, () => { });
        vi.Open();
        var pane = vi.Panes.Current;
        const string original = "List\n- [ ] One\n- [ ] Two";
        vi.Paste(original);
        async Task Run(string line)
        {
            foreach (char c in line) vi.Type(c);
            vi.Key(Keys.Enter);
            await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        }

        await Run("gg0:runtime vi-tasks");
        Assert.Null(vi.Message);
        await Run(""":eval (dotimes (i 2) (vi-run-command "next-task") (vi-run-command "task"))""");
        Assert.Equal("TODO 2/2", pane.Document.Status);
        Assert.Equal("List\n- [x] One\n- [x] Two", pane.Document.Text.ToString());
        Assert.Equal(18, pane.Caret);
        vi.Type('u');
        Assert.Equal(original, pane.Document.Text.ToString());
        Assert.Equal(0, pane.Caret);
        Assert.Null(pane.Document.Status);

        await Run(""":eval (vi-run-command "next-task") (vi-run-command "task") (vi-run-command "missing")""");
        Assert.Contains("Unknown Vi command", vi.Message);
        Assert.Equal(original, pane.Document.Text.ToString());
        Assert.Equal(0, pane.Caret);
        Assert.Null(pane.Document.Status);
    }

    [Fact]
    public async Task OnlyLiveInteractiveBindingsRunAndInheritTheInvocation()
    {
        using var image = new LispSession();
        var context = new ViContext("one two", 1, null, 2, 4, 7, true, 3, "arg", false, false);
        Task<Reply> Ask(string source) => image.Ask(new Request("eval", source, Editor: context));
        const string run = """(vi-run-command "report")""";
        var answer = await Ask("""
            (vi-command "report" (vi-interactive (lambda () (list (vi-point) (vi-region-string) (vi-count) (vi-argument)))))
            """ + "\n" + run);
        Assert.Null(answer.Error);
        Assert.Equal("(2 \"two\" 3 \"arg\")", answer.Value);
        Assert.Contains("active Vi invocation", (await image.Ask(new Request("eval", run))).Error);
        Assert.Contains("interactive", (await Ask("""(vi-run-command "w")""")).Error);
        Assert.Contains("interactive", (await Ask("(vi-command \"report\" #'string-upcase) " + run)).Error);
        Assert.Contains("Unknown Vi command", (await Ask("(vi-command \"report\" nil) " + run)).Error);
    }
}
