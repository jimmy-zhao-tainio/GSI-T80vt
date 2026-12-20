using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace T80.Tests;

public sealed class HeadlessSessionTests
{
    private static async Task<(int Exit, string Text, string Error)> Invoke(string session, string cwd, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "lisp", "t80-lisp.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = args is ["--eval", "-"],
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "--session", session }
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info)!;
        if (info.RedirectStandardInput)
        {
            // A Windows PowerShell UTF-8 pipeline may start with a BOM.
            await child.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes("\uFEFF(length *capture*)"));
            child.StandardInput.Close();
        }
        var output = child.StandardOutput.ReadToEndAsync();
        var error = child.StandardError.ReadToEndAsync();
        try { await Task.WhenAll(child.WaitForExitAsync(), output, error).WaitAsync(TimeSpan.FromSeconds(60)); }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        string text = await output, message = await error;
        return (child.ExitCode, text.Trim(), message.Trim());
    }

    [Fact]
    public async Task EachCompletedMutationReportsSuccessAndAdvancesExactlyOnce()
    {
        string session = "counter-" + Guid.NewGuid().ToString("N");
        Task<(int Exit, string Text, string Error)> Run(params string[] args) =>
            Invoke(session, AppContext.BaseDirectory, args);
        try
        {
            Assert.Equal((0, "*SEQ*", ""), await Run("--eval", "(defparameter *seq* 0)"));
            // Check the final state even if a client reported a failed acknowledgement.
            var replies = new List<(int Exit, string Text, string Error)>();
            for (int i = 0; i < 40; i++)
                replies.Add(await Run("--eval", "(incf *seq*)"));
            Assert.Equal((0, "40", ""), await Run("--eval", "*seq*"));
            Assert.Equal(Enumerable.Range(1, 40).Select(i => (0, i.ToString(), "")), replies);
        }
        finally { Assert.Equal((0, "", ""), await Run("--close")); }
    }

    [Fact]
    public async Task SeparateCommandsShareDataSearchesAndControlsButNotArgumentsOrOutputModes()
    {
        var root = Directory.CreateTempSubdirectory("t80 session ");
        var scripts = root.CreateSubdirectory("scripts");
        string session = "test-" + Guid.NewGuid().ToString("N");
        string cwd = root.FullName;

        async Task<string> Call(int expected, params string[] args)
        {
            var (exit, text, message) = await Invoke(session, cwd, args);
            Assert.True(exit == expected, $"Exit {exit} / {message} / {text}");
            if (expected == 0) Assert.Empty(message);
            return expected == 0 ? text : message;
        }

        try
        {
            File.WriteAllText(Path.Combine(scripts.FullName, "state.lisp"), """
                (defparameter *capture* (first *arguments*))
                (defparameter *chart* (graph #(2 4 8)))
                *capture*
                """);
            File.WriteAllText(Path.Combine(scripts.FullName, "report.lisp"), """
                (format t "ordinary output")
                (defparameter *report* (expect (list *capture*) *arguments*))
                (corr-page *site*)
                """);
            File.WriteAllText(Path.Combine(root.FullName, "Source.cs"), "class C { int X() => 3; }");
            Assert.Equal("\"A B\"", await Call(0, "--run", "scripts/state.lisp", "--", "A B"));
            Assert.Equal("3", await Call(0, "--eval", "-"));
            Assert.Contains("X 0   Y 2", await Call(0, "--eval", "*chart*", "left"));
            Assert.Contains("X 0   Y 2", await Call(0, "--eval", "*chart*"));
            await Call(0, "--eval", """
                (defparameter *site* (corr-search "Source.cs"))
                (corr-wait *site*)
                """);

            cwd = scripts.FullName;
            string records = await Call(0, "--observe", "report.lisp", "--", "A B", "new");
            var rows = records.Split('\n').Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Equal("expect", rows[0].GetProperty("instrument").GetString());
            Assert.Equal(1, rows[0].GetProperty("same").GetInt32());
            Assert.Equal(1, rows[0].GetProperty("unexpected").GetInt32());
            Assert.Equal("complete", rows[1].GetProperty("result").GetProperty("state").GetString());
            File.WriteAllText(Path.Combine(scripts.FullName, "require.lisp"), """
                (defparameter *test* (expect '((1 :x nil)) '((1 :x nil))
                  :identity #'first :properties #'rest
                  :require '((:value 1 :x 42) (:absent 1 :y) (:present 2))))
                """);
            var result = JsonSerializer.Deserialize<JsonElement>(await Call(0, "--observe", "require.lisp"));
            Assert.Equal(0, result.GetProperty("unexpected").GetInt32());
            Assert.Equal(3, result.GetProperty("required").GetInt32());
            Assert.Equal(2, result.GetProperty("failed").GetInt32());
            var checks = result.GetProperty("postconditions");
            Assert.Equal("42", checks[0].GetProperty("expected").GetString());
            Assert.Equal("NIL", checks[0].GetProperty("actual").GetString());
            Assert.Equal("missing-property", checks[1].GetProperty("presence").GetString());
            Assert.Equal("passed", checks[1].GetProperty("status").GetString());
            Assert.Equal("missing-record", checks[2].GetProperty("presence").GetString());
            Assert.Equal(JsonValueKind.Null, checks[2].GetProperty("actual").ValueKind);
            Assert.Equal("2", await Call(0, "--eval", "(length (failed-postconditions *test*))"));
            Assert.Contains("ended", await Call(2, "--eval", "(error \"ended\")"));
            Assert.Equal("1", await Call(0, "--eval", """
                (when (and (null *arguments*) (probe-file "report.lisp"))
                  (getf *report* :unexpected))
                """));
            await Call(0, "--reset");
            Assert.Equal("NIL", await Call(0, "--eval", "(boundp '*capture*)"));
        }
        finally
        {
            try { await Call(0, "--close"); }
            finally { root.Delete(true); }
        }
    }
}
