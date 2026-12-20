namespace T80.Lisp;

// One presentation per transcript occurrence. Repainting, measuring, copying
// and scrolling can only use the last snapshot, never call Lisp.
internal sealed class Result(LispSession image, int generation, Reply first, string source, bool echo = false) : IDisposable
{
    private readonly InstrumentView view = new();
    // Identify a buffer's whole-program runs without retaining the buffer
    // and its undo history in scrollback. Individual forms have no key.
    internal object? RunKey { get; init; }
    // A console submission can span many lines. Let its source scroll with
    // the output while keeping Value limited to the actual return value.
    private readonly TextViewport text = new(((echo ? source + "\n" : "") + first.Value)
        .ReplaceLineEndings("\n").Split('\n'));
    private readonly string? caption = echo ? null : source;
    private bool revealAnswer = echo;
    private Panel? frame = first.View;
    private string? fault;
    public bool Active => frame != null;
    internal bool Animating => view.Animating;
    public bool Released { get; private set; }
    public int? Rows => frame is null ? text.LineCount + (caption == null ? 0 : 1) : view.PreferredRows(frame);
    internal bool Wrap { get => text.Wrap; set => text.Wrap = value; }
    internal void Scroll(int dx, int dy) => text.Scroll(dx, dy);
    private readonly int handle = first.Handle;
    public string Value { get; } = first.Value;
    internal Panel? Frame => frame;
    internal string? Error => fault;

    internal bool NetworkPress(Point p, bool pan, bool twice) => view.NetworkPress(p, pan, twice);
    internal bool NetworkWheel(Point p, double steps) => view.NetworkWheel(p, steps);
    internal void NetworkDrag(Point p) => view.NetworkDrag(p);
    internal void NetworkRelease() => view.NetworkRelease();

    internal async Task Send(string key, Point? at = null)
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
        if (at == null && view.NetworkKey(key)) return;
        var (part, x, y) = at is Point p ? view.Hit(p) : ("", 0, 0);
        Reply reply = await image.Ask(new Request("event", Handle: handle, Key: key, X: x, Y: y, Part: part), generation);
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
        view.Dispose();
        if (!Released && handle > 0 && image.Generation == generation)
            _ = image.Ask(new Request("drop", Handle: handle), generation);
        Released = true;
    }
}
