using System.Runtime.InteropServices;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class TrackpadTests
{
    private const uint Vertical = 0x020A, Horizontal = 0x020E;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    private static void Wheel(TerminalWindow window, Rectangle target, uint message, int delta,
        bool shift = false, bool control = false)
    {
        const int MK_SHIFT = 4, MK_CONTROL = 8;
        int modifiers = (shift ? MK_SHIFT : 0) | (control ? MK_CONTROL : 0);
        var p = window.PointToScreen(new(target.Left + target.Width / 2, target.Top + target.Height / 2));
        SendMessage(window.Handle, message, (delta << 16) | modifiers, (p.Y << 16) | (ushort)p.X);
    }

    private static async Task InWindow(Action<TerminalWindow, Action> exercise)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var ui = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(ui);
                using var window = new TerminalWindow(["-NoLink", "-Vi"])
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Location = new(-1100, -600), // Wheel coordinates are signed screen pixels.
                    ClientSize = new(800, 480)
                };
                _ = window.Handle;
                Assert.False(window.Visible);
                window.StartSession();
                Assert.True(window.Editor.Visible);
                using var bitmap = new Bitmap(window.Width, window.Height);
                void Paint() => window.DrawToBitmap(bitmap, window.ClientRectangle);
                var pane = window.Editor.Panes.Current;
                string text = string.Join('\n', Enumerable.Repeat(new string('x', 160), 96));
                pane.Document.Replace(0, 0, text, 0, 0);
                pane.Caret = 0;
                Paint();
                exercise(window, Paint);
                Assert.False(window.Visible);
            }
            catch (Exception ex) { done.SetException(ex); return; }
            done.SetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public Task WheelExtendsHeldSelectionAndOnlyScrollsAfterRelease() => InWindow((window, paint) =>
    {
        var vi = window.Editor;
        var pane = vi.Panes.Current;
        var cell = new Rectangle(pane.Bounds.Location, new Size(window.Display.Font.CellWidth, window.Display.Font.CellHeight));
        int point = ((cell.Top + cell.Height / 2) << 16) | (ushort)(cell.Left + cell.Width / 2);
        SendMessage(window.Handle, 0x0201, 1, point);
        Wheel(window, cell, Vertical, -120);
        Wheel(window, cell, Horizontal, 120);
        paint();
        Assert.Equal((3, 3, 3 * 161 + 3), (pane.Top, pane.Left, pane.Caret));
        SendMessage(window.Handle, 0x0202, 0, point);
        Wheel(window, cell, Vertical, -120);
        paint();
        Assert.Equal((6, 3, 3 * 161 + 3), (pane.Top, pane.Left, pane.Caret));
        string before = pane.Document.Text.ToString();
        vi.Type('d');
        Assert.Equal(before[(3 * 161 + 4)..], pane.Document.Text.ToString());
    });

    [Fact]
    public Task StandaloneMarkdownFramesSurviveWheelBurstsAndResizes() => InWindow((window, paint) =>
    {
        var pane = window.Editor.Panes.Current;
        var source = string.Join("\n\n", Enumerable.Range(1, 150).Select(i => $"**Row {i}**  reading"));
        pane.Document.Replace(0, pane.Document.Text.Length, source, 0, 0);
        Assert.True(pane.ShowMarkdown());
        paint();
        using var display = new WindowPresenter(window.Handle);
        var canvas = window.Display;
        foreach (var size in new[] { new Size(800, 480), new Size(911, 521), new Size(640, 384) })
        {
            window.ClientSize = size;
            canvas.DrawEditor(true, null, window.Editor);
            Wheel(window, pane.Bounds, Vertical, 12000);
            canvas.DrawEditor(true, null, window.Editor);
            var first = canvas.Font.Pixels.ToArray();
            Assert.Equal(0, pane.ReadingRow);
            Assert.True(display.Present(canvas.Font));
            for (int i = 1; i <= 12; i++)
            {
                for (int k = 0; k < 4; k++) Wheel(window, pane.Bounds, Vertical, -30);
                canvas.DrawEditor(true, null, window.Editor);
                Assert.Equal(i * 3, pane.ReadingRow);
                Assert.True(display.Present(canvas.Font));
            }
            Assert.False(canvas.Font.Pixels.SequenceEqual(first));
            Wheel(window, pane.Bounds, Vertical, 1440);
            canvas.DrawEditor(true, null, window.Editor);
            Assert.True(display.Present(canvas.Font));
            Assert.True(canvas.Font.Pixels.SequenceEqual(first));

            var damage = new Rectangle(3, 5, 4, 6);
            var frame = display.Transcript(size, ref damage);
            Assert.Equal(window.ClientRectangle, damage);
            frame.Clear();
            Assert.True(display.Present(frame, damage));
            damage = new Rectangle(3, 5, 4, 6);
            Assert.Same(frame, display.Transcript(size, ref damage));
            using (var graphics = frame.DrawingContext())
            {
                graphics.SetClip(damage);
                graphics.FillRectangle(Brushes.White, window.ClientRectangle);
            }
            Assert.Equal(VgaSurface.White, frame.Pixels[5 * size.Width + 3]);
            Assert.Equal(VgaSurface.Black, frame.Pixels[5 * size.Width + 2]);
            Assert.True(display.Present(frame, damage));
        }
    });

    [Fact]
    public Task VerticalPacketsAccumulateSignedDistanceAndStayScrolledAfterPaint() => InWindow((window, paint) =>
    {
        var pane = window.Editor.Panes.Current;
        void Move(int delta, int expected)
        {
            Wheel(window, pane.Bounds, Vertical, delta);
            paint();
            Assert.Equal(expected, pane.Top);
            Assert.Equal(0, pane.Caret);
        }

        Move(-39, 0);
        Move(-1, 1);
        Move(-120, 4);
        Move(-31, 4);
        Move(30, 4);
        Move(40, 4);
        Move(1, 3);
        Move(120, 0);
        Move(120, 0);
        Move(-40, 1);
        int last = 96 - pane.Rows;
        Move(-12000, last);
        Move(-120, last);
        Move(40, last - 1);
    });

    [Fact]
    public Task HorizontalPacketsMoveRightIndependentlyAndClampAtBothEnds() => InWindow((window, paint) =>
    {
        var pane = window.Editor.Panes.Current;
        Assert.Equal(0, pane.Left);
        void Move(int delta, int expected)
        {
            Wheel(window, pane.Bounds, Horizontal, delta);
            paint();
            Assert.Equal(expected, pane.Left);
            Assert.Equal(0, pane.Caret);
        }

        Move(-120, 0);
        Move(39, 0);
        Wheel(window, pane.Bounds, Vertical, -39);
        Move(1, 1);
        Assert.Equal(0, pane.Top);
        Wheel(window, pane.Bounds, Vertical, -1);
        Move(120, 4);
        Assert.Equal(1, pane.Top);
        Move(12, 4);
        Move(-51, 4);
        Move(-1, 3);
        Move(-120, 0);
        int last = 160 - pane.Bounds.Width / window.Display.Font.CellWidth;
        Move(12000, last);
        Move(120, last);
        Move(-40, last - 1);
        Assert.Equal(1, pane.Top);
    });

    [Fact]
    public Task ShiftWheelPansSidewaysAndRepaintsKeepTheCaretInTheSameCell() => InWindow((window, paint) =>
    {
        var pane = window.Editor.Panes.Current;
        int at = pane.Document.Text.Start(4) + 8;
        pane.Caret = at;
        paint();
        Wheel(window, pane.Bounds, Vertical, -120);
        Wheel(window, pane.Bounds, Vertical, -39, shift: true);
        Assert.Equal((3, 0), (pane.Top, pane.Left));
        Wheel(window, pane.Bounds, Vertical, -81, shift: true);
        Assert.Equal((3, 3), (pane.Top, pane.Left));

        // The hidden window has no focus. Request the focused paint path
        // offscreen and check that only the expected VGA cell is inverted.
        var canvas = window.Display;
        using var bitmap = new Bitmap(window.Width, window.Height);
        using var g = Graphics.FromImage(bitmap);
        foreach (bool cursor in new[] { true, false, true })
        {
            paint();
            canvas.Paint(g, cursor, vi: window.Editor);
            Assert.Equal((3, 3, at), (pane.Top, pane.Left, pane.Caret));
            for (int y = pane.Bounds.Top; y < pane.Bounds.Bottom; y += canvas.Font.CellHeight)
            for (int x = pane.Bounds.Left; x < pane.Bounds.Right; x += canvas.Font.CellWidth)
            {
                bool here = x == pane.Bounds.Left + 5 * canvas.Font.CellWidth &&
                    y == pane.Bounds.Top + canvas.Font.CellHeight;
                Assert.Equal(cursor && here ? VgaSurface.White : VgaSurface.Black, bitmap.GetPixel(x, y).ToArgb());
            }
        }
        Wheel(window, pane.Bounds, Vertical, 120, shift: true);
        paint();
        Assert.Equal((3, 0, at), (pane.Top, pane.Left, pane.Caret));
    });

    [Fact]
    public Task AVerticalStepAdvancesOneWrappedRowEvenWithSidewaysInput() => InWindow((window, paint) =>
    {
        var pane = window.Editor.Panes.Current;
        pane.SoftWrap = true;
        paint();
        Wheel(window, pane.Bounds, Horizontal, 120);
        Wheel(window, pane.Bounds, Vertical, -40);
        paint();
        Assert.Equal((0, 0, 0), (pane.Top, pane.Left, pane.Caret));
        // The viewport starts partway through the same logical line.
        pane.Pick(0, 0);
        Assert.Equal(pane.Bounds.Width / window.Display.Font.CellWidth, pane.Caret);
    });

    [Fact]
    public Task WheelingAnInactiveSplitLeavesTheActivePaneAndBothCaretsAlone() => InWindow((window, paint) =>
    {
        var panes = window.Editor.Panes;
        var first = panes.Current;
        panes.Split(true);
        var second = panes.Current;
        second.Caret = 5;
        paint();

        Wheel(window, first.Bounds, Vertical, -120);
        Wheel(window, first.Bounds, Horizontal, 80);
        paint();
        Assert.Same(second, panes.Current);
        Assert.Equal((3, 0), (first.Top, second.Top));
        Assert.Equal((2, 0), (first.Left, second.Left));
        Assert.Equal((0, 5), (first.Caret, second.Caret));
    });

    [Fact]
    public Task ExplorerWheelMovesTheHighlightAndLeavesTheSourceStill() => InWindow((window, paint) =>
    {
        var directory = Directory.CreateTempSubdirectory("t80-wheel-");
        try
        {
            var vi = window.Editor;
            string FileName(string name) => Path.Combine(directory.FullName, name + ".txt");
            for (int i = 0; i < 6; i++) File.WriteAllText(FileName("item" + i), "item " + i);
            File.WriteAllText(FileName("source"), vi.Panes.Current.Document.Text.ToString());
            vi.Open(FileName("source"));
            var pane = vi.Panes.Current;
            var original = pane.Document;
            paint();
            Assert.True(original.Text.Lines > pane.Rows);
            foreach (char c in ":e ") vi.Type(c);
            vi.Key(Keys.Tab);
            Assert.True(vi.Exploring);
            paint();

            var area = window.Display.Area;
            int height = window.Display.Font.CellHeight;
            var panel = new Rectangle(area.Left, area.Bottom - 3 * height, area.Width, height);
            Wheel(window, panel, Vertical, -39);
            Wheel(window, panel, Vertical, -81);
            paint();
            Assert.Same(original, pane.Document);
            Assert.Equal((0, 0, 0), (pane.Top, pane.Left, pane.Caret));
            vi.Key(Keys.Enter);
            Assert.False(vi.Exploring);
            Assert.Equal(FileName("item3"), vi.Panes.Current.Document.Path);
        }
        finally { directory.Delete(true); }
    });

    [Fact]
    public Task MatrixWheelAnchorsZoomAtThePointerAndControlWheelOnlyChangesGain() => InWindow((window, paint) =>
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(file, Enumerable.Range(1, 191).Select(i => $"sample {i}"));
            var vi = window.Editor;
            var pane = vi.Panes.Current;
            var text = pane.Document.Text;
            foreach (char c in ":corr " + file) vi.Type(c);
            vi.Key(Keys.Enter);
            // The scan posts its completion back to this hidden window's STA.
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return vi.ScanPending.IsCompleted;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(vi.Correlating, vi.Message);
            paint();

            var matrix = vi.Matrix!;
            var camera = matrix.Camera;
            var bounds = camera.Bounds;
            var point = new Point(bounds.Left + bounds.Width / 4, bounds.Top + 2 * bounds.Height / 3);
            var target = new Rectangle(point, new Size(1, 1));
            double X() => camera.Left + (point.X - bounds.Left + .5) * camera.StepX;
            double Y() => camera.Top + (point.Y - bounds.Top + .5) * camera.StepY;
            double x = X(), y = Y(), gain = matrix.GainDb;
            Wheel(window, target, Vertical, 120, control: true);
            paint();
            Assert.Equal(gain + 3, matrix.GainDb, 8);
            Assert.Equal(1d, camera.Zoom);
            Wheel(window, target, Vertical, 120);
            paint();
            Assert.True(camera.Zoom > 1);
            Assert.Equal(x, X(), 8);
            Assert.Equal(y, Y(), 8);
            Assert.Equal(((int)x, (int)y), (camera.X, camera.Y));
            Assert.Equal(gain + 3, matrix.GainDb, 8);

            var zoomed = (camera.Zoom, camera.Left, camera.Top);
            Wheel(window, target, Vertical, -40, control: true);
            Assert.Equal(gain + 2, matrix.GainDb, 8);
            Wheel(window, target, Vertical, -80, control: true);
            paint();
            Assert.Equal(gain, matrix.GainDb, 8);
            Assert.Equal(zoomed, (camera.Zoom, camera.Left, camera.Top));
            Wheel(window, target, Vertical, -120);
            paint();
            Assert.Equal(1d, camera.Zoom, 8);
            vi.Key(Keys.Escape);
            paint();
            Assert.False(vi.Correlating);
            Assert.Same(pane, vi.Panes.Current);
            Assert.Same(text, pane.Document.Text);
            Assert.Equal((0, 0, 0), (pane.Top, pane.Left, pane.Caret));
        }
        finally { File.Delete(file); }
    });

    [Fact]
    public Task ListenRoutesShiftWheelToFrequencyAndWheelUpMagnifies() => InWindow((window, paint) =>
    {
        window.Editor.Toggle();
        var view = new Audio.ListenView(() => { });
        var tape = new Audio.SampleTape(48000);
        tape.Append(new float[96000]);
        view.Load(tape);
        window.Display.Transcript.InsertLive(view);
        window.Display.Reflow();
        paint();
        var field = view.Field;
        Assert.False(field.IsEmpty);
        double high = view.HzAt(field.Top);
        var frames = (view.FrameAt(field.Left), view.FrameAt(field.Right - 1));
        Wheel(window, field, Vertical, 120, shift: true);
        Assert.True(view.HzAt(field.Top) < high);
        Assert.Equal(frames, (view.FrameAt(field.Left), view.FrameAt(field.Right - 1)));
        Wheel(window, field, Vertical, -120, shift: true);
        Assert.Equal(high, view.HzAt(field.Top), 6);
        Wheel(window, field, Vertical, 120, control: true);
        Assert.Equal(high, view.HzAt(field.Top), 6);
        Assert.True(view.Span < tape.End);
        Wheel(window, field, Vertical, 120);
        Assert.True(view.HzAt(field.Top) < high);
    });

    [Fact]
    public Task WheelUpMagnifiesTheNetworkAndWheelDownRetracesIt() => InWindow((window, paint) =>
    {
        window.Editor.Toggle();
        using var session = new Lisp.LispSession();
        // Two unlabelled stations at opposite ends of a horizontal diameter.
        var graph = new Lisp.NetworkScene([new("A", "", "", 4), new("B", "", "", 4)], [], "bundle");
        var reply = new Lisp.Reply(View: new Lisp.Panel("network", Network: graph));
        var result = new Lisp.Result(session, session.Generation, reply, "");
        var canvas = window.Display;
        canvas.Transcript.InsertResult(result);
        canvas.Reflow();
        paint();
        var body = Assert.Single(canvas.Transcript.Placements).Body;
        using var bitmap = new Bitmap(canvas.Font.Size.Width, canvas.Font.Size.Height);
        using var graphics = Graphics.FromImage(bitmap);
        int Span()
        {
            paint();
            canvas.Font.Present(graphics);
            int y = body.Top + (body.Height / canvas.Font.CellHeight - 1) * canvas.Font.CellHeight / 2;
            var lit = Enumerable.Range(body.Left, body.Width).Where(x => bitmap.GetPixel(x, y).R > 64).ToArray();
            Assert.NotEmpty(lit);
            return lit[^1] - lit[0];
        }
        int original = Span();
        Wheel(window, body, Vertical, 60);
        int half = Span();
        Assert.True(half > original, $"Wheel up changed span from {original} to {half}.");
        Wheel(window, body, Vertical, 60);
        Assert.True(Span() > half);
        Wheel(window, body, Vertical, -120);
        Assert.InRange(Span(), original - 1, original + 1);
    });

    [Fact]
    public Task ScrollbackPreservesSubpixelInputAndReturnsToTheSameRow() => InWindow((window, paint) =>
    {
        window.Editor.Toggle();
        var canvas = window.Display;
        canvas.Screen.Feed(string.Concat(Enumerable.Repeat("data\r\n", 120)));
        canvas.Reflow();
        var flow = canvas.Transcript;
        var origin = flow.Lines[0];
        Assert.True(origin.Index > 3);
        long offset = 0;
        for (int i = 0; i < 120; i++)
        {
            Wheel(window, canvas.Area, Vertical, 1);
            var first = flow.Lines[0];
            long next = (origin.Index - first.Index) * canvas.Font.CellHeight + first.Y - origin.Y;
            Assert.InRange(next, offset, 3L * canvas.Font.CellHeight);
            offset = next;
        }
        paint();
        Assert.Equal(origin with { Index = origin.Index - 3 }, flow.Lines[0]);
        Assert.False(flow.Following);
        Wheel(window, canvas.Area, Horizontal, 120);
        Assert.Equal(origin with { Index = origin.Index - 3 }, flow.Lines[0]);
        Wheel(window, canvas.Area, Vertical, -120);
        paint();
        Assert.Equal(origin, flow.Lines[0]);
        Assert.True(flow.Following);
    });

    [Fact]
    public Task LispEditorUsesTheSameVerticalThreshold() => InWindow((window, paint) =>
    {
        var desk = window.Desk;
        desk.Toggle();
        desk.Editor.Open("a\nb\nc\nd\n" + string.Concat(Enumerable.Repeat("e\n", 96)));
        paint();
        var area = window.Display.Area;
        Wheel(window, area, Vertical, -39);
        Wheel(window, area, Vertical, -1);
        paint();
        Assert.Equal(0, desk.Editor.Buffer.Caret);
        desk.Editor.Pick(area.Location, false);
        Assert.Equal(2, desk.Editor.Buffer.Caret);
    });
}
