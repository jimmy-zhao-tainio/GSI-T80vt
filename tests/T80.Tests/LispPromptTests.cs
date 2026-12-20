using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class LispPromptTests : IDisposable
{
    private readonly TerminalCanvas canvas = new(new Size(656, 400), 1);
    private readonly LispDesk desk;
    private readonly LispPrompt prompt;
    private string clipboard = "";

    public LispPromptTests()
    {
        desk = new LispDesk(canvas.Transcript, canvas.Reflow);
        prompt = canvas.Prompt = new LispPrompt(desk.Image, canvas.Transcript, canvas.Reflow, () => clipboard);
    }

    private async Task<Result> Submit(string text = "")
    {
        prompt.Insert(text);
        Assert.True(prompt.Key(Keys.Enter));
        await prompt.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.False(prompt.Busy);
        return canvas.Transcript.Placements.Last().Tile.Result!;
    }

    [Fact]
    public async Task PasteIsLiteralUntilEnterAndUsesTheWindowsImageAndShellDirectory()
    {
        var root = Directory.CreateTempSubdirectory("T80 prompt [one] ");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "local.txt"), "42");
            canvas.Screen.Feed("PS> draft");
            desk.Editor.Buffer.Insert("unsaved");
            var defaults = await desk.Image.Ask(new("eval", "*default-pathname-defaults*"));
            clipboard = "(defparameter *probe* 0)\r\n(incf *probe*)\r\n";
            prompt.Paste(root.FullName);
            Assert.True(prompt.Active);
            Assert.Empty(canvas.Transcript.Placements);
            Assert.Equal("(defparameter *probe* 0)\n(incf *probe*)\n", prompt.Input.Buffer.Text);
            Assert.Equal("1", (await Submit()).Value.Trim());
            Assert.Null(canvas.Transcript.Focus);
            Assert.Equal("42", (await Submit("(with-open-file (f \"local.txt\") (read f))")).Value.Trim());
            prompt.Key(Keys.Escape);
            Assert.False(prompt.Active);
            Assert.Equal("unsaved", desk.Editor.Buffer.Text);
            Assert.Equal(9, canvas.Screen.CursorX);
            Assert.Equal("PS> draft", string.Concat(canvas.Screen.GetLine(0).Take(9).Select(c => c.Text)));
            Assert.Equal(defaults.Value, (await desk.Image.Ask(new("eval", "*default-pathname-defaults*"))).Value);
            Assert.Equal("2", (await desk.Image.Ask(new("eval", "(incf *probe*)"))).Value.Trim());
            prompt.Open(root.FullName);
            Assert.Equal("3", (await Submit("(incf *probe*)")).Value.Trim());
            await Submit("(bind-editor :f2 (lambda (s) (concatenate 'string \"(1+ \" s \")\")))");
            prompt.Key(Keys.Escape);
            desk.Toggle();
            desk.Editor.Buffer.Select(0, "unsaved".Length);
            Assert.True(desk.Key(Keys.F2));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (desk.Busy) await Task.Delay(20, timeout.Token);
            Assert.Equal("(1+ unsaved)", desk.Editor.Buffer.Selected);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task IncompleteFormsContinueAndReaderErrorsRemainEditable()
    {
        prompt.Open(Path.GetTempPath());
        clipboard = "(+ 1 ; )";
        prompt.Key(Keys.Control | Keys.V);
        prompt.Key(Keys.Enter);
        Assert.Contains('\n', prompt.Input.Buffer.Text);
        Assert.Empty(canvas.Transcript.Placements);
        Assert.Equal("3", (await Submit("2)")).Value.Trim());
        prompt.Insert("(+ 2 3))");
        prompt.Key(Keys.Enter);
        Assert.Equal(7, prompt.Input.ErrorAt);
        Assert.Single(canvas.Transcript.Placements);
        prompt.Key(Keys.Delete);
        Assert.Equal("5", (await Submit()).Value.Trim());
        Assert.Contains("probe-error", (await Submit("(error \"probe-error\")")).Value);
        prompt.Insert("draft");
        prompt.Key(Keys.Up);
        Assert.Equal("(error \"probe-error\")", prompt.Input.Buffer.Text);
        prompt.Key(Keys.Down);
        Assert.Equal("draft", prompt.Input.Buffer.Text);
        prompt.Key(Keys.Control | Keys.C);
        Assert.Equal("", prompt.Input.Buffer.Text);
        Assert.Equal("1", (await Submit("(length (list #\\)))")).Value.Trim());
    }

    [Fact]
    public async Task GraphTakesFocusAndReturnsToTheSamePrompt()
    {
        static string Status(Result graph) => Assert.Single(Assert.Single(graph.Frame!.Children!,
            panel => panel.Kind == "inverse").Lines!);

        prompt.Open(Path.GetTempPath());
        var first = await Submit("(defparameter *signal* '(12 17 9 23 14 19))\n(graph *signal*)");
        Assert.Same(first, canvas.Transcript.Focus?.Result);
        await first.Send("HOME");
        Assert.Contains("X 0   Y 12", Status(first));
        await first.Send("RIGHT");
        Assert.Contains("X 1   Y 17", Status(first));
        Assert.True(canvas.Transcript.TryLeaveViewer(Keys.Q));
        Assert.True(prompt.Active);
        var second = await Submit("(graph (reverse *signal*))");
        await second.Send("HOME");
        Assert.Contains("X 0   Y 19", Status(second));
        Assert.True(canvas.Transcript.TryLeaveViewer(Keys.Escape));
        Assert.True(prompt.Active);
    }

    [Fact]
    public async Task LongPasteCanBeReviewedBeforeSubmissionAndLeavesTheAnswerVisible()
    {
        prompt.Open(Path.GetTempPath(), "(progn\n" + new string('\n', 60) + "42)");
        using var bitmap = new Bitmap(656, 400);
        using var g = Graphics.FromImage(bitmap);
        canvas.Paint(g, true);
        Assert.True(prompt.Scrollable);
        Assert.True(canvas.Area.Contains(prompt.Bounds));
        prompt.Input.Scroll(-100);
        canvas.Paint(g, true);
        prompt.Input.Pick(new Point(prompt.Bounds.Left + 4 * canvas.Font.CellWidth, prompt.Bounds.Top), false);
        Assert.Equal(0, prompt.Input.Buffer.Caret);
        Assert.Empty(canvas.Transcript.Placements);
        Assert.Equal("42", (await Submit()).Value.Trim());
        canvas.Paint(g, true);
        var area = Assert.Single(canvas.Transcript.Placements).Body;
        Assert.Contains(Enumerable.Range(area.Bottom - canvas.Font.CellHeight, canvas.Font.CellHeight),
            y => Enumerable.Range(area.Left, canvas.Font.CellWidth).Any(x => bitmap.GetPixel(x, y).R == 255));
    }

    [Fact]
    public void MultilineInputStaysInViewWithoutChangingTheTerminal()
    {
        canvas.Screen.Feed(new string('\n', canvas.Screen.Rows - 1) + "PS> ");
        int row = canvas.Screen.CursorY;
        prompt.Open(Path.GetTempPath(), "(list 1\r\n      2\r\n      3)");
        using var bitmap = new Bitmap(656, 400);
        using var g = Graphics.FromImage(bitmap);
        canvas.Paint(g, true);
        Assert.Equal(3 * canvas.Font.CellHeight, prompt.Bounds.Height);
        Assert.True(canvas.Area.Contains(prompt.Bounds));
        Assert.True(canvas.CaretBounds.IsEmpty);
        prompt.Key(Keys.Escape);
        canvas.Paint(g, true);
        Assert.False(canvas.CaretBounds.IsEmpty);
        Assert.Equal(row, canvas.Screen.CursorY);
        Assert.Equal(4, canvas.Screen.CursorX);
    }

    public void Dispose()
    {
        canvas.Dispose();
        desk.Dispose();
    }
}
