namespace T80.Lisp;

// One presentation per transcript occurrence. Repainting, measuring, copying
// and scrolling can only use the last snapshot, never call Lisp.
internal sealed class Result(LispSession image, int generation, Reply first, string source, bool echo = false, bool inline = false) : IDisposable
{
    private readonly InstrumentView view = new();
    private Audio.ListenView? sweep;
    // Identify a buffer's whole-program runs without retaining the buffer
    // and its undo history in scrollback. Individual forms have no key.
    internal object? RunKey { get; init; }
    // A console submission can span many lines. Let its source scroll with
    // the output while keeping Value limited to the actual return value.
    private readonly TextViewport text = new(((echo ? source + "\n" : "") + first.Value)
        .ReplaceLineEndings("\n").Split('\n'));
    private readonly string? caption = echo || inline ? null : source;
    private bool revealAnswer = echo;
    private Panel? frame = first.View;
    private string? fault;
    private InspectionView? inspector;
    internal InspectionView? Inspector
    {
        get
        {
            if (frame?.Inspection == null || fault != null) return null;
            try { return inspector ??= new InspectionView(image, frame.Inspection); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or FormatException)
            {
                fault = ex.Message;
                return null;
            }
        }
    }

    public bool Active => frame != null;
    internal bool RoomSetup => frame?.Children is [{ Name: "room-setup" }, ..];
    internal bool Animating => sweep != null || view.Animating;
    public bool Released { get; private set; }
    public int? Rows => frame is null ? text.LineCount + (caption == null ? 0 : 1) : frame.Inspection != null ? null : view.PreferredRows(frame);
    internal bool Wrap { get => text.Wrap; set => text.Wrap = value; }
    internal void Scroll(int dx, int dy) => text.Scroll(dx, dy);
    private readonly int handle = first.Handle;
    public string Value { get; } = first.Value;
    internal Panel? Frame => frame;
    internal string? Error => fault;

    internal int InlineRows(int columns)
    {
        if (frame == null)
        {
            text.Wrap = true;
            text.Measure(columns, 32);
            return Math.Clamp(text.Count, 1, 32);
        }

        if (frame.Inspection != null) return Math.Clamp(columns / 3, 10, 28);

        // VGA cells are twice as tall as they are wide. Fit the instrument's
        // own aspect ratio and leave full rows for the text in its stack.
        return Math.Clamp(Height(frame, columns), 1, 32);

        static int Height(Panel node, int width) => node switch
        {
            { Kind: "stack", Children: { } parts } => parts.Sum(p => Height(p, width)),
            { Kind: "row", Children: { Length: > 0 } parts } =>
                parts.Max(p => Height(p, Math.Max(1, width / parts.Length))),
            { Lines: { } lines } => lines.Length,
            { Width: > 0, Height: > 0 } =>
                (int)Math.Clamp(Math.Ceiling(width * 0.5 * node.Height / node.Width), 6, 32),
            _ => Math.Clamp(width / 3, 8, 28)
        };
    }

    internal bool NetworkPress(Point p, bool pan, bool twice) => view.NetworkPress(p, pan, twice);
    internal bool NetworkWheel(Point p, double steps) => view.NetworkWheel(p, steps);
    internal void NetworkDrag(Point p) => view.NetworkDrag(p);
    internal void NetworkRelease() => view.NetworkRelease();

    internal async Task Send(string key, Point? at = null, Action? redraw = null)
    {
        if (Released) return;
        if (!Active)
        {
            switch (key)
            {
                case "LEFT": Scroll(-8, 0); break;
                case "RIGHT": Scroll(8, 0); break;
                case "HOME": text.Reset(); break;
                case "END": Scroll(0, int.MaxValue); break;
                case "WHEEL-UP": Scroll(0, -3); break;
                case "WHEEL-DOWN": Scroll(0, 3); break;
                case "UP": Scroll(0, -1); break;
                case "DOWN": Scroll(0, 1); break;
                case "PAGEUP": Scroll(0, -text.Rows); break;
                case "PAGEDOWN": Scroll(0, text.Rows); break;
            }
            return;
        }
        if (frame?.Inspection != null)
        {
            Inspector?.Key(key, at);
            return;
        }
        if (at == null && view.NetworkKey(key)) return;
        var (part, x, y) = at is Point p ? view.Hit(p) : ("", 0, 0);
        var request = new Request("event", Handle: handle, Key: key, X: x, Y: y, Part: part);
        Reply reply;
        if (RoomSetup && redraw != null && key is "SPACE" or "CLICK" or "T")
        {
            // Progress belongs to this event only. Keep the retained panel,
            // hit map and transcript geometry intact until the final reply.
            try
            {
                reply = await image.Ask(request, generation, monitor: packet =>
                {
                    if (Released) return;
                    // A single ROOM action can capture several speakers.
                    // Each stream has its own sample origin, label and duration.
                    if (sweep == null || packet.Offset == 0)
                    {
                        sweep?.Dispose();
                        sweep = new Audio.ListenView(redraw);
                        sweep.AppendSweep(packet);
                        redraw(); // start the normal animation timer
                    }
                    else sweep.AppendSweep(packet);
                });
            }
            finally
            {
                sweep?.Dispose();
                sweep = null;
            }
        }
        else reply = await image.Ask(request, generation);
        // A setup gesture may request a calibration or processor file. Pass its path
        // back as event data, never as Lisp source.
        if (RoomSetup && key is "C" or "CLICK" or "SPACE" or "LEFT" or "RIGHT" && !Released &&
            reply.View?.Children is [{ Name: "room-calibration" or "room-preset" or "room-check" }, ..])
        {
            string panel = reply.View.Children[0].Name!;
            bool calibration = panel == "room-calibration";
            using var picker = new OpenFileDialog
            {
                Title = calibration ? "Microphone calibration" :
                    panel == "room-preset" ? "Original Flex HT preset" : "Verify the new Device Console export",
                Filter = calibration ? "Calibration (*.txt)|*.txt" : "Flex HT preset (*.xml)|*.xml",
                RestoreDirectory = true, CheckFileExists = true
            };
            string file = picker.ShowDialog(Form.ActiveForm) == DialogResult.OK ? picker.FileName : "";
            reply = await image.Ask(new Request("event", Handle: handle,
                Key: calibration ? "CALIBRATION" : "PRESET", Part: file), generation);
        }
        if (reply.View != null) frame = reply.View;
        fault = reply.Error;
    }

    internal void Draw(VgaSurface surface, Rectangle area)
    {
        if (frame == null)
        {
            int cell = caption == null ? 0 : surface.CellHeight;
            if (caption != null) surface.Print(caption, area.X, area.Y, area.Width);
            // A long console submission can fill the entire tile. Start at
            // the answer, then respect the operator's own scroll position.
            if (revealAnswer)
            {
                text.Scroll(area, 0, int.MaxValue, surface.CellHeight);
                revealAnswer = false;
            }
            text.Draw(surface, new Rectangle(area.X, area.Y + cell, area.Width, area.Height - cell));
            return;
        }
        if (frame.Inspection != null)
        {
            if (Inspector is { } inspection) inspection.Draw(surface, area);
            else surface.Print(fault ?? "", area.X, area.Y, area.Width);
            return;
        }
        if (sweep != null && generation == image.Generation)
        {
            sweep.Draw(surface, area);
            return;
        }
        view.Draw(surface, area, frame);
        string? status = generation == image.Generation ? fault : "Lisp image ended";
        if (status != null)
        {
            var strip = new Rectangle(area.X, area.Bottom - surface.CellHeight, area.Width, surface.CellHeight);
            surface.Fill(strip, VgaSurface.Black);
            surface.Print(status, strip.X, strip.Y, strip.Width, VgaSurface.White);
        }
    }

    public void Dispose()
    {
        sweep?.Dispose();
        sweep = null;
        view.Dispose();
        if (!Released && handle > 0 && image.Generation == generation)
            _ = image.Ask(new Request("drop", Handle: handle), generation);
        Released = true;
    }
}
