using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace T80.Views;

internal sealed class ImageView : IDisposable
{
    // Screen coordinates are relative to the viewport center. Keep the source
    // coordinate at the pointer fixed throughout the entire zoom, including
    // intermediate frames and changes of direction.
    private readonly record struct Axis(double Screen, double Source)
    {
        internal double At(double point, double scale) => Source + (point - Screen) / scale;
        internal Axis Pin(double point, double scale) => new(point, At(point, scale));
    }

    private const double MaxScale = 4096;
    private readonly int width, height;
    private readonly int[] source;
    private readonly TimeProvider clock;
    private Axis x, y;
    private double scale, target;
    private long lastFrame;
    private Bitmap? frame;
    private int[] pixels = [], columns = [];
    private bool dirty;
    internal int NaturalHeight => height;
    internal bool Animating => scale != target;

    // Round up to contain every pixel of the width-limited fit. Only
    // inspection mode enlarges the initial view past the native size.
    internal int InlineHeight(int availableWidth) =>
        (int)(((long)height * Math.Min(width, availableWidth) + width - 1) / width);

    internal ImageView(Image image, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        width = image.Width;
        height = image.Height;
        if ((long)width * height > 32_000_000)
            throw new InvalidDataException("Image exceeds 32 megapixels.");
        using var copy = Surface(image.Size, out source);
        using var g = Graphics.FromImage(copy);
        // DrawImageUnscaled honours the file's print DPI. Map pixel to pixel
        // so the camera and the decoded buffer agree on the image extent.
        g.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, width, height, GraphicsUnit.Pixel);
        Reset();
    }

    internal static ImageView Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 128L * 1024 * 1024) throw new InvalidDataException("Image exceeds 128 MiB.");
        using var image = Image.FromStream(file);
        return new ImageView(image);
    }

    private static Bitmap Surface(Size size, out int[] buffer)
    {
        buffer = GC.AllocateArray<int>(checked(size.Width * size.Height), pinned: true);
        return new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb,
            Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0));
    }

    // A zero scale tracks the viewport until the first manual adjustment.
    internal double Scale(Size area) => scale > 0 ? scale : Fit(area);
    private double Fit(Size area) =>
        Math.Min(MaxScale, Math.Min((double)area.Width / width, (double)area.Height / height));

    private void Center(double magnification)
    {
        scale = target = magnification;
        x = new(0, width * .5);
        y = new(0, height * .5);
        dirty = true;
    }

    internal void Reset() => Center(0);
    internal void ToggleActualSize() => Center(scale == 0 ? 1 : 0);

    internal void DoubleClick()
    {
        bool centeredActualSize = scale == 1 && !Animating &&
            x.At(0, 1) == width * .5 && y.At(0, 1) == height * .5;
        Center(centeredActualSize ? 0 : 1);
    }

    internal void Zoom(Rectangle bounds, Point point, double notches)
    {
        if (notches == 0 || !double.IsFinite(notches) || bounds.Width <= 0 || bounds.Height <= 0) return;
        // Anchor to the last displayed frame, but accumulate wheel intent on
        // the destination so even several messages before a paint count.
        if (!Animating) lastFrame = clock.GetTimestamp();
        if (scale == 0) scale = target = Scale(bounds.Size);
        x = x.Pin(point.X + .5 - bounds.Left - bounds.Width * .5, scale);
        y = y.Pin(point.Y + .5 - bounds.Top - bounds.Height * .5, scale);
        target = Math.Clamp(target * Math.Pow(1.008, 20 * notches), Math.Min(.01, Fit(bounds.Size)), MaxScale);
    }

    internal void StopZoom() => target = scale;

    internal void Pan(Size area, int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        scale = target = Scale(area);
        x = x with { Screen = x.Screen + dx };
        y = y with { Screen = y.Screen + dy };
        dirty = true;
    }

    private void Advance()
    {
        if (!Animating) return;
        long now = clock.GetTimestamp();
        double seconds = clock.GetElapsedTime(lastFrame, now).TotalSeconds;
        lastFrame = now;
        // o-VT's exponential response. Deriving position from the pinned
        // source point gives scale and translation the very same easing.
        scale = target + (scale - target) * Math.Exp(-30 * seconds);
        if (Math.Abs(scale - target) <= target * .00001) scale = target;
        dirty = true;
    }

    // Sample at pixel centers. Rounding a destination rectangle, or letting
    // GDI+ round its fractional texture coordinates, makes a stationary
    // pointer flicker between neighboring pixels at exact downsample ratios.
    private static int Sample(double coordinate) => (int)Math.Floor(coordinate + 1e-9);

    private void Render(Size area)
    {
        double s = Scale(area);
        int w = area.Width;
        double left = .5 - w * .5, top = .5 - area.Height * .5;
        int first = w, end = 0;
        for (int i = 0; i < w; i++)
        {
            int ix = Sample(x.At(left + i, s));
            if ((uint)ix >= width) continue;
            columns[i] = ix;
            first = Math.Min(first, i);
            end = i + 1;
        }
        // Premultiplied RGB already contains the result over terminal black.
        // Make the whole tile opaque so a frame can replace its predecessor.
        const int black = unchecked((int)0xff000000);
        if (first != 0 || end != w) Array.Fill(pixels, black);
        if (end == 0) return;
        int previous = -1;
        for (int j = 0; j < area.Height; j++)
        {
            int iy = Sample(y.At(top + j, s));
            int row = j * w;
            if ((uint)iy >= height)
            {
                pixels.AsSpan(row, w).Fill(black);
                continue;
            }
            if (iy == previous)
                pixels.AsSpan(row - w, w).CopyTo(pixels.AsSpan(row, w));
            else
            {
                int start = iy * width;
                for (int i = first; i < end; i++)
                    pixels[row + i] = source[start + columns[i]] | black;
            }
            previous = iy;
        }
    }

    internal void Draw(Graphics g, Rectangle area)
    {
        if (area.Width <= 0 || area.Height <= 0 || !g.IsVisible(area)) return;
        Advance();
        if (frame == null || frame.Size != area.Size)
        {
            frame?.Dispose();
            frame = Surface(area.Size, out pixels);
            columns = new int[area.Width];
            dirty = true;
        }
        if (dirty) Render(area.Size);
        dirty = false;
        var mode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        try { g.DrawImageUnscaled(frame, area.Location); }
        finally { g.CompositingMode = mode; }
    }

    public void Dispose() => frame?.Dispose();
}
