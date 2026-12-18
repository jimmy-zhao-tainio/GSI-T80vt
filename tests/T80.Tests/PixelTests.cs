using Xunit;

namespace T80.Tests;

public class PixelTests
{
    [Fact]
    public void VgaCellsUseOneAtlasGlyphPerScalarAndRetainOriginalTextForCopy()
    {
        using var source = new Bitmap(typeof(TerminalCanvas).Assembly.GetManifestResourceStream("Vga.bmp")!);
        using var canvas = new TerminalCanvas(new(976, 624), 2);
        const string text = "Aå└☺☁\U0001F4BA界e\u0301⌂";
        int[] codes = [65, 134, 192, 1, 1, 186, 76, 101, 1, 127];
        // Split the surrogate pair and leave the combining accent decomposed.
        canvas.Screen.Feed(text.AsSpan(0, 6));
        canvas.Screen.Feed(text.AsSpan(6));
        Assert.Equal(codes.Length, canvas.Screen.CursorX);
        using var target = new Bitmap(976, 624);
        using (var g = Graphics.FromImage(target)) canvas.Paint(g, false);
        for (int i = 0; i < codes.Length; i++)
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 16; x++)
                {
                    int glyph = codes[i];
                    int sx = (glyph % 32) * 8 + x / 2, sy = glyph / 32 * 16 + y / 2;
                    Assert.Equal(source.GetPixel(sx, sy).ToArgb(), target.GetPixel(16 + i * 16 + x, 16 + y).ToArgb());
                }
        canvas.SelectionStart = new(0, 0);
        canvas.SelectionEnd = new(0, codes.Length - 1);
        Assert.Equal(text, canvas.SelectedText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrintMatchesEveryVgaSlotForExactAndWrappedCharacters(bool wrap)
    {
        string repertoire = "\0☺☻♥♦♣♠•◘○◙♂♀♪♫☼►◄↕‼¶§▬↨↑↓→←∟↔▲▼"
            + string.Concat(Enumerable.Range(32, 95).Select(i => (char)i)) + "⌂"
            + "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜ¢£¥₧ƒ"
            + "áíóúñÑªº¿⌐¬½¼¡«»░▒▓│┤╡╢╖╕╣║╗╝╜╛┐"
            + "└┴┬├─┼╞╟╚╔╩╦╠═╬╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀"
            + "αßΓπΣσµτΦΘΩδ∞φε∩≡±≥≤⌠⌡÷≈°∙·√ⁿ²■\u00A0";
        if (wrap)
            repertoire = string.Concat(Enumerable.Range(0, 256).Select(i => (char)(0xE000 + i)));

        using var source = new Bitmap(typeof(VgaSurface).Assembly.GetManifestResourceStream("Vga.bmp")!);
        using var surface = new VgaSurface(source.Size, 1);
        surface.Clear();
        for (int row = 0; row < 8; row++)
            surface.Print(repertoire.Substring(row * 32, 32), 0, row * 16, source.Width, VgaSurface.White);

        using var target = new Bitmap(source.Width, source.Height);
        using (var g = Graphics.FromImage(target)) surface.Present(g);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                Assert.Equal(source.GetPixel(x, y).ToArgb(), target.GetPixel(x, y).ToArgb());
    }
}
