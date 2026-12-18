using System.Collections.Concurrent;
using System.Text;
using T80.ConPty;
using T80.Dml;
using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class OperatorIntegrationTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Type 80 DML ");
    private string FileName => Path.Combine(folder.FullName, "entry [1] & 'map'.gsi");
    private const string Source = """
        <dml version="1" name="operation">
          <signal name="queue" unit="jobs"/>
          <watch name="pressure" left="queue" op="gt" offset="2" consecutive="2"/>
        </dml>
        """;

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void EvidenceIncludesOpenStreaksAndDoesNotInventThePreviousStep()
    {
        using var db = Workspace.Create(FileName, Definition.Parse(Source));
        db.Append("a", new StringReader("subject\tstep\tqueue\nfarm\t8\t0\nfarm\t11\t4\n"));
        db.Append("b", new StringReader("subject\tstep\tqueue\nfarm\t12\t5\n"));
        var before = db.Explain("main@1", "pressure", "farm");
        Assert.Null(before.First);
        Assert.Equal(11, Assert.Single(before.Rows).Step);
        Assert.Equal(2, before.Gaps);
        var after = db.Explain("main@2", "pressure", "farm");
        Assert.NotNull(after.First);
        Assert.False(after.HasPredecessor);
        Assert.Equal(new long[] { 11, 12 }, after.Rows.Select(r => r.Step));
        Assert.False(after.Truncated);
    }

    [Fact]
    public async Task PinnedPowerShellRequestOpensTheSameSubjectAcrossPoliciesAndRefreshesOnlyOnDemand()
    {
        using (var db = Workspace.Create(FileName, Definition.Parse(Source)))
        {
            db.Append("a", new StringReader("subject\tstep\tqueue\nfarm\t1\t3\nfarm\t2\t4\n"));
            db.Fork("main", "draft", Definition.Parse(Source.Replace("offset=\"2\"", "offset=\"3\"")));
            db.Append("b", new StringReader("subject\tstep\tqueue\nfarm\t3\t5\n"));
        }

        const string address = "draft@1/pressure/farm";
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(req => requests.Enqueue(req));
        var shell = Program.Command(["-Open", FileName, address], pipe.Name);
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(shell.Arguments[^1]));
        script += """

            view -Path (Get-Item -LiteralPath "entry [1] & 'map'.gsi") -At 'main@2/pressure/farm'
            exit 0
            """;
        shell.Arguments[^1] = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var session = PtySession.Start(shell.Executable, shell.Arguments, folder.FullName, 100, 26);
        var screen = new TerminalScreen(100, 26);
        async Task Drain()
        {
            using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
            var buffer = new char[1024];
            int n;
            while ((n = await reader.ReadAsync(buffer)) > 0)
            {
                screen.Feed(buffer.AsSpan(0, n));
                pipe.AfterOutput(screen);
            }
        }
        await Task.WhenAll(Drain(), session.ExitCode).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await session.ExitCode);
        Assert.Equal(2, requests.Count);
        Assert.Equal("main@2/pressure/farm", requests.Last().Address);
        Assert.False(requests.Last().Inspect);
        var request = requests.First();
        Assert.Equal(FileName, Assert.Single(request.Paths));
        Assert.True(request.Inspect);
        Assert.Equal(address, request.Address);

        using var canvas = new TerminalCanvas(new(976, 624), 1);
        var gallery = canvas.Transcript.Insert(request);
        await gallery.Tiles[0].Load();
        canvas.Reflow();
        var view = Assert.IsType<Study.OperatorView>(canvas.Transcript.Focus!.Operator);
        Assert.Equal(address, view.Address);
        using var frame = new Bitmap(976, 624);
        using var g = Graphics.FromImage(frame);
        canvas.Paint(g, false);
        await view.Read(Keys.D);
        canvas.Paint(g, false);
        Assert.Equal(address, view.Address);
        await view.Read(Keys.B);
        Assert.Equal("main@1/pressure/farm", view.Address);
        await view.Read(Keys.F5);
        Assert.Equal("main@2/pressure/farm", view.Address);
        using var read = Workspace.Open(FileName);
        Assert.Equal(2, read.Head);
        Assert.Empty(read.Notes());
    }
}
