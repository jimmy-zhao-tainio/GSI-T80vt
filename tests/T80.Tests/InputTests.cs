using T80.Terminal;
using Xunit;

namespace T80.Tests;

public class InputTests
{
    [Theory]
    [InlineData(Keys.Control | Keys.C, false, "\x03")]
    [InlineData(Keys.Control | Keys.Left, false, "\x1b[1;5D")]
    [InlineData(Keys.Up, true, "\x1bOA")]
    [InlineData(Keys.Up, false, "\x1b[A")]
    [InlineData(Keys.Shift | Keys.Tab, false, "\x1b[Z")]
    [InlineData(Keys.F4, false, "\x1bOS")]
    [InlineData(Keys.F8, false, "\x1b[19~")]
    [InlineData(Keys.Alt | Keys.Control | Keys.E, false, null)]
    public void KeySequences(Keys key, bool mode, string? expected)
        => Assert.Equal(expected, KeyEncoder.Encode(key, mode));

    [Fact]
    public void PasteStripsEscapeAndNormalizesLineBreaks()
        => Assert.Equal("\x1b[200~a\rb\rc\r\x1b[201~", KeyEncoder.Paste("a\r\nb\nc\r\0\x1b", true));
}
