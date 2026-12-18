using System.Runtime.InteropServices;
using Xunit;

namespace T80.Tests;

public sealed class StartupTests
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [Fact]
    public async Task FirstBackgroundErasePaintsBlackBeforeTheShellStarts()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new TerminalWindow(["-NoLink", "-NoProfile"]);
                var handle = window.Handle;
                Assert.False(window.Visible);
                // Simulate the initial Windows erase on a white surface. DrawToBitmap
                // would also request WM_PAINT, hiding a missed erase before OnShown.
                using var frame = new Bitmap(window.ClientSize.Width, window.ClientSize.Height);
                using var graphics = Graphics.FromImage(frame);
                graphics.Clear(Color.White);
                var dc = graphics.GetHdc();
                const uint wmEraseBackground = 0x0014;
                try { Assert.NotEqual(0, SendMessage(handle, wmEraseBackground, dc, 0)); }
                finally { graphics.ReleaseHdc(dc); }

                foreach (int y in new[] { 0, frame.Height / 2, frame.Height - 1 })
                foreach (int x in new[] { 0, frame.Width / 2, frame.Width - 1 })
                    Assert.Equal(Color.Black.ToArgb(), frame.GetPixel(x, y).ToArgb());
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
