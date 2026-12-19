namespace T80.Correlation;

// Display only. The renderer produces the final exposure once, and picking,
// the status line and the two source locations always use the current target.
internal sealed class PlotFade
{
    private const int DurationMs = 105;
    private (Rectangle Bounds, double Left, double Top, double Zoom, int Mode) geometry;
    private (int Row, int Site)? selection;
    private double gain;
    private byte[] origin = [];
    private int weight, initial;
    private long started, now;
    private bool snap;
    internal bool Animating { get; private set; }

    internal void Reset()
    {
        geometry = default;
        Animating = false;
    }

    private int Remaining(long start, int strength)
    {
        long left = Math.Clamp(DurationMs - (now - start), 0, DurationMs);
        return (int)(strength * left * left / (DurationMs * DurationMs));
    }

    // Called before the instrument overwrites its cached pixels. Never mix
    // different camera positions, resolutions or projections.
    internal void Begin(MatrixCamera camera, int mode, double db, int[] pixels,
        (int Row, int Site)? selected, long? ticks)
    {
        now = ticks ?? Environment.TickCount64;
        var next = (camera.Bounds, camera.Left, camera.Top, camera.Zoom, mode);
        snap = geometry != next;
        if (snap) initial = 0;
        else if (db != gain || selection != selected)
        {
            // Repeated input starts at the last displayed intensity, even
            // when the previous exposure had only just started to change.
            if (origin.Length != pixels.Length) origin = new byte[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                int target = pixels[i] & 255;
                origin[i] = (byte)(target + (((origin[i] - target) * weight + 128) >> 8));
            }
            started = now;
            initial = db != gain ? 192 : 72;
        }
        geometry = next;
        selection = selected;
        gain = db;
        weight = initial == 0 ? 0 : Remaining(started, initial);
        Animating = weight != 0;
    }

    internal void Blit(VgaSurface font, Rectangle plot, int[] pixels)
    {
        if (weight == 0) font.Blit(plot, pixels);
        else font.BlitFade(plot, pixels, origin, weight);
    }

    // Move the inverse-video band immediately. Only its paper changes shade.
    // When the source scrolls under a stationary band, keep the paper steady.
    private sealed class Band
    {
        internal int Y = -1, Previous = -1;
        internal long Start;
        internal int Shade;

        internal int Paper(int y) => VgaSurface.Black | 0x010101 *
            (y == Y ? 255 - Shade : y == Previous ? Shade * 2 / 3 : 0);
    }
    private readonly Band x = new(), y = new(), list = new();

    internal void Highlight(char axis, int top)
    {
        var band = BandFor(axis);
        if (snap || band.Y < 0)
        {
            band.Previous = -1;
            band.Shade = 0;
        }
        else if (band.Y != top)
        {
            band.Previous = band.Y;
            band.Start = now;
            band.Shade = 60;
        }
        else if (band.Shade != 0) band.Shade = Remaining(band.Start, 60);
        band.Y = top;
        Animating |= band.Shade != 0;
    }

    private Band BandFor(char axis) => axis switch { 'X' => x, 'Y' => y, _ => list };
    internal int Paper(char axis, int top) => BandFor(axis).Paper(top);
}
