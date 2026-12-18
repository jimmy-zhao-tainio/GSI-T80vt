namespace T80.Screen;

public sealed partial class TerminalScreen
{
    // Windows Campbell colors for the first 16 entries, then the xterm cube and grayscale.
    private static readonly int[] Palette =
    [
        0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00, 0x0037DA, 0x881798, 0x3A96DD, 0xCCCCCC,
        0x767676, 0xE74856, 0x16C60C, 0xF9F1A5, 0x3B78FF, 0xB4009E, 0x61D6D6, 0xF2F2F2
    ];

    private static int Color(int index)
    {
        if (index < 16) return Palette[index];
        if (index >= 232) return (8 + 10 * (index - 232)) * 0x010101;
        int n = index - 16;
        static int Level(int v) => v == 0 ? 0 : 55 + 40 * v;
        return (Level(n / 36) << 16) | (Level(n / 6 % 6) << 8) | Level(n % 6);
    }

    private static int? ExtendedColor(string[] args, ref int index, bool colon = false)
    {
        if (++index >= args.Length) return null;
        switch (args[index])
        {
            case "5":
                if (++index < args.Length && byte.TryParse(args[index], out var color))
                    return Color(color);
                break;
            case "2":
                // ISO colon form may include a color-space slot before the RGB triplet.
                if (colon && args.Length == 6) index++;
                index += 3;
                if (index < args.Length && byte.TryParse(args[index - 2], out var r)
                    && byte.TryParse(args[index - 1], out var g) && byte.TryParse(args[index], out var b))
                    return (r << 16) | (g << 8) | b;
                break;
        }
        return null;
    }

    private void Rendition(string data)
    {
        if (data.Length == 0 || data == "0")
        {
            page.Pen = Blank;
            return;
        }

        string[] fields = data.Split(';');
        for (int i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            var parts = field.Contains(':') ? field.Split(':') : null;
            int code = 0;
            if (field.Length != 0 && !int.TryParse(parts?[0] ?? field, out code)) continue;
            ref Cell pen = ref page.Pen;
            switch (code)
            {
                case 0: pen = Blank; break;
                case 1: pen = pen with { Bold = true }; break;
                case 22: pen = pen with { Bold = false }; break;
                case 4: pen = pen with { Underline = parts is null || parts[1] != "0" }; break;
                case 24: pen = pen with { Underline = false }; break;
                case 7: pen = pen with { Inverse = true }; break;
                case 27: pen = pen with { Inverse = false }; break;
                case >= 30 and <= 37: pen = pen with { Foreground = Color(code - 30) }; break;
                case >= 40 and <= 47: pen = pen with { Background = Color(code - 40) }; break;
                case >= 90 and <= 97: pen = pen with { Foreground = Color(code - 90 + 8) }; break;
                case >= 100 and <= 107: pen = pen with { Background = Color(code - 100 + 8) }; break;
                case 39: pen = pen with { Foreground = -1 }; break;
                case 49: pen = pen with { Background = -1 }; break;
                case 38: case 48: case 58:
                    int? color;
                    if (parts is null)
                        color = ExtendedColor(fields, ref i);
                    else
                    {
                        int start = 0;
                        color = ExtendedColor(parts, ref start, colon: true);
                    }
                    if (color.HasValue && code == 38) pen = pen with { Foreground = color.Value };
                    if (color.HasValue && code == 48) pen = pen with { Background = color.Value };
                    break;
            }
        }
    }
}
