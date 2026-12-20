using System.Runtime.InteropServices;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class ViMouseSelectionTests
{
    private const uint Move = 0x0200, Down = 0x0201, Up = 0x0202;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    private static void Mouse(TerminalWindow window, uint message, Point p) =>
        SendMessage(window.Handle, message, message == Up ? 0 : 1, (p.Y << 16) | (ushort)p.X);

    private static async Task InWindow(Action<TerminalWindow, Bitmap, Action> exercise)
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
                    ClientSize = new(800, 480)
                };
                _ = window.Handle;
                window.StartSession();
                using var frame = new Bitmap(window.Width, window.Height);
                exercise(window, frame, () => window.DrawToBitmap(frame, window.ClientRectangle));
                Assert.False(window.Visible);
            }
            catch (Exception ex) { done.SetException(ex); return; }
            done.SetResult();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("q")]
    [InlineData("Esc")]
    [InlineData("Enter")]
    public Task LeavingTheMapRestoresTheStationaryPointer(string exit) => InWindow((window, _, paint) =>
    {
        var vi = window.Editor;
        vi.Open(Path.Combine(AppContext.BaseDirectory, "samples", "vi-correlator.lisp"));
        paint();
        var bounds = vi.Panes.Current.Bounds;
        void Map(string path)
        {
            foreach (char ch in ":corr" + path) vi.Type(ch);
            vi.Key(Keys.Enter);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                return vi.ScanPending.IsCompleted;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(vi.Correlating, vi.Message);
            paint();
        }

        Map(" vi-correlator.lisp");
        Mouse(window, Move, new Point(bounds.Left + 12, bounds.Top + 12));
        Assert.Equal(Cursors.Cross, window.Cursor);
        if (exit == "q") vi.Type('q');
        else vi.Key(exit == "Esc" ? Keys.Escape : Keys.Enter);
        paint();
        Assert.False(vi.Correlating);
        Assert.Equal(Cursors.IBeam, window.Cursor);

        Map("");
        Assert.Equal(Cursors.Cross, window.Cursor);
        var left = vi.Panes.All[0].Bounds;
        // After Enter the divider occupies the column just beyond the left pane.
        var point = exit == "Enter" ? new Point(left.Right, left.Top + 1) : new Point(left.Left + 1, left.Bottom);
        Mouse(window, Move, point);
        vi.Type('q');
        paint();
        Assert.Null(vi.Panes.Hit(point));
        Assert.Equal(Cursors.Default, window.Cursor);
    });

    [Fact]
    public Task DragMakesAnInclusiveVisualSelectionInThePressedPane() => InWindow((window, frame, paint) =>
    {
        var vi = window.Editor;
        var pane = vi.Panes.Current;
        var doc = pane.Document;
        const string original = "abcdefg\nA\tBC\nzxcv";
        doc.Replace(0, 0, original, 0, 0);
        pane.Caret = 0;
        paint();
        int w = window.Display.Font.CellWidth, h = window.Display.Font.CellHeight;
        Point Cell(int x, int y = 0) => new(pane.Bounds.Left + x * w + w / 2, pane.Bounds.Top + y * h + h / 2);
        void Drag(Point from, Point to)
        {
            Mouse(window, Down, from);
            Mouse(window, Move, to);
            Mouse(window, Up, to);
            Assert.False(window.Capture);
            paint();
        }
        void DeleteAndUndo(string expected)
        {
            vi.Type('d');
            Assert.Equal(expected, doc.Text.ToString());
            vi.Type('u');
            Assert.Equal(original, doc.Text.ToString());
            paint();
        }

        Drag(Cell(2), Cell(2));
        Assert.Equal(2, pane.Caret);
        vi.Type('d'); // In normal mode d still needs a motion.
        Assert.Equal(original, doc.Text.ToString());
        vi.Key(Keys.Escape);

        Drag(Cell(1), Cell(4));
        Assert.Equal(4, pane.Caret);
        for (int i = 0; i < 7; i++)
            Assert.Equal(i is >= 1 and <= 4 ? VgaSurface.White : VgaSurface.Black,
                frame.GetPixel(pane.Bounds.Left + i * w, pane.Bounds.Top).ToArgb());
        DeleteAndUndo("afg\nA\tBC\nzxcv");

        Assert.NotNull(vi.CopyToClipboard);
        string? copied = null;
        vi.CopyToClipboard = text => copied = text;
        Drag(Cell(4), Cell(1));
        vi.Type('y');
        Assert.Equal("bcde", copied);
        Assert.Equal(original, doc.Text.ToString());

        Drag(Cell(4), Cell(1));
        Assert.Equal(1, pane.Caret);
        vi.Key(Keys.Left);
        DeleteAndUndo("fg\nA\tBC\nzxcv");

        vi.Panes.Split(true);
        paint();
        Assert.NotSame(pane, vi.Panes.Current);
        Drag(Cell(5, 1), Cell(1, 2)); // Start inside the expanded tab in the inactive pane.
        Assert.Same(pane, vi.Panes.Current);
        DeleteAndUndo("abcdefg\nAcv");
    });

    [Fact]
    public Task MarkdownDragScrollsAndEscClearsOnlyTheSelection() => InWindow((window, frame, paint) =>
    {
        var vi = window.Editor;
        var pane = vi.Panes.Current;
        const string row = "- **reading**\n";
        string original = string.Concat(Enumerable.Repeat(row, 200));
        pane.Document.Replace(0, 0, original, 0, 0);
        long revision = pane.Document.Revision;
        pane.Caret = 0;
        vi.Type(' ');
        vi.Type('m');
        paint();
        Assert.True(pane.Markdown);

        int w = window.Display.Font.CellWidth, h = window.Display.Font.CellHeight;
        int x = pane.Bounds.Left + 6 * w; // Inside the bold word at every VGA scale.
        var outside = new Point(x, pane.Bounds.Bottom + h);
        Mouse(window, Down, new Point(x, pane.Bounds.Top + h / 2));
        Assert.InRange(pane.Caret, 4, 10);
        Assert.True(window.Capture);
        Mouse(window, Move, outside);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Application.DoEvents();
            return pane.ReadingRow > 0;
        }, TimeSpan.FromSeconds(3)));
        Mouse(window, Up, outside);
        Assert.False(window.Capture);
        Assert.False(vi.Selecting);
        Assert.True(pane.Caret >= pane.Rows * row.Length);

        // A cell between the endpoints stays selected after releasing the mouse.
        int y = pane.Bounds.Top + h;
        paint();
        Assert.Equal(VgaSurface.White, frame.GetPixel(x, y).ToArgb());
        vi.Key(Keys.Escape);
        paint();
        Assert.True(pane.Markdown);
        Assert.Equal(VgaSurface.Black, frame.GetPixel(x, y).ToArgb());
        Assert.Equal(revision, pane.Document.Revision);
        Assert.Equal(original, pane.Document.Text.ToString());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HoldingBelowThePaneScrollsUntilReleaseOrCaptureLoss(bool loseCapture) => InWindow((window, _, paint) =>
    {
        var vi = window.Editor;
        var pane = vi.Panes.Current;
        const string row = "abcde\n";
        string original = string.Concat(Enumerable.Repeat(row, 2000));
        pane.Document.Replace(0, 0, original, 0, 0);
        pane.Caret = 0;
        paint();
        int h = window.Display.Font.CellHeight, x = pane.Bounds.Left + window.Display.Font.CellWidth / 2;
        var outside = new Point(x, pane.Bounds.Bottom + 2 * h);
        Mouse(window, Down, new Point(x, pane.Bounds.Top + h / 2));
        Assert.True(window.Capture);
        Assert.True(vi.Selecting);
        Mouse(window, Move, outside);
        paint();

        // No more movement. Pump the actual Forms timer for two separate advances.
        void WaitForScroll()
        {
            int top = pane.Top;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Application.DoEvents();
                paint();
                return pane.Top > top;
            }, TimeSpan.FromSeconds(3)), "Held drag stopped at the viewport edge.");
        }
        WaitForScroll();
        WaitForScroll();
        Assert.True(window.Capture);
        Assert.True(pane.Caret >= pane.Rows * row.Length, "The selection must extend past the original viewport.");
        if (loseCapture) window.Capture = false;
        else Mouse(window, Up, outside);
        Assert.False(window.Capture);
        Assert.False(vi.Selecting);
        paint();
        var stopped = (pane.Top, pane.Caret);
        using var interval = new System.Windows.Forms.Timer { Interval = 250 };
        bool elapsed = false;
        interval.Tick += (_, _) => elapsed = true;
        interval.Start();
        Assert.True(SpinWait.SpinUntil(() => { Application.DoEvents(); return elapsed; }, TimeSpan.FromSeconds(3)));
        paint();
        Assert.Equal(stopped, (pane.Top, pane.Caret));
        if (loseCapture) return;
        vi.Type('d');
        Assert.Equal(original[(stopped.Caret + 1)..], pane.Document.Text.ToString());
    });
}
