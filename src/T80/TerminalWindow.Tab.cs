using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace T80;

// A tab owns a normal T80 session, including its Windows message loop. The
// host only supplies input and displays the resulting pixels. Neither a
// listening socket nor a second terminal or Markdown engine is involved.
internal sealed partial class TerminalWindow
{
    private Tab? tab;
    private bool InputFocused => tab?.Focused ?? Focused;
    private Keys InputModifiers => tab?.Modifiers ?? ModifierKeys;
    private bool PointerCaptured
    {
        get => tab?.Captured ?? Capture;
        set
        {
            if (tab == null) Capture = value;
            else tab.Captured = value;
        }
    }

    internal static void RunTab(string[] options)
    {
        int line = 0, column = 0;
        string[] launch = options switch
        {
            ["shell"] => ["-NoLink", "-NoProfile"],
            ["inspect", var path] => ["-NoLink", "-Open", Path.GetFullPath(path)],
            ["vi" or "markdown" or "split", var path, var row, var col]
                when int.TryParse(row, out line) && int.TryParse(col, out column) =>
                ["-NoLink", "-Vi", Path.GetFullPath(path)],
            _ => throw new ArgumentException("Invalid T80 tab arguments.")
        };
        using var form = new TerminalWindow(launch, Vi.ViHistoryStore.Local) { MinimumSize = Size.Empty };
        _ = form.Handle;
        using var host = new Tab(form, options[0], line, column);
        form.tab = host;
        form.FormClosed += (_, _) => Application.ExitThread();
        form.Invalidated += host.Invalidated;
        form.BeginInvoke(host.Start);
        Application.Run();
    }

    private sealed record Input(string Type, int X = 0, int Y = 0, int Code = 0, int Mods = 0,
        string? Text = null, int Clicks = 0, int Button = 0, int Dx = 0, int Dy = 0, bool Repeat = false);

    private sealed class Tab(TerminalWindow window, string mode, int line, int column) : IDisposable
    {
        private readonly Stream output = Console.OpenStandardOutput();
        private Bitmap? surface;
        private int[] pixels = [], previous = [];
        private int cursor = -1;
        private bool scheduled, waiting, pending, full;
        internal bool Visible { get; private set; }
        internal bool Focused { get; private set; }
        internal Keys Modifiers { get; private set; }
        internal bool Captured { get; set; }
        private bool Attached => !window.IsDisposed && window.tab == this;

        internal void Start()
        {
            var ui = SynchronizationContext.Current!;
            _ = Task.Run(() =>
            {
                try
                {
                    using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                    var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                    while (input.ReadLine() is { } line)
                    {
                        if (line.Length > 8192) break;
                        if (JsonSerializer.Deserialize<Input>(line, settings) is { } message)
                            ui.Post(_ => { if (Attached) Dispatch(message); }, null);
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    Console.Error.WriteLine(ex.Message);
                }
                finally { ui.Post(_ => Disconnect(), null); }
            });
        }

        // VS Code can dispose a panel without an opportunity to veto it.
        // Transfer unsaved work to a visible window, never silently discard it.
        private void Disconnect()
        {
            if (!Attached) return;
            window.Invalidated -= Invalidated;
            window.tab = null;
            window.OnMouseCaptureChanged(EventArgs.Empty);
            if (window.vi?.Dirty == true || window.lisp?.Dirty == true)
            {
                if (window.lisp?.Dirty != true && window.lisp?.Visible == true) window.lisp.Toggle();
                if (window.vi?.Dirty == true) window.vi.WarnUnsaved();
                else if (window.lisp?.Visible == false) window.lisp.Toggle();
                window.MinimumSize = new(320, 192);
                window.Show();
            }
            else window.Close();
        }

        private void Dispatch(Input e)
        {
            switch (e.Type)
            {
                case "size":
                    if (e.X is < 1 or > 8192 || e.Y is < 1 or > 8192 || e.X * e.Y > 16_777_216) return;
                    Visible = true;
                    window.ClientSize = new Size(e.X, e.Y);
                    if (window.canvas == null)
                    {
                        window.scale = Math.Clamp(e.Code, 1, 4);
                        window.StartSession();
                        if (window.Editor.Visible)
                            window.Editor.PositionFromHost(line, column, mode);
                    }
                    full = true;
                    RequestFrame();
                    return;
                case "ack":
                    waiting = false;
                    if (pending) RequestFrame();
                    return;
                case "hide":
                    Visible = false;
                    window.animation.Stop();
                    window.statusFrames.Stop();
                    window.blink.Stop();
                    goto case "blur";
                case "blur":
                    Focused = Captured = false;
                    window.OnMouseCaptureChanged(EventArgs.Empty);
                    window.blink.Stop();
                    RequestFrame();
                    return;
                case "focus":
                    Focused = true;
                    window.caret = true;
                    window.blink.Start();
                    RequestFrame();
                    return;
            }
            if (!Visible || window.canvas == null) return;
            Modifiers = (Keys)((e.Mods & 7) << 16);
            var point = new Point(e.X, e.Y);
            MouseButtons button = e.Button == 2 ? MouseButtons.Right : MouseButtons.Left;
            var mouse = new MouseEventArgs(button, e.Clicks, e.X, e.Y, 0);
            switch (e.Type)
            {
                case "key":
                    if (e.Code is < 0 or > 255) return;
                    var m = Message.Create(window.Handle, 0x100, e.Code, e.Repeat ? 1 << 30 : 0);
                    if (!window.ProcessCmdKey(ref m, Modifiers | (Keys)e.Code) && e.Text != null)
                        foreach (var c in e.Text) window.OnKeyPress(new KeyPressEventArgs(c));
                    break;
                case "down": window.OnMouseDown(mouse); break;
                case "up": window.OnMouseUp(mouse); break;
                case "move": window.OnMouseMove(mouse); break;
                case "wheel":
                    int dx = Math.Clamp(e.Dx, -2400, 2400), dy = Math.Clamp(e.Dy, -2400, 2400);
                    if (dy != 0 && Modifiers.HasFlag(Keys.Control) && window.lisp?.Visible != true &&
                        window.vi is { Visible: true, Matrix: { } matrix })
                    {
                        matrix.Gain(-dy / 40d);
                        RequestFrame();
                    }
                    else if (dy != 0) window.ScrollAt(point, Modifiers.HasFlag(Keys.Shift), dy);
                    if (dx != 0) window.ScrollAt(point, true, dx);
                    break;
            }
        }

        internal void Invalidated(object? sender, InvalidateEventArgs e) => RequestFrame();

        // One frame at a time. Coalesce redraws while the tab decodes the
        // previous frame. Only rows that differ need to cross the pipe.
        internal void RequestFrame()
        {
            pending = true;
            if (!Attached || !Visible || scheduled || waiting) return;
            scheduled = true;
            window.BeginInvoke(Paint);
        }

        private void Paint()
        {
            scheduled = false;
            if (!Attached || !Visible || window.canvas == null) return;
            pending = false;
            var size = window.ClientSize;
            int width = size.Width, height = size.Height;
            if (surface?.Size != size)
            {
                surface?.Dispose();
                pixels = GC.AllocateArray<int>(checked(width * height), pinned: true);
                previous = new int[pixels.Length];
                surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb,
                    Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0));
                full = true;
            }
            using (var g = Graphics.FromImage(surface))
            using (var paint = new PaintEventArgs(g, window.ClientRectangle))
                window.OnPaint(paint);

            int top = 0, end = height;
            bool Same(int y) => pixels.AsSpan(y * width, width).SequenceEqual(previous.AsSpan(y * width, width));
            if (!full)
            {
                while (top < end && Same(top)) top++;
                while (end > top && Same(end - 1)) end--;
            }
            full = false;
            int pointer = window.Cursor == Cursors.IBeam ? 1 : window.Cursor == Cursors.Hand ? 2 :
                window.Cursor == Cursors.Cross ? 3 : 0;
            if (top == end && cursor == pointer) return;
            cursor = pointer;

            // LE: payload length, full width/height, first changed row, cursor.
            using var packet = new MemoryStream();
            packet.Position = 12;
            if (top < end)
            {
                int start = top * width;
                Array.Copy(pixels, start, previous, start, (end - top) * width);
                using var rows = new Bitmap(width, end - top, width * 4, PixelFormat.Format32bppPArgb,
                    Marshal.UnsafeAddrOfPinnedArrayElement(pixels, start));
                rows.Save(packet, ImageFormat.Png);
            }
            else packet.SetLength(12);
            byte[] data = packet.GetBuffer();
            BinaryPrimitives.WriteInt32LittleEndian(data, (int)packet.Length - 12);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), (ushort)height);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)top);
            data[10] = (byte)cursor;
            waiting = true;
            try { output.Write(data, 0, (int)packet.Length); }
            catch (IOException) { Disconnect(); }
        }

        public void Dispose()
        {
            surface?.Dispose();
            output.Dispose();
        }
    }
}
