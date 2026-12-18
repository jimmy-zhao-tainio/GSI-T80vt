using T80.Lisp;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class ViWindowTests
{
    [Fact]
    public async Task EditAndRunOnTheActualWindowWithASharedLispImage()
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
        await done.Task.WaitAsync(TimeSpan.FromSeconds(90));
    }

    private static async Task Exercise()
    {
        var dir = Directory.CreateTempSubdirectory("t80-vi-live-");
        try
        {
            string path = Path.Combine(dir.FullName, "buffer.lisp");
            const string original = "alpha beta\n#.(defparameter *surprise* 1)\n";
            File.WriteAllText(path, original);
            using var window = new TerminalWindow(["-NoLink", "-NoProfile"]);
            window.FormBorderStyle = FormBorderStyle.None;
            window.StartSession();
            var vi = window.Editor;
            vi.Open(path);
            var lisp = window.Desk;
            var document = vi.Panes.Current.Document;
            string Body() => document.Text.ToString();
            Assert.True(vi.Visible);
            Assert.False(lisp.Visible);

            void Enter(string text)
            {
                foreach (char ch in text)
                    if (ch == '\e') vi.Key(Keys.Escape);
                    else if (ch == '\n') vi.Key(Keys.Enter);
                    else vi.Type(ch);
            }
            async Task Eval(string code)
            {
                Enter(":eval " + code + "\n");
                await vi.Pending;
            }
            void Render()
            {
                using var frame = new Bitmap(window.Width, window.Height);
                window.DrawToBitmap(frame, window.ClientRectangle);
                foreach (var pane in vi.Panes.All)
                {
                    bool ink = false;
                    for (int y = pane.Bounds.Top; !ink && y < pane.Bounds.Top + 16 * window.Display.Font.Scale; y++)
                        for (int x = pane.Bounds.Left; x < pane.Bounds.Right; x++)
                            if (frame.GetPixel(x, y).R > 0) { ink = true; break; }
                    Assert.True(ink);
                }
            }

            Enter(":vsplit\n");
            Render();
            await Eval("(boundp '*surprise*)");
            Assert.Equal("NIL", vi.Message);
            string tools = Path.Combine(AppContext.BaseDirectory, "samples", "vi-tools.lisp");
            Enter(":source " + tools + "\n");
            await vi.Pending;
            Assert.Equal("\"gu\"", vi.Message);
            Enter(":new\ni");
            vi.Paste("a=1\n\nlonger=    x=y\n; keep\nz= 3");
            Enter("\e:%align\n");
            await vi.Pending;
            const string aligned = "a      = 1\n\nlonger = x=y\n; keep\nz      = 3";
            Assert.Equal(aligned, vi.Panes.Current.Document.Text.ToString());
            Enter("uggVGga");
            await vi.Pending;
            Assert.Equal(aligned, vi.Panes.Current.Document.Text.ToString());
            Enter(":q!\n");
            Assert.Same(document, vi.Panes.Current.Document);
            await Eval("(vi-command \"upper\" #'string-upcase)");
            Enter("v4l:upper\n");
            await vi.Pending;
            Assert.Equal("ALPHA beta\n#.(defparameter *surprise* 1)\n", Body());
            Render();
            Enter("u");
            Assert.Equal(original, Body());

            lisp.Toggle();
            lisp.Paste("(vi-bind \"K\" (lambda (s) (concatenate 'string \"!\" s)))");
            await lisp.Evaluate();
            lisp.Toggle();
            Enter("K");
            await vi.Pending;
            Assert.Equal("!" + original, Body());
            Enter("u");
            Assert.False(vi.Dirty);

            // Deliberately leave a transform in flight. Synchronous native
            // input in this same STA turn must win even if Lisp returns fast.
            await Eval("(vi-bind \"K\" (lambda (s) (sleep 0.1) (string-upcase s)))");
            Enter("KA!\e");
            Assert.Equal("alpha beta!\n#.(defparameter *surprise* 1)\n", Body());
            await vi.Pending;
            Assert.Equal("alpha beta!\n#.(defparameter *surprise* 1)\n", Body());

            Enter("K");
            lisp.Reset();
            await vi.Pending;
            Assert.True(vi.Dirty);
            Enter("K:upper\n");
            Assert.Contains("Unknown command", vi.Message);
            Render();
            window.Close();
            Assert.False(window.IsDisposed);
            Assert.True(vi.Visible);
            Assert.Contains("Unsaved", vi.Message);

            await Eval("(text \"alive\")");
            Assert.False(vi.Visible, vi.Message);
            Assert.Equal("alive", Assert.Single(Assert.IsType<Result>(window.Display.Transcript.Focus?.Result).Frame!.Lines!));
            var f6 = Message.Create(window.Handle, 0x100, (nint)Keys.F6, 0);
            Assert.True(window.PreProcessMessage(ref f6));
            Assert.True(vi.Visible);
            Assert.Equal(2, vi.Panes.All.Count);
            Assert.True(window.PreProcessMessage(ref f6));
            Assert.False(vi.Visible);
            Assert.True(window.PreProcessMessage(ref f6));
            Assert.True(vi.Visible);
            Enter(":wqa\n");
            await Task.Yield();
            Assert.False(window.IsDisposed);
            Assert.False(vi.Visible, vi.Message);
            Assert.Null(window.Display.Transcript.Focus);
            Assert.Null(vi.Message);
            Assert.Equal("alpha beta!\n#.(defparameter *surprise* 1)\n", File.ReadAllText(path));
            Assert.True(window.Display.Screen.CursorX > 0);
        }
        finally { dir.Delete(true); }
    }
}
