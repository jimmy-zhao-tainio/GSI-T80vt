using System.Text;
using System.Threading.Channels;
using T80.ConPty;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class LinkTests
{
    [Theory]
    [InlineData(Keys.Q, false)]
    [InlineData(Keys.Escape, true)]
    [InlineData(Keys.Q, true)]
    [InlineData(Keys.Escape, false)]
    public void ExitGestureOnlyBelongsToFocusedViewer(Keys key, bool inspect)
    {
        using var c = new TerminalCanvas(new(656, 416), 1);
        var flow = c.Transcript;
        Assert.False(flow.TryLeaveViewer(key));
        var gallery = flow.Insert(new(["part.stl"], inspect));
        flow.Select(gallery.Tiles[0], inspect);
        Assert.True(flow.TryLeaveViewer(key));
        Assert.False(flow.Inspecting);
        Assert.Null(flow.Focus);
        Assert.False(flow.TryLeaveViewer(key));
        c.Reflow();
        Assert.Same(gallery.Tiles[0], Assert.Single(flow.Placements).Tile);
    }

    [Fact]
    public void LinkUsesOriginalPathOnlyForItsExactColumnsAndSurvivesScroll()
    {
        using var c = new TerminalCanvas(new(656, 416), 1);
        var link = new ListingEntry(@"C:\old\☁name with spaces.stl", "☁name with spaces.stl", false);
        c.Screen.Feed(link.Label + "\r\n" + link.Label + "\r\n");
        c.Transcript.AttachLinks([link]);
        c.Reflow();
        Assert.Null(c.Transcript.LinkAt(new(8, 8)));
        Assert.Same(link, c.Transcript.LinkAt(new(8, 24)));
        Assert.Null(c.Transcript.LinkAt(new(8 + link.Label.Length * 8, 24)));
        c.Screen.Feed(new string('\n', 30));
        c.Reflow();
        c.Transcript.Seek(0);
        c.Reflow();
        Assert.Same(link, c.Transcript.LinkAt(new(8, 24)));
        c.Screen.Feed("\u001b[?1049h");
        c.Reflow();
        Assert.Null(c.Transcript.LinkAt(new(8, 24)));
    }

    [Fact]
    public void OverwrittenAndClearedRowsAreNotActionable()
    {
        using var c = new TerminalCanvas(new(656, 416), 1);
        c.Screen.Feed("samples\\\r\n");
        c.Transcript.AttachLinks([new ListingEntry(@"C:\samples", "samples\\", true)]);
        Assert.NotNull(c.Transcript.LinkAt(new(8, 8)));
        c.Screen.Feed("\x1b[Hdifferent");
        Assert.Null(c.Transcript.LinkAt(new(8, 8)));
        c.Screen.Feed("\x1b[3J\x1b[Hsamples\\");
        Assert.Null(c.Transcript.LinkAt(new(8, 8)));
    }

    [Fact]
    public async Task DirectoryNavigationRoundTripsLiteralNamesAndPreservesPipelines()
    {
        var temp = Directory.CreateTempSubdirectory("GSI-links-");
        try
        {
            var folder = temp.CreateSubdirectory("odd [x] ' & $ ☁");
            var file = Path.Combine(folder.FullName, "a b.txt");
            File.WriteAllText(file, "sample");
            var requests = Channel.CreateUnbounded<ViewRequest>();
            using var pipe = new ViewPipe(req => requests.Writer.TryWrite(req));
            var shell = Shell.PowerShell(pipe.Name, noProfile: true);
            string boot = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));
            boot += "\r\nSet-PSReadLineOption -HistorySaveStyle SaveNothing -ErrorAction Stop\r\n" +
                "if ((Get-PSReadLineOption).HistorySaveStyle -ne 'SaveNothing') { exit 7 }\r\n";
            shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(boot));
            using var session = PtySession.Start(shell.Executable, shell.Arguments, temp.FullName, 100, 26);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var screen = new Screen.TerminalScreen(100, 26, vgaCells: true);
            var promptChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var log = new StringBuilder();
            var drain = Task.Run(() =>
            {
                using var output = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
                char[] buf = new char[1024];
                int n;
                while ((n = output.Read(buf)) != 0)
                {
                    screen.Feed(buf.AsSpan(0, n));
                    pipe.AfterOutput(screen);
                    log.Append(buf, 0, n);
                    var row = screen.GetLine(screen.TopLine + screen.CursorY);
                    if (string.Concat(row.Select(cell => cell.Text)).Contains(folder.Name + ">"))
                        promptChanged.TrySetResult();
                }
            });
            async Task Ready()
            {
                while (!pipe.Reading) await Task.Delay(20, timeout.Token);
            }
            void Send(string value) => session.Write(Encoding.UTF8.GetBytes(value));
            await Ready();
            Send("dir\r");
            var first = await requests.Reader.ReadAsync(timeout.Token);
            var directory = Assert.Single(first.Entries!);
            Assert.True(directory.Directory);
            Assert.Equal(folder.FullName, directory.Path);
            await Ready();
            Assert.True(pipe.Navigate(directory.Path));
            Send(KeyEncoder.Encode(Keys.Control | Keys.Shift | Keys.F12, false)!);
            try { await promptChanged.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new Exception(log.ToString().Replace('\u001b', '@')); }
            Send("ls\r");
            var second = await requests.Reader.ReadAsync(timeout.Token);
            var entry = Assert.Single(second.Entries!);
            Assert.False(entry.Directory);
            Assert.Equal(file, entry.Path);
            await Ready();
            Send("Get-ChildItem *.txt | view\r");
            var gallery = await requests.Reader.ReadAsync(timeout.Token);
            Assert.Null(gallery.Entries);
            Assert.Equal(file, Assert.Single(gallery.Paths));
            await Ready();
            Send("exit 0\r");
            await Task.WhenAll(drain, session.ExitCode).WaitAsync(timeout.Token);
            Assert.Equal(0, await session.ExitCode);
        }
        finally
        {
            for (int i = 0; ; i++)
            {
                try { temp.Delete(true); break; }
                catch (IOException) when (i < 10) { await Task.Delay(50); }
            }
        }
    }
}
