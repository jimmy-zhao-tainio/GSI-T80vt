namespace T80.Terminal;

// Owned by one window for as long as local attachment is enabled. Waiting
// costs no polling or blocked worker. Neither event authorizes a connection.
internal sealed class ShellLinkListener(Func<Action, ShellLink> create) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private EventWaitHandle? wake, status;
    internal ShellLink? Current { get; private set; }

    internal async Task Run()
    {
        var token = stop.Token;
        try
        {
            wake = new EventWaitHandle(false, EventResetMode.AutoReset,
                $@"Local\gsi-t80-link-wake-v1-{Environment.ProcessId}");
            status = new EventWaitHandle(false, EventResetMode.ManualReset,
                $@"Local\gsi-t80-link-status-v1-{Environment.ProcessId}");
            status.Reset();
            while (!token.IsCancellationRequested)
            {
                await WaitForRequest(wake, token);
                token.ThrowIfCancellationRequested();
                bool attached = false;
                Current = create(() =>
                {
                    if (token.IsCancellationRequested) return;
                    if (Current?.Connected == true)
                    {
                        attached = true;
                        status.Set();
                    }
                    else status.Reset();
                });
                await Current.Run();
                Current = null;
                // Limit retries on spurious signals and failed verification.
                if (!attached) await Task.Delay(150, token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or UnauthorizedAccessException
            or IOException or WaitHandleCannotBeOpenedException)
        { /* Losing the link must not take down PowerShell. */ }
        finally { Dispose(); stop.Dispose(); }
    }

    private static async Task WaitForRequest(WaitHandle wake, CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => ready.TrySetResult(),
            null, Timeout.Infinite, executeOnlyOnce: true);
        try { await ready.Task.WaitAsync(token); }
        finally { registration.Unregister(null); }
    }

    public void Dispose()
    {
        if (stop.IsCancellationRequested) return;
        stop.Cancel();
        Current?.Dispose();
        status?.Dispose();
        wake?.Dispose();
    }
}
