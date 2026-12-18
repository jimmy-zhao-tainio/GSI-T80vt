using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class LispWindowTests
{
    // Use the real STA window, ConPTY, worker, transcript and paint path.
    // The test never takes desktop focus and never synthesizes OS input.
    [Fact]
    public async Task EditEvaluateTransformInspectAndReturnToAPreservedInstrument()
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
        await done.Task.WaitAsync(TimeSpan.FromSeconds(80));
    }

    private static async Task Exercise()
    {
        var folder = Directory.CreateTempSubdirectory("T80-editor-");
        try
        {
            string file = Path.Combine(folder.FullName, "code.lisp");
            const string sentinel = "#.(defparameter *uninvited* 77)\n(boundp '*uninvited*)";
            File.WriteAllText(file, sentinel);
            using var window = new TerminalWindow(["-Lisp", file]);
            window.StartSession();
            var desk = window.Desk;
            var canvas = window.Display;
            var flow = canvas.Transcript;
            var buf = desk.Editor.Buffer;
            async Task Wait()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                while (desk.Busy) await Task.Delay(20, timeout.Token);
            }
            void Replace(string text)
            {
                desk.Key(Keys.Control | Keys.A);
                desk.Paste(text);
            }
            void Render()
            {
                using var bitmap = new Bitmap(canvas.Font.Size.Width, canvas.Font.Size.Height);
                using var g = Graphics.FromImage(bitmap);
                canvas.Paint(g, true, desk.Visible ? desk.Editor : null);
                bool ink = false;
                for (int y = canvas.Area.Top; y < canvas.Area.Top + 16 * canvas.Font.Scale && !ink; y++)
                    for (int x = canvas.Area.Left; x < canvas.Area.Left + 200 && !ink; x++)
                        ink = bitmap.GetPixel(x, y).R > 0;
                Assert.True(ink);
            }
            Assert.True(desk.Visible);
            Assert.Equal(sentinel, buf.Text);
            Render();
            buf.Select(sentinel.IndexOf('\n') + 1, sentinel.Length);
            desk.Key(Keys.Control | Keys.Enter);
            await Wait();
            Assert.Equal("NIL", desk.Editor.Message);
            Assert.True(canvas.Screen.CursorX > 0);
            Replace("(bind-editor :f2 (lambda (s) (concatenate 'string \"(1+ \" s \")\")))");
            desk.Key(Keys.F5);
            await Wait();
            Assert.Equal(":F2", desk.Editor.Message);
            Replace("41");
            desk.Key(Keys.F2);
            await Wait();
            Assert.Equal("(1+ 41)", buf.Selected);
            desk.Key(Keys.Control | Keys.Enter);
            await Wait();
            Assert.Equal("42", desk.Editor.Message);
            desk.Key(Keys.Control | Keys.Z);
            Assert.Equal("41", buf.Text);

            Replace("""
                (defun adjust (n) (1+ n))
                (let ((n 5))
                  (live (lambda () (text (adjust n)))
                        (lambda (k x y part)
                          (declare (ignore x y part))
                          (when (eq k :right) (incf n)))))
                """);
            desk.Key(Keys.F5);
            await Wait();
            Assert.False(desk.Visible, desk.Editor.Message);
            var held = Assert.IsType<Result>(flow.Focus?.Result);
            Render();
            Assert.Equal("6", Assert.Single(held.Frame!.Lines!));
            await desk.Event(held, "RIGHT");
            Assert.Equal("7", Assert.Single(held.Frame!.Lines!));
            desk.Toggle();
            Replace("(defun adjust (n) (* n 10))");
            desk.Key(Keys.Shift | Keys.Enter);
            await Wait();
            desk.Toggle();
            await Wait();
            Assert.Same(held, flow.Focus?.Result);
            Assert.Equal("60", Assert.Single(held.Frame!.Lines!));
            Assert.True(flow.TryLeaveViewer(Keys.Q));
            canvas.Reflow();
            var inline = Assert.Single(flow.Placements, p => p.Tile.Result == held);
            Assert.Equal(canvas.Font.CellHeight, inline.Body.Height);
            Assert.True(canvas.Screen.CursorVisible);
            desk.Toggle();
            Replace("(list '(42 17) :test)");
            await desk.Evaluate();
            desk.Key(Keys.Control | Keys.I);
            await Wait();
            var inspector = Assert.IsType<Result>(flow.Focus?.Result);
            await desk.Event(inspector, "RIGHT");
            await desk.Event(inspector, "DOWN");
            desk.Toggle();
            Replace("*point*");
            await desk.Evaluate();
            Assert.Equal("17", desk.Editor.Message);
            Replace("(+ 2 3)\n ; a comment\n  (error \"broken\")");
            Assert.False(await desk.Evaluate(fromShell: true));
            Assert.True(desk.Visible);
            Assert.Equal("3,3   broken", desk.Editor.Message);
            Assert.Equal(buf.Text.IndexOf("(error", StringComparison.Ordinal), buf.Caret);
            Replace("(+ 6 7)");
            Assert.True(await desk.Evaluate());
            Assert.Equal("13", desk.Editor.Message);
            desk.Key(Keys.Control | Keys.S);
            Assert.Equal("(+ 6 7)", File.ReadAllText(file));
            File.WriteAllText(file, "other editor");
            desk.Key(Keys.Control | Keys.S);
            Assert.Equal("other editor", File.ReadAllText(file));
            Assert.Contains("changed", desk.Editor.Message);
        }
        finally { folder.Delete(true); }
    }
}
