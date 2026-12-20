using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using T80.Screen;

namespace T80;

// A VGA cell always covers an integral number of physical pixels. Draw the
// masks directly into the backing bitmap, never through font substitution.
internal sealed class VgaSurface : IDisposable
{
    internal const int White = -1;
    internal const int Black = unchecked((int)0xff000000);
    internal const int Dim = unchecked((int)0xff999999);
    private static readonly Dictionary<int, byte> Slots = BuildSlots();
    private static readonly byte[][] Masks = ReadAtlas();
    private readonly int[] pixels;
    private readonly Bitmap image;
    public Size Size { get; }
    public int Scale { get; }
    public int CellWidth => 8 * Scale;
    public int CellHeight => 16 * Scale;

    internal VgaSurface(Size size, int scale)
    {
        Scale = scale;
        Size = size;
        pixels = GC.AllocateArray<int>(checked(size.Width * size.Height), pinned: true);
        image = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb,
            Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0));
    }

    private static Dictionary<int, byte> BuildSlots()
    {
        // Reverse the decoder's exact repertoire, avoiding best-fit conversions.
        // The VGA ROM shows symbols at the code page's control positions.
        const string symbols = "\0☺☻♥♦♣♠•◘○◙♂♀♪♫☼►◄↕‼¶§▬↨↑↓→←∟↔▲▼";
        var slots = new Dictionary<int, byte>(160) { ['⌂'] = 127 };
        for (byte i = 1; i < symbols.Length; i++)
            slots.Add(symbols[i], i);
        var cp = CodePagesEncodingProvider.Instance.GetEncoding(437)!;
        for (int i = 128; i < 256; i++)
            slots.Add(cp.GetString([(byte)i])[0], (byte)i);
        return slots;
    }

    private static byte[][] ReadAtlas()
    {
        using var stream = typeof(VgaSurface).Assembly.GetManifestResourceStream("Vga.bmp")!;
        using var atlas = new Bitmap(stream);
        var masks = new byte[256][];
        for (int i = 0; i < 256; i++)
        {
            var rows = new byte[16];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 8; x++)
                    if (atlas.GetPixel(i % 32 * 8 + x, i / 32 * 16 + y).R > 127)
                        rows[y] |= (byte)(128 >> x);
            masks[i] = rows;
        }
        return masks;
    }

    // Outside CP437 the card sees only the low byte, even for a surrogate pair.
    private static int Slot(Rune rune) =>
        !rune.IsAscii && Slots.TryGetValue(rune.Value, out byte slot) ? slot : rune.Value & 0xFF;

    internal void Clear() => Array.Fill(pixels, Black);
    internal void Fill(Rectangle rect, int argb)
    {
        var clip = Rectangle.Intersect(rect, new Rectangle(Point.Empty, Size));
        if (clip.Width <= 0) return;
        for (int y = clip.Top; y < clip.Bottom; y++)
            pixels.AsSpan(y * Size.Width + clip.Left, clip.Width).Fill(argb);
    }

    internal ReadOnlySpan<int> Pixels => pixels;
    internal Graphics DrawingContext() => Graphics.FromImage(image);
    internal void Present(Graphics graphics) => graphics.DrawImageUnscaled(image, 0, 0);

    internal void Blit(Rectangle destination, VgaSurface source, Rectangle bounds)
    {
        var clip = Rectangle.Intersect(Rectangle.Intersect(destination, bounds), new Rectangle(Point.Empty, Size));
        if (clip.Width <= 0) return;
        for (int y = clip.Top; y < clip.Bottom; y++)
            source.pixels.AsSpan((y - destination.Top) * source.Size.Width + clip.Left - destination.Left, clip.Width)
                .CopyTo(pixels.AsSpan(y * Size.Width + clip.Left));
    }

    internal void Blit(Rectangle destination, int[] source)
    {
        var clip = Rectangle.Intersect(destination, new Rectangle(Point.Empty, Size));
        if (clip.Width <= 0) return;
        for (int y = clip.Top; y < clip.Bottom; y++)
            source.AsSpan((y - destination.Top) * destination.Width + clip.Left - destination.Left, clip.Width)
                .CopyTo(pixels.AsSpan(y * Size.Width + clip.Left));
    }

    // Both frames are monochrome. Interpolate intensity directly into the
    // backing store, leaving the renderer's quantized target untouched.
    internal void BlitFade(Rectangle destination, int[] target, byte[] origin, int weight)
    {
        var clip = Rectangle.Intersect(destination, new Rectangle(Point.Empty, Size));
        for (int y = clip.Top; y < clip.Bottom; y++)
        {
            int from = (y - destination.Top) * destination.Width + clip.Left - destination.Left;
            int to = y * Size.Width + clip.Left;
            for (int x = 0; x < clip.Width; x++)
            {
                int value = target[from] & 255;
                value += ((origin[from++] - value) * weight + 128) >> 8;
                pixels[to++] = Black | value * 0x010101;
            }
        }
    }

    // A scope renders directly at its fitted size. Expand its single intensity
    // channel into the VGA backing store without filtering or resampling.
    internal void Blit(Rectangle destination, byte[] intensity)
    {
        var clip = Rectangle.Intersect(destination, new Rectangle(Point.Empty, Size));
        for (int y = clip.Top; y < clip.Bottom; y++)
        {
            int from = (y - destination.Top) * destination.Width + clip.Left - destination.Left;
            int to = y * Size.Width + clip.Left;
            for (int i = 0; i < clip.Width; i++)
                pixels[to++] = Black | intensity[from++] * 0x010101;
        }
    }

    // When shrinking line work, each destination pixel receives the brightest
    // sample in its footprint. A one-pixel trajectory must not disappear.
    internal void Mono(Rectangle destination, byte[] pixels, int width, int height)
    {
        var clip = Rectangle.Intersect(destination, new Rectangle(Point.Empty, Size));
        if (clip.IsEmpty || width <= 0 || height <= 0 || (long)width * height != pixels.Length) return;
        int dw = destination.Width, dh = destination.Height;
        for (int y = clip.Top; y < clip.Bottom; y++)
        {
            int ty = y - destination.Y;
            int y0 = ty * height / dh;
            int y1 = Math.Max(y0 + 1, (ty + 1) * height / dh);
            int to = y * Size.Width + clip.Left;
            for (int x = clip.Left; x < clip.Right; x++)
            {
                int tx = x - destination.X;
                int x0 = tx * width / dw;
                int x1 = Math.Max(x0 + 1, (tx + 1) * width / dw);
                byte peak = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int i = sy * width + x0, end = sy * width + x1; i < end; i++)
                        peak = Math.Max(peak, pixels[i]);
                this.pixels[to++] = Black | peak * 0x010101;
            }
        }
    }

    internal void Print(string text, int x, int y, int width, int ink = Dim, int paper = Black)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (width < CellWidth) break;
            Glyph(Slot(rune), x, y, ink, paper, false);
            x += CellWidth;
            width -= CellWidth;
        }
    }

    // Text buffers already have a scalar and an ink colour. Avoid allocating
    // a one-character string and decoding it again for every cell on every frame.
    internal void Write(Rune rune, int x, int y, bool selected, int ink, bool underline)
        => Glyph(Slot(rune), x, y, selected ? Black : ink, selected ? White : Black, underline);

    internal void Write(Rune rune, int x, int y, int ink, int paper, bool underline, bool strike)
    {
        Glyph(Slot(rune), x, y, ink, paper, underline);
        if (strike) Fill(new Rectangle(x, y + 8 * Scale, CellWidth, Scale), ink);
    }

    internal void Write(Cell cell, int x, int y, bool selected)
    {
        int fg = White;
        // ANSI black in the Windows palette is 0x0C0C0C.
        int bg = cell.Background is > 0 and not 0x0C0C0C ? unchecked((int)0xff484848) : Black;
        if (cell.Inverse) (fg, bg) = (bg, fg);
        if (selected) (fg, bg) = (Black, White);
        int slot = !string.IsNullOrEmpty(cell.Text) && Rune.TryGetRuneAt(cell.Text, 0, out var rune)
            ? Slot(rune) : ' ';
        Glyph(slot, x, y, fg, bg, cell.Underline);
    }

    private void Glyph(int slot, int x, int y, int fg, int bg, bool underline)
    {
        if (slot == ' ' && bg == Black && !underline) return;
        byte[] mask = Masks[slot];
        int width = Size.Width;
        int height = Size.Height;
        for (int j = 0; j < CellHeight; j++)
        {
            if ((uint)(y + j) >= (uint)height) continue;
            int bits = underline && j / Scale == 14 ? 255 : mask[j / Scale];
            int index = (y + j) * width + x;
            for (int i = 0; i < CellWidth; i++)
                if ((uint)(x + i) < (uint)width)
                    pixels[index + i] = (bits & (128 >> (i / Scale))) != 0 ? fg : bg;
        }
    }

    public void Dispose() => image.Dispose();
}
