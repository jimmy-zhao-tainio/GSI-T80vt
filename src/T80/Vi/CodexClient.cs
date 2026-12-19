using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace T80.Vi;

// Each question gets a fresh, ephemeral Codex thread. Only this turn's
// dynamic Lisp and editor calls may reach the window. Messages travel over stdio.
internal static class CodexClient
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private const int MaxReply = 1024 * 1024;

    internal static Task<string> Ask(string prompt, Func<string, CancellationToken, Task<string>> evaluate,
        Func<string, string, CancellationToken, Task<string>> editor, CancellationToken token) =>
        Run(new ProcessStartInfo(Locate()), prompt, evaluate, editor, token);

    private static string Locate()
    {
        string? configured = Environment.GetEnvironmentVariable("T80_CODEX");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (Path.IsPathFullyQualified(configured) && File.Exists(configured)) return configured;
            throw new IOException("T80_CODEX must be the full path to codex.exe");
        }

        string bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenAI", "Codex", "bin");
        if (Directory.Exists(bin) && Directory.EnumerateDirectories(bin)
            .Select(d => Path.Combine(d, "codex.exe")).Where(File.Exists)
            .MaxBy(File.GetLastWriteTimeUtc) is { } desktop) return desktop;

        // Avoid Windows' implicit executable lookup in the open document's directory.
        foreach (var item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string dir = item.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            string exe = Path.Combine(dir, "codex.exe");
            if (File.Exists(exe)) return exe;
        }
        throw new IOException("Codex not found. Set T80_CODEX to the full path to codex.exe");
    }

    internal static async Task<string> Run(ProcessStartInfo start, string prompt,
        Func<string, CancellationToken, Task<string>> evaluate,
        Func<string, string, CancellationToken, Task<string>> editor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var folder = Directory.CreateTempSubdirectory("t80-ai-");
        try
        {
            start.WorkingDirectory = folder.FullName;
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = Utf8;
            foreach (string arg in new[] {
                "app-server", "--stdio", "--disable", "shell_tool", "--disable", "apps", "--disable", "plugins",
                "--disable", "multi_agent", "-c", "web_search=\"disabled\""
            }) start.ArgumentList.Add(arg);

            using var child = Process.Start(start) ?? throw new IOException("Unable to start Codex");
            // Closing a window may stop its message loop before an await
            // can resume. Terminate the server on cancellation in that case too.
            void Stop()
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
            using var cancel = limit.Token.Register(Stop);
            try
            {
                return await new Session(child, limit.Token).Ask(prompt, evaluate, editor);
            }
            finally
            {
                Stop();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Codex timed out");
        }
        catch (Win32Exception ex) { throw new IOException("Codex. " + ex.Message, ex); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw new IOException("Invalid Codex server reply", ex);
        }
        finally
        {
            try { folder.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class Session(Process child, CancellationToken token)
    {
        private static readonly string[] Operations = ["state", "commands", "ex", "keys", "focus", "search"];
        private readonly Task<string> errors = DrainErrors(child.StandardError);

        private static string? Field(JsonNode? node) =>
            node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

        private static bool ValidValue(string operation, string value) => operation switch
        {
            "state" or "commands" => value.Length == 0,
            "focus" => !value.AsSpan().ContainsAnyExceptInRange('0', '9')
                && int.TryParse(value, out int index) && index > 0,
            "ex" or "search" => !string.IsNullOrWhiteSpace(value) && !value.AsSpan().ContainsAny('\0', '\r', '\n'),
            "keys" => value.Length > 0 && !value.Contains('\0'),
            _ => false
        };

        private Task Send(object message) =>
            child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message)).WaitAsync(token);

        private async Task<JsonNode> Next()
        {
            string? line = await child.StandardOutput.ReadLineAsync().WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (line == null)
                throw new IOException(("Codex disconnected. " + await errors.WaitAsync(token)).TrimEnd());
            if (line.Length > MaxReply * 8) throw new IOException("Codex message too large");
            return JsonNode.Parse(line) ?? throw new IOException("Invalid Codex message");
        }

        private Task Reject(JsonNode message)
        {
            var id = message["id"];
            return (string?)message["method"] switch
            {
                "item/commandExecution/requestApproval" or "item/fileChange/requestApproval" =>
                    Send(new { id, result = new { decision = "decline" } }),
                "item/permissions/requestApproval" =>
                    Send(new { id, result = new { permissions = new { }, scope = "turn" } }),
                _ => Send(new { id, error = new { code = -32601, message = "Not available in T80" } })
            };
        }

        private async Task<JsonNode> Request(int id, string method, object parameters)
        {
            await Send(new { id, method, @params = parameters });
            while (true)
            {
                var response = await Next();
                if (response["id"] == null) continue;
                if (response["method"] != null) { await Reject(response); continue; }
                if ((int?)response["id"] != id) throw new IOException("Unexpected Codex reply");
                return response["result"] ?? throw new IOException(
                    (string?)response["error"]?["message"] ?? "Codex request failed");
            }
        }

        internal async Task<string> Ask(string prompt, Func<string, CancellationToken, Task<string>> evaluate,
            Func<string, string, CancellationToken, Task<string>> editor)
        {
            await Request(1, "initialize", new
            {
                clientInfo = new { name = "gsi_t80vt", version = "1.0" },
                capabilities = new { experimentalApi = true, requestAttestation = false }
            });
            await Send(new { method = "initialized" });
            var thread = await Request(2, "thread/start", new
            {
                ephemeral = true, cwd = child.StartInfo.WorkingDirectory, sandbox = "read-only",
                developerInstructions = ViAiTurn.Instructions,
                approvalPolicy = "never", environments = Array.Empty<object>(), useSearchMcp = false,
                dynamicTools = new object[]
                {
                    new
                    {
                        type = "function", name = "t80_lisp", deferLoading = false,
                        description = "Evaluate Common Lisp source in the live T80 editor image and return its result.",
                        inputSchema = new
                        {
                            type = "object", properties = new { source = new { type = "string" } },
                            required = new[] { "source" }, additionalProperties = false
                        }
                    },
                    new
                    {
                        type = "function", name = "t80_editor", deferLoading = false,
                        description = "Inspect or operate the live T80 editor. state returns actual state, commands lists " +
                            "available mappings. Use an empty value for both. ex executes ONE Ex command (e.g. mdsplit), " +
                            "keys sends keys (e.g. <C-w>h), and focus selects a one-based pane number. Actions return actual state. " +
                            "search returns JSON for a corr-search reference, e.g. 'page S1 0 20' or 'inspect S1.F1'.",
                        inputSchema = new
                        {
                            type = "object", properties = new
                            {
                                operation = new { type = "string", @enum = Operations }, value = new { type = "string" }
                            },
                            required = new[] { "operation", "value" }, additionalProperties = false
                        }
                    }
                }
            });
            string threadId = (string?)thread["thread"]?["id"] ?? throw new IOException("No Codex thread");
            var turn = await Request(3, "turn/start", new
            {
                threadId, input = new[] { new { type = "text", text = prompt, text_elements = Array.Empty<object>() } }
            });
            string turnId = (string?)turn["turn"]?["id"] ?? throw new IOException("No Codex turn");
            var calls = new HashSet<string>();
            string? answer = null;
            while (true)
            {
                var message = await Next();
                string? method = (string?)message["method"];
                var p = message["params"] as JsonObject;
                bool current = Field(p?["threadId"]) == threadId && Field(p?["turnId"]) == turnId;
                if (message["id"] is { } id)
                {
                    if (method != "item/tool/call" || !current || p!["namespace"] != null
                        || id is not JsonValue key || !(key.TryGetValue<long>(out _) || key.TryGetValue<string>(out _))
                        || Field(p["callId"]) is not { } call || string.IsNullOrWhiteSpace(call) || !calls.Add(call)
                        || p["arguments"] is not JsonObject args)
                    {
                        await Reject(message);
                        continue;
                    }
                    // This continuation belongs to the editor's synchronization context.
                    token.ThrowIfCancellationRequested();
                    string text;
                    bool success = true;
                    try
                    {
                        switch (Field(p["tool"]))
                        {
                            case "t80_lisp" when args.Count == 1 && Field(args["source"]) is { Length: > 0 } source:
                                text = await evaluate(source, token);
                                break;
                            case "t80_editor" when args.Count == 2 && Field(args["operation"]) is { } operation
                                && Field(args["value"]) is { } value && ValidValue(operation, value):
                                text = await editor(operation, value, token);
                                break;
                            default:
                                await Reject(message);
                                continue;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException)
                    { text = ex.Message; success = false; }
                    token.ThrowIfCancellationRequested();
                    await Send(new { id, result = new { success, contentItems = new[] { new { type = "inputText", text } } } });
                }
                else if (current && method == "error" && (bool?)p!["willRetry"] == false)
                    throw new IOException((string?)p["error"]?["message"] ?? "Codex request failed");
                else if (current && method == "item/completed" && p!["item"] is { } item
                    && (string?)item["type"] == "agentMessage"
                    && (string?)item["phase"] is "final_answer" or null)
                    answer = (string?)item["text"];
                else if (method == "turn/completed" && (string?)p?["threadId"] == threadId && p!["turn"] is { } finished
                    && (string?)finished["id"] == turnId)
                {
                    if ((string?)finished["status"] != "completed")
                        throw new IOException((string?)finished["error"]?["message"] ?? "Codex did not complete");
                    if (string.IsNullOrWhiteSpace(answer)) throw new IOException("Codex returned no answer");
                    if (answer.Length > MaxReply || answer.Contains('\0')) throw new InvalidDataException("Invalid Codex answer");
                    return answer;
                }
            }
        }
    }

    private static async Task<string> DrainErrors(StreamReader reader)
    {
        var part = new char[2048];
        var tail = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(part).ConfigureAwait(false)) > 0)
        {
            tail.Append(part, 0, n);
            if (tail.Length > part.Length) tail.Remove(0, tail.Length - part.Length);
        }
        return tail.ToString().Trim().Split('\n').Last().Trim();
    }
}
