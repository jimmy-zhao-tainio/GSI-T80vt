using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class ViLaunchQuitTests
{
    [Theory]
    [InlineData(null, "q")]         // Open with a bare file path.
    [InlineData("-Vi", "q")]
    [InlineData("-Vi", "q!")]
    [InlineData("-Vi", "wq")]
    [InlineData("-Vim", "q")]
    [InlineData("-NoProfile", "q")] // Open Vi inside an existing terminal.
    public async Task OnlyTheLastQuitOfAStandaloneEditorClosesTheWindow(string? launch, string quit)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var ui = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(ui);
                Exercise(launch, quit);
            }
            catch (Exception ex) { done.SetException(ex); return; }
            done.SetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void Exercise(string? launch, string quit)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "original");
            bool shell = launch == "-NoProfile";
            using var window = new TerminalWindow(launch switch
            {
                null => ["-NoLink", path],
                "-NoProfile" => ["-NoLink", "-NoProfile"],
                _ => ["-NoLink", launch, path]
            });
            _ = window.Handle;
            window.StartSession();
            var vi = window.Editor;
            var canvas = window.Display;
            if (shell) vi.Open(path);
            Assert.True(vi.Visible);
            Assert.Equal(path, vi.Panes.Current.Document.Path);

            void Ex(string command)
            {
                foreach (char ch in ":" + command) vi.Type(ch);
                Assert.True(vi.Key(Keys.Enter));
                Application.DoEvents(); // Flush a close posted by the command handler.
            }

            Ex("vsplit");
            Assert.Equal(2, vi.Panes.All.Count);
            Ex("q");
            Assert.False(window.IsDisposed);
            Assert.True(vi.Visible);
            Assert.Single(vi.Panes.All);
            if (quit != "q")
            {
                vi.Type('i');
                vi.Type('X');
                vi.Key(Keys.Escape);
                Ex("q");
                Assert.False(window.IsDisposed);
                Assert.True(vi.Visible);
                Assert.Contains("Unsaved", vi.Message);
                Assert.Equal("Xoriginal", vi.Panes.Current.Document.Text.ToString());
            }

            Ex(quit);
            Assert.False(vi.Visible);
            Assert.Equal(!shell, window.IsDisposed);
            if (shell)
            {
                Assert.Same(canvas, window.Display);
                Assert.False(window.Desk.Visible);
                Assert.Null(canvas.Transcript.Focus);
            }
            Assert.Equal(quit == "wq" ? "Xoriginal" : "original", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }
}
