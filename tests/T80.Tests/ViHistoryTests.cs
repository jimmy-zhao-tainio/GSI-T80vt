using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViHistoryTests
{
    private static void Feed(ViDesk desk, string keys)
    {
        foreach (var ch in keys)
            if (ch is '\n' or '\e') desk.Key(ch == '\n' ? Keys.Enter : Keys.Escape);
            else desk.Type(ch);
    }

    private static async Task OpenList(ViDesk desk, string keys)
    {
        int count = desk.Panes.All.Count;
        Feed(desk, keys);
        await desk.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(desk.Message);
        Assert.Equal(count + 1, desk.Panes.All.Count);
    }

    [Fact]
    public void RepeatUsesOnlyASubmittedCommandAndLeavesMacroRegistersAlone()
    {
        using var image = new LispSession();
        using var desk = new ViDesk(image, () => { });
        desk.Open();
        var pane = desk.Panes.Current;
        Feed(desk, ":set wrap!\n:set nowrap\e@:");
        Assert.False(pane.SoftWrap);
        Feed(desk, "2@:");
        Assert.False(pane.SoftWrap);
        Feed(desk, "qa:set wrap\nq:set nowrap\n@a");
        Assert.True(pane.SoftWrap);
        Feed(desk, ":set nowrap\n@@");
        Assert.True(pane.SoftWrap);
    }

    [Fact]
    public async Task EditAndRunInTheOriginOrCancelWithoutChangingItsDocument()
    {
        using var image = new LispSession();
        using var desk = new ViDesk(image, () => { });
        desk.Open();
        await OpenList(desk, "q:");
        Assert.Equal("", desk.Panes.Current.Document.Text.ToString());
        Feed(desk, "ivsplit\e\n:set nowrap\n:set wrap\n");
        var origin = desk.Panes.Current;
        var source = origin.Document;
        await OpenList(desk, "q:");
        Assert.Equal("vsplit\nset nowrap\nset wrap", desk.Panes.Current.Document.Text.ToString());
        Feed(desk, "A!\e\n");
        Assert.Same(origin, desk.Panes.Current);
        Assert.False(origin.SoftWrap);
        Assert.False(desk.Panes.All[0].SoftWrap);
        Assert.False(desk.Dirty);
        Feed(desk, "@:");
        Assert.True(origin.SoftWrap);
        await OpenList(desk, ":history : set\n");
        Assert.Equal("set nowrap\nset wrap\nset wrap!", desk.Panes.Current.Document.Text.ToString());
        Feed(desk, ":w history.txt\n");
        Assert.Contains("unavailable", desk.Message);
        Feed(desk, "ggdd");
        Assert.False(desk.Dirty);
        Feed(desk, ":q\n");
        Assert.Same(origin, desk.Panes.Current);
        Assert.Same(source, origin.Document);
        Assert.Equal(0, source.Revision);
        await OpenList(desk, "q:");
        Feed(desk, "/nowrap\n\n");
        Assert.Same(origin, desk.Panes.Current);
        Assert.False(origin.SoftWrap);
        Assert.Equal(2, desk.Panes.All.Count);
    }

    [Fact]
    public async Task SearchWindowUsesTheLiveLispDefinitionAndNeverReadsSearchesAsCode()
    {
        using var image = new LispSession();
        using var desk = new ViDesk(image, () => { });
        desk.Open();
        desk.Paste("a blue red blue");
        Feed(desk, "0/blue\n/red\n/#.(error \"must not run\")\n");
        await OpenList(desk, "q/");
        Assert.Equal("blue\nred\n#.(error \"must not run\")", desk.Panes.Current.Document.Text.ToString());
        Feed(desk, "gg\n");
        Assert.Equal(11, desk.Panes.Current.Caret);
        var reply = await image.Ask(new("prompt", """
            (defun vi-history-window (kind prefix)
              (declare (ignore prefix))
              (vi-history kind :prefix "bl" :limit 1))
            """, Directory: Path.GetTempPath()));
        Assert.Null(reply.Error);
        await OpenList(desk, "q?");
        Assert.Equal("blue", desk.Panes.Current.Document.Text.ToString());
        Feed(desk, "\n");
        Assert.Equal(2, desk.Panes.Current.Caret);
        await OpenList(desk, ":history /\n");
        Feed(desk, "ccred\e\n");
        Assert.Equal(7, desk.Panes.Current.Caret);
        Assert.Equal("a blue red blue", desk.Panes.Current.Document.Text.ToString());
        Assert.Equal("\"red\"", (await image.Ask(new("eval", "(car (last (vi-history :search)))"))).Value);
    }

    [Fact]
    public void FreshWindowsRecallBothListsWithoutExecutingStoredCommands()
    {
        var folder = Directory.CreateTempSubdirectory("t80 history ");
        try
        {
            ViHistoryStore Store() => new(Path.Combine(folder.FullName, "history"));
            using (var first = new LispSession())
            using (var desk = new ViDesk(first, () => { }, Store))
            {
                desk.Open();
                Feed(desk, ":set wrap\n/blue\n: set ic\n/ignored\e");
            }
            Assert.Equal(["set wrap"], Store().Load().Commands);
            using (var second = new LispSession())
            using (var desk = new ViDesk(second, () => { }, Store))
            {
                desk.Open();
                Assert.False(desk.Panes.Current.SoftWrap);
                Feed(desk, "@:");
                Assert.Contains("No previous", desk.Message);
                Feed(desk, ":se");
                desk.Key(Keys.Up);
                desk.Key(Keys.Enter);
                Assert.True(desk.Panes.Current.SoftWrap);
                desk.Paste("blue red blue");
                Feed(desk, "0?");
                desk.Key(Keys.Up);
                desk.Key(Keys.Enter);
                Assert.Equal(9, desk.Panes.Current.Caret);
                Feed(desk, ":history! /\n");
                Assert.Empty(second.History!.Searches);
                Assert.NotEmpty(second.History.Commands);
                Feed(desk, ":history!\n");
                Assert.Empty(second.History.Commands);
            }
            var saved = Store().Load();
            Assert.Empty(saved.Commands);
            Assert.Empty(saved.Searches);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task EscapeWhileTheWorkerStartsNeverReopensTheWindow()
    {
        using var image = new LispSession();
        using var desk = new ViDesk(image, () => { });
        desk.Open();
        Feed(desk, ":set wrap\nq:\e");
        await desk.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Single(desk.Panes.All);
        Assert.True(desk.Panes.Current.SoftWrap);
    }
}
