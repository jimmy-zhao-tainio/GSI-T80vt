using System.Diagnostics;
using System.Text;
using T80.Vi;
using Xunit;

namespace T80.Tests;

// A private stdio peer. The tests never discover or start a real Codex installation.
internal sealed class CodexPeer : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("T80 AI stub ");
    private string Script => Path.Combine(scratch.FullName, "stub.ps1");

    internal Task<string> Ask(string script, Func<string, CancellationToken, Task<string>>? evaluate = null,
        string prompt = "hello", CancellationToken token = default,
        Func<string, string, CancellationToken, Task<string>>? editor = null)
    {
        File.WriteAllText(Script, """
            $ErrorActionPreference = 'Stop'
            $reader = [IO.StreamReader]::new([Console]::OpenStandardInput(), [Text.Encoding]::UTF8, $false)
            $writer = [IO.StreamWriter]::new([Console]::OpenStandardOutput(), [Text.UTF8Encoding]::new($false))
            $writer.AutoFlush = $true
            function Receive-Frame { ConvertFrom-Json -InputObject ($reader.ReadLine()) }
            function Send-Frame($frame) { $writer.WriteLine((ConvertTo-Json -Depth 10 -Compress -InputObject $frame)) }
            function Send-Tool($id, $source, $thread='one', $turn='now', $tool='t80_lisp', $call=$id) {
                Send-Frame @{id=$id; method='item/tool/call'; params=@{threadId=$thread; turnId=$turn
                    tool=$tool; callId=[string]$call; arguments=@{source=$source}}}
                Receive-Frame
            }
            function Send-Editor($id, $fields, $thread='one', $turn='now', $call=$id, $namespace=$null) {
                Send-Frame @{id=$id; method='item/tool/call'; params=@{threadId=$thread; turnId=$turn
                    tool='t80_editor'; callId=[string]$call; namespace=$namespace; arguments=$fields}}
                Receive-Frame
            }
            function Send-Answer($text, $phase='final_answer', $turn='now') {
                Send-Frame @{method='item/completed'; params=@{threadId='one'; turnId=$turn
                    item=@{type='agentMessage'; text=$text; phase=$phase}}}
            }
            function Complete-Turn($status='completed') {
                Send-Frame @{method='turn/completed'; params=@{threadId='one'
                    turn=@{id='now'; status=$status; error=@{message='connection lost'}}}}
            }
            $init = Receive-Frame
            if ($init.method -ne 'initialize' -or !$init.params.capabilities.experimentalApi) {throw 'initialize'}
            Send-Frame @{id=$init.id; result=@{}}
            if ((Receive-Frame).method -ne 'initialized') {throw 'initialized'}
            $thread = Receive-Frame
            $p = $thread.params
            if ($thread.method -ne 'thread/start' -or !$p.ephemeral -or $p.sandbox -ne 'read-only' -or
                $p.approvalPolicy -ne 'never' -or $p.dynamicTools.Count -ne 2 -or
                $p.dynamicTools[0].name -ne 't80_lisp' -or $p.dynamicTools[0].type -ne 'function' -or
                $p.dynamicTools[0].inputSchema.properties.source.type -ne 'string') {throw 'thread/start'}
            $spec = $p.dynamicTools[1]
            if ($spec.name -ne 't80_editor' -or $spec.type -ne 'function' -or
                $spec.inputSchema.properties.value.type -ne 'string' -or
                $spec.inputSchema.properties.operation.type -ne 'string' -or
                ($spec.inputSchema.properties.operation.enum -join ',') -ne 'state,commands,ex,keys,focus,search' -or
                ($spec.inputSchema.required -join ',') -ne 'operation,value' -or
                $spec.inputSchema.additionalProperties) {throw 'editor tool schema'}
            Send-Frame @{method='thread/started'; params=@{}}
            Send-Frame @{id=$thread.id; result=@{thread=@{id='one'}}}
            $turn = Receive-Frame
            if ($turn.method -ne 'turn/start' -or $turn.params.threadId -ne 'one') {throw 'turn/start'}
            Send-Frame @{id=$turn.id; result=@{turn=@{id='now'}}}
            """ + "\n" + script, Encoding.UTF8);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", Script }
        };
        return CodexClient.Run(start, prompt, evaluate ?? ((_, _) => throw new Exception("Unexpected Lisp call")),
            editor ?? ((_, _, _) => throw new Exception("Unexpected editor call")), token);
    }

    public void Dispose()
    {
        File.Delete(Script);
        scratch.Delete();
    }
}

public sealed class CodexClientTests : IDisposable
{
    private readonly CodexPeer peer = new();
    public void Dispose() => peer.Dispose();

    [Fact]
    public async Task EvaluatesDuringTheTurnAndReturnsOnlyTheFinalMessage()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var ui = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(ui);
            ui.Post(async _ =>
            {
                try { await Exercise(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { Application.ExitThread(); }
            }, null);
            Application.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private async Task Exercise()
    {
        string prompt = "Grön, '\"$env:PATH (5;6) 🖥\n" + new string('x', 90_000);
        var ui = Environment.CurrentManagedThreadId;
        var calls = new List<string>();
        string answer = await peer.Ask("""
            [Console]::Error.WriteLine('noise' * 20000)
            Send-Answer 'thinking' 'commentary'
            $r = Send-Tool 41 '(error "oops")'
            if ($r.id -ne 41 -or $r.result.success -or $r.result.contentItems[0].text -ne 'oops') {throw 'tool failure'}
            $r = Send-Tool 'two' '(+ 20 22)'
            if ($r.id -ne 'two' -or !$r.result.success -or $r.result.contentItems[0].text -ne '42' -or
                $r.result.contentItems[0].type -ne 'inputText') {throw 'tool success'}
            $r = Send-Editor 43 @{operation='ex'; value='mdsplit'}
            if ($r.id -ne 43 -or !$r.result.success -or $r.result.contentItems[0].text -ne 'pane 2 MD') {throw 'editor'}
            Send-Answer $turn.params.input[0].text
            Send-Answer 'wrong turn' 'final_answer' 'old'
            Complete-Turn
            """, async (source, _) =>
            {
                Assert.Equal(ui, Environment.CurrentManagedThreadId);
                calls.Add(source);
                await Task.Yield();
                if (calls.Count == 1) throw new IOException("oops");
                return "42";
            }, prompt, editor: (operation, value, token) =>
            {
                Assert.Equal(ui, Environment.CurrentManagedThreadId);
                token.ThrowIfCancellationRequested();
                calls.Add(operation + " " + value);
                return Task.FromResult("pane 2 MD");
            });
        Assert.Equal(new[] { "(error \"oops\")", "(+ 20 22)", "ex mdsplit" }, calls);
        Assert.Equal(prompt, answer);
    }

    [Fact]
    public async Task EditorOperationsPreserveKeySequencesAndRecoverFromCommandErrors()
    {
        var calls = new List<(string, string)>();
        string reply = await peer.Ask("""
            $r = Send-Editor 1 @{operation='commands'; value=''}
            if ($r.result.contentItems[0].text -ne 'mdsplit') {throw 'commands'}
            $r = Send-Editor 2 @{operation='focus'; value='5'}
            if ($r.result.success -or $r.result.contentItems[0].text -ne 'No pane 5') {throw 'error'}
            $r = Send-Editor 3 @{operation='keys'; value='<C-w>h'}
            if (!$r.result.success) {throw 'keys'}
            $r = Send-Editor 4 @{operation='state'; value=''}
            Send-Answer $r.result.contentItems[0].text
            Complete-Turn
            """, editor: (operation, value, _) =>
            {
                calls.Add((operation, value));
                if (operation == "focus") throw new IOException("No pane " + value);
                return Task.FromResult(operation == "commands" ? "mdsplit" : "pane 1");
            });
        Assert.Equal(new[] { ("commands", ""), ("focus", "5"), ("keys", "<C-w>h"), ("state", "") }, calls);
        Assert.Equal("pane 1", reply);
    }

    [Fact]
    public async Task RefusesMalformedAndOutOfScopeEditorOperations()
    {
        await peer.Ask("""
            $fields = @{operation='ex'; value='mdsplit'}
            if (!(Send-Editor 1 $fields -thread 'other').error) {throw 'thread'}
            if (!(Send-Editor 2 $fields -turn 'old').error) {throw 'turn'}
            if (!(Send-Editor 3 $fields -namespace 'foreign').error) {throw 'namespace'}
            $r = Send-Tool 4 '(+ 10 5)'
            if (!(Send-Editor 5 $fields -call 4).error) {throw 'duplicate'}
            if (!(Send-Editor 6 $fields -call '  ').error) {throw 'empty call'}
            if (!(Send-Editor $true $fields -call 'test').error) {throw 'wrong id'}
            $id = 7
            foreach ($bad in @(
                @{operation='keys'}, @{operation='focus';value=1}, @{operation='focus';value='0'},
                @{operation='other';value=''}, @{operation='ex';value="one`ntwo"}, @{operation='focus';value='+2'},
                @{operation='commands';value='q'}, @{operation='state';value=''; extra='1'},
                @{operation='keys';value=''}, @{operation='search';value=' '},
                @{operation='search';value="page S1`nvisit S1.F1"}, @{source='(print 1)'}
            )) {
                if (!(Send-Editor $id $bad).error) {throw 'invalid arguments'}
                $id++
            }
            Send-Answer 'done'
            Complete-Turn
            """, evaluate: (_, _) => Task.FromResult("15"));
    }

    [Fact]
    public async Task RefusesUnrelatedRequestsAndDuplicateCalls()
    {
        int calls = 0;
        var answer = await peer.Ask("""
            $first = Send-Tool 1 'first'
            if (!$first.result.success) {throw 'first'}
            if (!(Send-Tool 2 'duplicate' -call 1).error) {throw 'duplicate'}
            if (!(Send-Tool 3 'wrong' -thread 'other').error) {throw 'thread'}
            if (!(Send-Tool 4 'wrong' -turn 'old').error) {throw 'turn'}
            if (!(Send-Tool 5 'wrong' -tool 'other').error) {throw 'tool'}
            Send-Frame @{id=6; method='item/commandExecution/requestApproval'; params=@{}}
            if ((Receive-Frame).result.decision -ne 'decline') {throw 'approval'}
            Send-Frame @{id=7; method='item/permissions/requestApproval'; params=@{}}
            if ((Receive-Frame).result.permissions.fileSystem) {throw 'permissions'}
            if (!(Send-Tool 8 123).error) {throw 'malformed source'}
            Send-Answer 'done'
            Complete-Turn
            """, (source, _) => { calls++; return Task.FromResult(source); });
        Assert.Equal("done", answer);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("Send-Answer 'partial'\nComplete-Turn 'failed'", "connection lost")]
    [InlineData("Send-Answer 'working' 'commentary'\nComplete-Turn", "no answer")]
    [InlineData("[Console]::Error.WriteLine('lost peer')", "lost peer")]
    [InlineData("Send-Frame @{method='error'; params=@{threadId='one'; turnId='now'; willRetry=$false; error=@{message='bad quota'}}}", "bad quota")]
    [InlineData("$writer.WriteLine('not a message')", "Invalid Codex")]
    public async Task IncompleteRepliesRemainFailures(string command, string reason)
    {
        var ex = await Assert.ThrowsAsync<IOException>(() => peer.Ask(command));
        Assert.Contains(reason, ex.Message);
    }

    [Fact]
    public async Task CancelTerminatesPeerWhileWaitingForItsNextRequest()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var active = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = peer.Ask("""
            $response = Send-Tool 1 ([string]$PID)
            Start-Sleep -Seconds 30
            """, (source, _) => { active.SetResult(int.Parse(source)); return Task.FromResult("ok"); }, token: cancel.Token);
        try
        {
            using var child = Process.GetProcessById(await active.Task.WaitAsync(cancel.Token));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(child.HasExited);
        }
        finally { cancel.Cancel(); }
    }

    [Fact]
    public async Task CancellationDrainsInFlightLispBeforeReleasingItsOwner()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = peer.Ask("$r = Send-Tool 1 'wait'", async (_, token) =>
        {
            cancel.Cancel();
            try { token.ThrowIfCancellationRequested(); return "unexpected"; }
            finally
            {
                stopped.SetResult();
                await release.Task;
            }
        }, token: cancel.Token);
        try
        {
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(request.IsCompleted);
        }
        finally { release.SetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }
}
