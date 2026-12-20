using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViCellTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private readonly VgaSurface font = new(new(1120, 608), 1);
    private ViPane Pane => vi.Panes.Current;
    private Document Doc => Pane.Document;

    public ViCellTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
        vi.DisplayResult = _ => throw new InvalidOperationException("Cell reached transcript");
    }

    private void Paint(int width = 140, int height = 38)
    {
        font.Clear();
        vi.Draw(font, new(0, 0, width * 8, height * 16), true);
    }

    private void Feed(string input)
    {
        foreach (char c in input)
            if (c == '\n') vi.Key(Keys.Enter);
            else if (c == '\e') vi.Key(Keys.Escape);
            else vi.Type(c);
    }

    private async Task Wait()
    {
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(vi.Message);
        Paint();
    }

    [Fact]
    public async Task OscillatorSampleRunsInPlaceAndReceivesKeysAndMouseEvents()
    {
        vi.Open(Path.Combine(AppContext.BaseDirectory, "samples", "Beats.md"));
        Assert.Null(vi.Message);
        var original = Doc.Text;
        var source = Pane;
        Paint();
        vi.Key(Keys.F5);
        Assert.Contains("No complete", vi.Message);
        Assert.Single(vi.Panes.All);
        Assert.False(Doc.HasCells);
        Feed("/(graph\n");
        vi.Key(Keys.F5);
        await Wait();
        Assert.Same(source, Pane);
        var preview = vi.Panes.All[1];
        Assert.True(preview.Markdown);
        var slot = Assert.IsType<MdSlot>(preview.CellSlot(Pane.Caret));
        var result = Assert.IsType<Result>(Doc.Cell(slot.Fence));
        string Reading() => result.Frame!.Children![1].Lines![0];
        Assert.Contains("15.00 Hz", Reading());
        Assert.Contains("201/401", Reading());
        vi.Key(Keys.F6);
        Assert.Same(preview, Pane);
        Assert.True(Pane.InCell);
        vi.Key(Keys.Right);
        await Wait();
        Assert.Contains("202/401", Reading());
        Feed("q");
        Assert.Same(source, Pane);
        Assert.False(preview.InCell);
        var area = preview.CellArea(slot);
        vi.Pick(new(area.Left + area.Width / 4, area.Top + area.Height / 2));
        await Wait();
        Assert.True(Pane.InCell);
        Assert.DoesNotContain("202/401", Reading());
        vi.Key(Keys.Escape);
        Assert.False(Pane.InCell);
        Assert.True(Pane.Markdown);
        Feed("\n");
        Assert.True(Pane.InCell);
        Feed("q:cell!\n");
        Paint();
        Assert.True(result.Released);
        Assert.False(Doc.HasCells);
        Assert.Same(original, Doc.Text);
        Assert.False(Doc.Dirty);
        Assert.True(vi.Visible);
    }

    [Fact]
    public async Task OnlyTheRequestedBlockRunsEvenAcrossReflowAndEdits()
    {
        const string block = "```lisp\n(defvar *hits* 0)\n(incf *hits*)\n```";
        const string text = "# Source\n\n" + block + "\n\n" + block + "\n\n```cl\n(error \"stop here\")\n```";
        vi.Paste(text);
        var doc = Doc;
        Feed("gg:mdsplit\n");
        Paint();
        var preview = Pane;
        Assert.False(doc.HasCells);
        Feed("/incf\n");
        vi.Key(Keys.F5);
        await Wait();
        int at = text.IndexOf("incf", StringComparison.Ordinal);
        int other = text.LastIndexOf("incf", StringComparison.Ordinal);
        Result Value(int position) => doc.Cell(preview.CellSlot(position)!.Fence)!;
        var first = Value(at);
        Assert.Equal("1", first.Value);
        Assert.Null(preview.CellSlot(other));
        Paint(86, 11);
        Paint();
        Assert.Same(first, Value(at));
        Feed(":cell\n");
        await Wait();
        Assert.True(first.Released);
        Assert.Equal("2", Value(at).Value);
        vi.Panes.Activate(vi.Panes.All[0]);
        Pane.Caret = other;
        vi.Key(Keys.F5);
        await Wait();
        var second = Value(other);
        Assert.Equal("3", second.Value);
        Assert.Equal(2, vi.Panes.All.Count);
        doc.Replace(0, 0, "Intro\n\n", 0, 0);
        Paint();
        Assert.Same(second, Value(other + 7));
        var earlier = Value(at + 7);
        doc.Replace(at + 7, 4, "decf", 0, 0);
        Paint();
        Assert.True(earlier.Released);
        Assert.Null(preview.CellSlot(at + 7));
        Assert.Same(second, Value(other + 7));
        doc.Undo();
        Paint();
        Assert.Null(preview.CellSlot(at + 7));
        Assert.Equal("3", (await image.Ask(new("eval", "*hits*"))).Value);
        Feed("G:cell\n");
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Contains("stop here", vi.Message);
        Assert.Same(second, Value(other + 7));
        image.Reset();
        Paint();
        Assert.True(second.Released);
        Assert.False(doc.HasCells);
    }

    [Fact]
    public async Task LateReplyCannotReplaceEditedCode()
    {
        vi.Paste("```lisp\n(sleep 0.1)\n(text \"stale\")\n```");
        Feed("gg:cell\n");
        Doc.Replace(10, 1, "X", 0, 0);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Contains("discarded after edit", vi.Message);
        Paint();
        Assert.False(Doc.HasCells);
        Assert.True(vi.Visible);
    }

    [Fact]
    public async Task InlineOutputClipsToThePreviewAndLeavesNoSavedResults()
    {
        const string text = "Preamble\n\n```cl\n(inverse 1 2 3 4 5 6 7 8 9 10)\n```\n\nEpilogue";
        vi.Paste(text);
        Feed("gg:split\n:md\n/inverse\n");
        vi.Key(Keys.F5);
        await Wait();
        var preview = Pane;
        int offset = text.IndexOf("inverse", StringComparison.Ordinal);
        var slot = Assert.IsType<MdSlot>(preview.CellSlot(offset));
        var result = Assert.IsType<Result>(Doc.Cell(slot.Fence));
        Assert.Equal(10, slot.Height);
        Paint(80, 14);
        preview.Scroll(4);
        Paint(80, 14);
        var full = preview.CellArea(slot);
        Assert.True(full.Top < preview.Bounds.Top);
        Assert.True(full.Bottom > preview.Bounds.Bottom);
        using var bitmap = new Bitmap(1120, 608);
        using (var g = Graphics.FromImage(bitmap)) font.Present(g);
        int x = full.Left + full.Width / 2;
        Assert.Equal(VgaSurface.White, bitmap.GetPixel(x, preview.Bounds.Top).ToArgb());
        Assert.NotEqual(VgaSurface.White, bitmap.GetPixel(x, preview.Bounds.Top - 1).ToArgb());
        var folder = Directory.CreateTempSubdirectory("t80-live-");
        try
        {
            string path = Path.Combine(folder.FullName, "copy.md");
            Doc.Save(path);
            var saved = Document.Open(path);
            Assert.Equal(text, saved.Text.ToString());
            Assert.False(saved.HasCells);
            Feed(":qa\n");
            Assert.True(result.Released);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task InlineNetworkKeepsItsOwnDragAndWheelCoordinates()
    {
        vi.Paste("```lisp\n(network '((:id 1) (:id 2)) '((1 2)))\n```");
        Feed("gg");
        vi.Key(Keys.F5);
        await Wait();
        var preview = vi.Panes.All[1];
        var slot = Assert.IsType<MdSlot>(preview.CellSlot(0));
        var area = preview.CellArea(slot);
        var point = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        vi.Pick(point, pan: true);
        Assert.True(vi.DraggingCell);
        vi.DragCell(new(point.X + 15, point.Y - 12));
        vi.ReleaseCell();
        Assert.False(vi.DraggingCell);
        Assert.True(vi.CellWheel(point, -120, () => throw new Exception("Network wheel fell through")));
        Assert.False(vi.CellWheel(new(0, 0), 120, () => 1));
        Feed("2");
        Paint();
        Assert.True(vi.PlotAnimating);
        Feed("q");
        Assert.False(Pane.InCell);
        Assert.True(Pane.Markdown);
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        font.Dispose();
    }
}
