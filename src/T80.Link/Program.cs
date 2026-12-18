using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace T80.Link;

internal static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, TokenAccessLevels access,
        out SafeAccessTokenHandle token);

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenStatistics
    {
        internal long TokenId, AuthenticationId, ExpirationTime;
        internal uint Type, Impersonation, DynamicCharged, DynamicAvailable, GroupCount, PrivilegeCount;
        internal long ModifiedId;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out TokenStatistics statistics, int length, out int returned);

    private static async Task<int> Main(string[] args)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            if (args is ["list"])
            {
                foreach (var target in Process.GetProcessesByName("t80"))
                {
                    using (target)
                    {
                        try
                        {
                            if (SameLogon(target, self.SessionId, identity) &&
                                target.MainModule?.FileName is { } path &&
                                Path.GetFileName(path).Equals("t80.exe", StringComparison.OrdinalIgnoreCase))
                                Console.WriteLine(JsonSerializer.Serialize(new { pid = target.Id, path, state = State(target.Id) }));
                        }
                        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                            or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
                        {
                            // Terminals can exit or be inaccessible while enumerating.
                        }
                    }
                }
                return 0;
            }

            if (args.Length != 1 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture,
                    out int pid) || pid <= 0)
            {
                Console.Error.WriteLine("Usage: t80-link list | t80-link PID");
                return 2;
            }

            using var terminal = Process.GetProcessById(pid);
            // A terminal hosted by dotnet or a test runner has a different
            // executable name. Explicit targets must still prove their PID.
            if (!SameLogon(terminal, self.SessionId, identity))
                throw new UnauthorizedAccessException("Expected a terminal in this logon session.");
            await Connect(terminal, identity.User!);
            return 0;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            Console.Error.WriteLine("t80-link: Invalid UTF-8 JSON line.");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or Win32Exception or InvalidOperationException or TimeoutException
            or WaitHandleCannotBeOpenedException)
        {
            Console.Error.WriteLine($"t80-link: {ex.Message}");
            return 1;
        }
    }

    private static string State(int pid)
    {
        if (!EventWaitHandle.TryOpenExisting($@"Local\gsi-t80-link-status-v1-{pid}", out var status))
            return "off";
        using (status) return status.WaitOne(0) ? "linked" : "armed";
    }

    private static long Logon(SafeAccessTokenHandle token)
    {
        const int statistics = 10; // TOKEN_INFORMATION_CLASS.TokenStatistics
        if (!GetTokenInformation(token, statistics, out var info, Marshal.SizeOf<TokenStatistics>(), out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info.AuthenticationId;
    }

    private static bool SameLogon(Process process, int session, WindowsIdentity identity)
    {
        if (process.SessionId != session) return false;

        // A single account may have several distinct logons. Keep the process
        // handle open through the handshake so a recycled PID cannot take over.
        if (!OpenProcessToken(process.SafeHandle, TokenAccessLevels.Query, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User == owner.User && Logon(identity.AccessToken) == Logon(token);
    }

    private sealed record Hello(string type, int version, int pid);

    private static async Task Connect(Process terminal, SecurityIdentifier user)
    {
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create($"gsi-t80-link-v1-{terminal.Id}", PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance | PipeOptions.Asynchronous,
            65536, 65536, security);
        // Keep the signal alive if T80 is still starting or temporarily off.
        // No terminal contents pass through this event.
        using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset,
                   $@"Local\gsi-t80-link-wake-v1-{terminal.Id}"))
        {
            wake.Set();
            Console.Error.WriteLine($"Waiting for terminal {terminal.Id}.");
            await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int client))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (client != terminal.Id || terminal.HasExited)
            throw new UnauthorizedAccessException("Unexpected pipe client.");

        var events = new JsonLines(pipe, 16 * 1024 * 1024);
        var hello = await events.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        if (hello.IsEmpty || JsonSerializer.Deserialize<Hello>(hello.Span) != new Hello("hello", 1, terminal.Id))
            throw new InvalidDataException("Expected a version 1 hello from the requested terminal.");
        var stdout = Console.OpenStandardOutput();
        await stdout.WriteAsync(hello);
        await stdout.FlushAsync();

        // Windows stdin can block synchronously, including inside ReadAsync.
        // Leave that read on a background thread. A terminal disconnect must
        // end this one-shot process even when the operator never writes again.
        var requests = Task.Run(() => ForwardRequests(pipe));
        var replies = ForwardEvents(events, stdout);
        if (await Task.WhenAny(replies, requests) == replies)
            await replies;
        else
        {
            await requests;
            await replies.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task ForwardRequests(Stream pipe)
    {
        var commands = new JsonLines(Console.OpenStandardInput(), 65536);
        while (true)
        {
            var line = await commands.ReadAsync();
            bool done = line.IsEmpty || JsonLines.Matches(line, "op"u8, "detach"u8);
            if (line.IsEmpty) line = "{\"op\":\"detach\"}\n"u8.ToArray();
            await pipe.WriteAsync(line);
            await pipe.FlushAsync();
            if (done) return;
        }
    }

    private static async Task ForwardEvents(JsonLines source, Stream stdout)
    {
        while (true)
        {
            var line = await source.ReadAsync();
            if (line.IsEmpty) return;
            bool done = JsonLines.Matches(line, "type"u8, "bye"u8);
            await stdout.WriteAsync(line);
            await stdout.FlushAsync();
            if (done) return;
        }
    }
}
