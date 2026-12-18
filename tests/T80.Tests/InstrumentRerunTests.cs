using T80.Lisp;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class InstrumentRerunTests
{
    [Theory]
    [InlineData("-Vi")]
    [InlineData("-Lisp")]
    public async Task F5ReplacesTheRunningInstrumentWhileF6ReturnsToItsLiveState(string mode)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var ui = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(ui);
            ui.Post(async _ =>
            {
                try { await Exercise(mode); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { Application.ExitThread(); }
            }, null);
            Application.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
    }

    private static async Task Exercise(string mode)
    {
        var folder = Directory.CreateTempSubdirectory("t80-rerun-");
        try
        {
            string path = Path.Combine(folder.FullName, "counter.lisp");
            string earlier = Path.Combine(folder.FullName, "earlier.lisp");
            File.WriteAllText(earlier, "(let ((n 0))\n  (declare (ignore n))\n  (text \"earlier\"))");
            File.WriteAllText(path, """
                (let ((n 0))
                  (live (lambda () (text n))
                        (lambda (key x y part)
                          (declare (ignore x y part))
                          (when (eq key :right) (incf n)))))
                """);
            using var window = new TerminalWindow(["-NoLink", mode, earlier]);
            _ = window.Handle;
            window.StartSession();
            var vi = window.Editor;
            var desk = window.Desk;
            var canvas = window.Display;
            var flow = canvas.Transcript;
            var image = desk.Image;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            int currentHandle = 0;
            image.Replied += reply => { if (reply.Handle != 0) currentHandle = reply.Handle; };

            async Task Press(Keys key)
            {
                var msg = Message.Create(window.Handle, 0x100, (nint)key, 0);
                Assert.True(window.PreProcessMessage(ref msg), key.ToString());
                await vi.Pending;
                while (desk.Busy) await Task.Delay(10, timeout.Token);
                canvas.Reflow();
            }
            void Source()
            {
                Assert.Equal(mode == "-Vi", vi.Visible);
                Assert.Equal(mode == "-Lisp", desk.Visible);
            }
            void EditCounter()
            {
                if (vi.Visible)
                {
                    foreach (char ch in "0f0r4") vi.Type(ch);
                }
                else
                {
                    var buffer = desk.Editor.Buffer;
                    int at = buffer.Text.IndexOf('0');
                    buffer.Select(at, at + 1);
                    desk.Type('4');
                }
            }
            Result Focused(string value)
            {
                Assert.False(vi.Visible, vi.Message);
                Assert.False(desk.Visible, desk.Editor.Message);
                var result = Assert.IsType<Result>(flow.Focus?.Result);
                Assert.False(result.Released);
                Assert.Null(result.Error);
                Assert.Equal(value, Assert.Single(result.Frame!.Lines!));
                return result;
            }

            // Same shell prompt and first line, but a different source buffer.
            while (canvas.Screen.CursorX == 0) await Task.Delay(10, timeout.Token);
            Source();
            await Press(Keys.F5);
            var history = Focused("earlier");
            await Press(Keys.F6);
            Source();
            if (vi.Visible) vi.Open(path);
            else Assert.True(desk.Open(path), desk.Editor.Message);
            await Press(Keys.F5);
            var active = Focused("0");
            foreach (bool edit in new[] { false, true })
            {
                int previous = currentHandle;
                Assert.True(previous > 0);
                await Press(Keys.Right);
                Assert.Same(active, Focused("1"));
                await Press(Keys.F6);
                Source();
                await Press(Keys.F6);
                Assert.Same(active, Focused("1"));
                Assert.Equal(previous, currentHandle);

                await Press(Keys.F6);
                Source();
                if (edit) EditCounter();
                await Press(Keys.F5);
                var next = Focused(edit ? "4" : "0");
                Assert.NotEqual(previous, currentHandle);
                Assert.True(active.Released, "F5 left the superseded instrument in the transcript.");
                var stale = await image.Ask(new("event", Handle: previous));
                Assert.Equal("Instrument released.", stale.Error);
                active = next;
            }
            await Press(Keys.Right);
            Assert.Same(active, Focused("5"));
            await Press(Keys.Escape);
            Assert.Null(flow.Focus);
            Assert.Collection(flow.Placements,
                first => Assert.Same(history, first.Tile.Result),
                last => Assert.Same(active, last.Tile.Result));
            await history.Send("");
            Assert.False(history.Released);
            Assert.Null(history.Error);
            Assert.Equal("earlier", Assert.Single(history.Frame!.Lines!));
            Assert.False(window.Visible);
        }
        finally { folder.Delete(true); }
    }
}
