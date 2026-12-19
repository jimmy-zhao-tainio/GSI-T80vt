using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace T80.Analysis;

internal sealed class HistoryGit(string directory)
{
    private readonly string executable = Locate();

    private static string Locate()
    {
        // Do not let the working tree supply git.exe through Windows' implicit lookup.
        foreach (var item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string dir = item.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            string path = Path.Combine(dir, OperatingSystem.IsWindows() ? "git.exe" : "git");
            if (File.Exists(path)) return path;
        }
        throw new IOException("Git is not on PATH.");
    }

    internal string Run(string[] arguments, bool allowMissing = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (string argument in new[] { "--no-optional-locks", "--no-pager", "--no-lazy-fetch",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        using var child = new Process { StartInfo = start };
        try { child.Start(); }
        catch (Win32Exception ex) { throw new IOException("Could not start Git. " + ex.Message, ex); }
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var cancel = timeout.Token.Register(Stop);
        try
        {
            child.StandardInput.Close();
            var errors = ReadError(child.StandardError);
            var data = new StringBuilder();
            var buffer = new char[16384];
            int n;
            while ((n = child.StandardOutput.Read(buffer)) > 0)
            {
                if (data.Length + n > 16 * 1024 * 1024)
                    throw new InvalidDataException("Git output exceeded 16M characters. Reduce the history window.");
                data.Append(buffer, 0, n);
            }
            child.WaitForExit();
            string error = errors.GetAwaiter().GetResult().Trim();
            if (timeout.IsCancellationRequested) throw new IOException("Git timed out.");
            if (child.ExitCode != 0 && !(allowMissing && child.ExitCode == 1))
                throw new IOException(error.Length == 0 ? $"Git exited {child.ExitCode}." : error);
            return data.ToString();
        }
        finally { Stop(); }
    }

    private static async Task<string> ReadError(TextReader reader)
    {
        var buffer = new char[1024];
        var error = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            error.Append(buffer, 0, Math.Min(n, buffer.Length - error.Length));
        return error.ToString();
    }

    internal IEnumerable<string> WorkingChanges()
    {
        // Even status can run a clean filter to check an unstaged file.
        var filters = Run(["config", "--name-only", "-z", "--get-regexp", @"^filter\..*\.(clean|process)$"], true);
        var args = new List<string>();
        foreach (string key in filters.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct())
        {
            if (key.Contains('=')) throw new InvalidDataException("Cannot disable Git filter with '=' in its name.");
            args.AddRange(["-c", key + "=", "-c", key[..key.LastIndexOf('.')] + ".required=false"]);
        }
        args.AddRange(["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--ignore-submodules=dirty"]);
        foreach (string item in Run([.. args]).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.Length < 4 || item[2] != ' ') throw new InvalidDataException("Invalid Git status record.");
            yield return item[3..];
        }
    }
}
