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
    public async Task ListingClicksStageEditableLiteralCommandsAndLeaveDraftsAndPipelinesAlone()
    {
        var temp = Directory.CreateTempSubdirectory("GSI-links-");
        try
        {
            var root = temp.CreateSubdirectory("root");
            var empty = root.CreateSubdirectory("empty");
            var folder = root.CreateSubdirectory("odd [x] ' & $ ☁");
            var file = Path.Combine(folder.FullName, "a ' ; $(1+2) ’ [x].txt");
            File.WriteAllText(file, "sample");
            using var canvas = new TerminalCanvas(new(816, 432), 1);
            var screen = canvas.Screen;
            ListingEntry? firstHit = null;
            var requests = Channel.CreateUnbounded<ViewRequest>();
            using var pipe = new ViewPipe(req =>
            {
                if (req.Entries is { } rows)
                {
                    // Resolve the second dot on the actual PowerShell output.
                    canvas.Transcript.AttachLinks(rows);
                    canvas.Reflow();
                    long first = screen.TopLine + screen.CursorY - rows.Length;
                    var row = canvas.Transcript.Lines.FirstOrDefault(l => l.Index == first);
                    firstHit = canvas.Transcript.LinkAt(new(canvas.Area.Left + canvas.Font.CellWidth, row.Y));
                }
                requests.Writer.TryWrite(req);
            });
            var shell = Shell.PowerShell(pipe.Name, noProfile: true);
            string boot = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));
            // Inspect the actual line editor without accepting the line. The
            // probe lives outside the listed tree and publishes atomically.
            boot += """

                Set-PSReadLineOption -HistorySaveStyle SaveNothing -ErrorAction Stop
                if ((Get-PSReadLineOption).HistorySaveStyle -ne 'SaveNothing') { exit 7 }
                $global:Probe = Join-Path (Split-Path -Parent $PWD.Path) 'probe'
                Set-PSReadLineKeyHandler -Chord Ctrl+Shift+F11 -ScriptBlock {
                    $line = ''
                    $cursor = 0
                    [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
                    [IO.File]::WriteAllLines("$global:Probe.tmp", [string[]]@($PWD.Path, $cursor, $line))
                    [IO.File]::Move("$global:Probe.tmp", $global:Probe)
                }
                """;
            shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(boot));
            using var session = PtySession.Start(shell.Executable, shell.Arguments, root.FullName, screen.Columns, screen.Rows);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var drain = Task.Run(() =>
            {
                using var output = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
                char[] buf = new char[1024];
                int n;
                while ((n = output.Read(buf)) != 0)
                {
                    screen.Feed(buf.AsSpan(0, n));
                    pipe.AfterOutput(screen);
                }
            });
            async Task Ready()
            {
                while (!pipe.Reading) await Task.Delay(20, timeout.Token);
            }
            void Send(string value) => session.Write(Encoding.UTF8.GetBytes(value));
            string click = KeyEncoder.Encode(Keys.Control | Keys.Shift | Keys.F12, false)!;
            void Click(ListingEntry entry)
            {
                Assert.True(pipe.Navigate(entry));
                Send(click);
            }
            async Task<ListingEntry[]> Listing(string command, DirectoryInfo cwd, int children)
            {
                Send(command + "\r");
                var response = await requests.Reader.ReadAsync(timeout.Token);
                var rows = Assert.IsType<ListingEntry[]>(response.Entries);
                Assert.Equal(children + 1, rows.Length);
                Assert.Equal("..", rows[0].Label);
                Assert.True(rows[0].Directory);
                Assert.Equal(cwd.Parent!.FullName, rows[0].Path);
                Assert.Same(rows[0], firstHit);
                await Ready();
                return rows;
            }
            static string Literal(string path) => "'" + path.Replace("'", "''").Replace("’", "’’") + "'";
            async Task CheckPrompt(string cwd, string line, int? cursor = null)
            {
                string probe = Path.Combine(temp.FullName, "probe");
                Send(KeyEncoder.Encode(Keys.Control | Keys.Shift | Keys.F11, false)!);
                while (!File.Exists(probe)) await Task.Delay(20, timeout.Token);
                string[] snapshot = File.ReadAllLines(probe);
                File.Delete(probe);
                Assert.Equal(new[] { cwd, (cursor ?? line.Length).ToString(), line }, snapshot);
                Assert.True(pipe.Reading);
                Assert.False(requests.Reader.TryPeek(out _));
            }
            await Ready();
            var first = await Listing("dir", root, 2);
            var directory = Assert.Single(first, item => item.Path == folder.FullName);
            Assert.True(directory.Directory);
            Assert.False(pipe.Navigate(directory with { Path = directory.Path + "\r" }));
            Click(directory);
            await CheckPrompt(root.FullName, "cd -LiteralPath " + Literal(directory.Path));
            Send(click); // A keypress with no queued click cannot submit a staged command.
            await CheckPrompt(root.FullName, "cd -LiteralPath " + Literal(directory.Path));
            var second = await Listing("\rls", folder, 1);
            var entry = second[1];
            Assert.False(entry.Directory);
            Assert.Equal(file, entry.Path);
            Send("draft" + KeyEncoder.Encode(Keys.Left, false));
            Click(entry);
            await CheckPrompt(folder.FullName, "draft", 4);
            Send(KeyEncoder.Encode(Keys.End, false) + new string('\x7f', 5) + click);
            await CheckPrompt(folder.FullName, "");
            Click(entry);
            await CheckPrompt(folder.FullName, "view " + Literal(file));
            Send(" -FullScreen");
            await CheckPrompt(folder.FullName, "view " + Literal(file) + " -FullScreen");
            Send("\r");
            var opened = await requests.Reader.ReadAsync(timeout.Token);
            Assert.True(opened.Inspect);
            Assert.Null(opened.Entries);
            Assert.Equal(file, Assert.Single(opened.Paths));
            await Ready();
            Send("Get-ChildItem *.txt | view\r");
            var gallery = await requests.Reader.ReadAsync(timeout.Token);
            Assert.Null(gallery.Entries);
            Assert.Equal(file, Assert.Single(gallery.Paths));
            await Ready();

            Click(second[0]);
            await CheckPrompt(folder.FullName, "cd ..");
            Send("\r");
            await CheckPrompt(root.FullName, "");
            Click(Assert.Single(first, item => item.Path == empty.FullName));
            await CheckPrompt(root.FullName, "cd empty");
            await Listing("\rls", empty, 0);
            await Listing("dir", empty, 0);

            // The parent of the original listing now differs from $PWD's parent.
            Click(first[0]);
            await CheckPrompt(empty.FullName, "cd " + Literal(temp.FullName));
            Send("\r");
            await CheckPrompt(temp.FullName, "");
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
