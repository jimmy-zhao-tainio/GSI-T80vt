using System.Text.Json.Nodes;
using T80.Lisp;
using T80.Vi;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

public sealed class ViSearchBridgeTests : IDisposable
{
    private readonly DirectoryInfo tree = Directory.CreateTempSubdirectory("T80 receivers ");
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private readonly ITestOutputHelper output;

    public ViSearchBridgeTests(ITestOutputHelper output)
    {
        this.output = output;
        vi = new ViDesk(image, () => { });
        for (int i = 1; i <= 17; i++)
        {
            string step = i == 17 ? "Record(packet, false)" : "Validate(packet)";
            File.WriteAllText(Path.Combine(tree.FullName, $"Receiver{i:00}.cs"),
                $"Decode(packet)\nBegin(packet)\n{step}\nCommit(packet)\nEnd(packet)\n");
        }
        vi.Open(directory: tree.FullName);
    }

    private void Command(string command)
    {
        foreach (char c in ":" + command) vi.Type(c);
        vi.Key(Keys.Enter);
    }

    private async Task<string> Ask(string question, ViDesk.AskOperator assistant)
    {
        string? reply = null;
        vi.Assistant = async (prompt, eval, editor, token) => reply = await assistant(prompt, eval, editor, token);
        Command("ai " + question);
        await vi.AiPending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(reply != null, vi.Message);
        return reply;
    }

    [Fact]
    public async Task ScriptedAppServerReturnsOnALaterTurnForTheSixteenthWitness()
    {
        // Only the remote operator is scripted. Both turns go through
        // CodexClient's actual stdio protocol, Vi and the running Lisp image.
        using var peer = new CodexPeer();
        var pane = vi.Panes.Current;
        string start = await Ask("Find departures in similar surroundings", (prompt, eval, editor, token) =>
            peer.Ask("""
                $r = Send-Tool 41 '(corr-search "." :compare (lambda (tokens shape context names) (declare (ignore names)) (* context context (- 1.0d0 (* tokens shape)))) :minimum 0.1d0 :count 2)'
                if (!$r.result.success) {throw $r.result.contentItems[0].text}
                Send-Answer $r.result.contentItems[0].text
                Complete-Turn
                """, async (source, ct) =>
                {
                    string result = await eval(source, ct);
                    output.WriteLine($"t80_lisp {source} => {result}");
                    return result;
                }, prompt, token, editor));
        string id = start.Trim('"');
        Assert.Matches("^S[A-Za-z0-9]+$", id);
        Assert.Same(pane, Assert.Single(vi.Panes.All));

        var calls = new List<JsonNode>();
        string evidence = await Ask("Inspect the last witness", (prompt, eval, editor, token) =>
            peer.Ask("""
                if ($turn.params.input[0].text -notmatch 'Searches (S[A-Za-z0-9]+)') {throw 'missing ref'}
                $search = $Matches[1]
                function Read-Search($id, $command) {
                    $r = Send-Editor $id @{operation='search';value=$command}
                    if (!$r.result.success) {throw $r.result.contentItems[0].text}
                    $r.result.contentItems[0].text
                }
                for ($i = 1; $i -lt 200; $i++) {
                    $page = Read-Search $i "page $search 0 1" | ConvertFrom-Json
                    if ($page.state -ne 'running') {break}
                    Start-Sleep -Milliseconds 25
                }
                $family = $page.families[0].ref
                $list = Read-Search 201 "members $family 15 1" | ConvertFrom-Json
                $member = $list.members[0].ref
                Send-Answer (Read-Search 202 "inspect $member")
                Complete-Turn
                """, eval, prompt, token, async (op, value, ct) =>
                {
                    string json = await editor(op, value, ct);
                    output.WriteLine($"t80_editor {op} {value} => {json}");
                    calls.Add(JsonNode.Parse(json)!);
                    return json;
                }));
        var page = calls[^3];
        Assert.Equal(id, (string?)page["ref"]);
        Assert.Equal("exact", (string?)page["coverage"]);
        const int lines = 17 * 5;
        Assert.Equal(lines * (lines - 1) / 2, (int)page["visited"]!);
        Assert.Equal(16, (int)page["families"]![0]!["members"]!);
        Assert.DoesNotContain("excerpt", page.ToJsonString());
        var pair = JsonNode.Parse(evidence)!;
        Assert.Equal((string?)calls[^2]["members"]![0]!["ref"], (string?)pair["ref"]);
        Assert.Equal(3, (int)pair["x"]!["line"]!);
        Assert.Equal(3, (int)pair["y"]!["line"]!);
        Assert.Contains("Record(packet, false)", evidence);
        Assert.Contains("Validate(packet)", evidence);
        Assert.Same(pane, Assert.Single(vi.Panes.All));
        Assert.False(vi.Correlating);
        Command("ai");
        Assert.True(vi.Panes.Current.Document.IsAnswer);
        Assert.Contains("Record(packet, false)", vi.Panes.Current.Document.Text.ToString());
    }

    private Task<string> FirstPair() => Ask("Search", async (_, eval, editor, token) =>
    {
        string id = (await eval("""(corr-search "Receiver01.cs" :against "Receiver17.cs" :count 1)""", token)).Trim('"');
        while (true)
        {
            var page = JsonNode.Parse(await editor("search", "page " + id, token))!;
            if ((string?)page["state"] != "running")
                return (string)page["families"]![0]!["representative"]!;
            await Task.Delay(10, token);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnExplicitVisitOpensThePair(bool lisp)
    {
        string member = await FirstPair();
        Assert.Single(vi.Panes.All);
        await Ask("Open the pair", async (_, eval, editor, token) =>
        {
            if (lisp)
            {
                await eval($"(corr-visit \"{member}\")", token);
                await eval("(+ 1 1)", token);
                Assert.Single(vi.Panes.All); // Staged until the turn commits.
            }
            else
            {
                var result = JsonNode.Parse(await editor("search", "visit " + member, token))!;
                Assert.True((bool)result["visited"]!);
                Assert.Contains("Receiver17.cs", await editor("state", "", token));
                Assert.Contains("Record(packet, false)", await eval("(vi-buffer-string)", token));
            }
            return "Visited";
        });
        Assert.Equal(new[] { "Receiver01.cs", "Receiver17.cs" },
            vi.Panes.All.Select(p => Path.GetFileName(p.Document.Path)));
        Assert.False(vi.Correlating);
    }

    [Fact]
    public async Task EvidenceCanBeReadDuringTypingWithoutRebasingStagedEditsOrPermittingVisits()
    {
        string member = await FirstPair();
        var original = vi.Panes.Current.Document;
        await Ask("Inspect", async (_, eval, editor, token) =>
        {
            await eval("""(vi-insert "pending")""", token);
            Assert.Contains(member, await editor("search", "inspect " + member, token));
            Assert.Empty(original.Text.ToString());
            vi.Open(directory: tree.FullName);
            vi.Type('i');
            vi.Type('x');
            Assert.Contains(member, await editor("search", "inspect " + member, token));
            Assert.True((bool)JsonNode.Parse(await editor("search", "dismiss " + member, token))!["dismissed"]!);
            Assert.False((bool)JsonNode.Parse(await editor("search", "undo " + member, token))!["dismissed"]!);
            await Assert.ThrowsAsync<IOException>(() => editor("search", "  ViSiT " + member, token));
            await Assert.ThrowsAsync<IOException>(() => editor("ex", "split", token));
            await Assert.ThrowsAsync<IOException>(() => eval("(vi-point)", token));
            string id = member.Split('.')[0];
            await editor("search", "release " + id, token);
            Assert.Equal("expired", (string?)JsonNode.Parse(await editor("search", "status " + id, token))!["state"]);
            return "Read";
        });
        Assert.Empty(original.Text.ToString());
        Assert.True(vi.Inserting);
        Assert.Equal("x", Assert.Single(vi.Panes.All).Document.Text.ToString());
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        tree.Delete(true);
    }
}
