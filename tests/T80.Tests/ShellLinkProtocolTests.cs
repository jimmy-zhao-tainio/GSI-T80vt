using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class ShellLinkProtocolTests
{
    [Theory]
    [InlineData("line", "q", "q\r")]
    [InlineData("line", "", "\r")]
    [InlineData("line", "first\rsecond", null)]
    [InlineData("line", "first\nsecond", null)]
    [InlineData("line", "\u0003", null)]
    [InlineData("write", "\u0003q\0\r\n", "\u0003q\0\r\n")]
    [InlineData("write", "\u2601", "\u2601")]
    [InlineData("key", "CTRL+C", "\u0003")]
    [InlineData("key", "Esc", "\u001b")]
    [InlineData("key", "Backspace", "\u007f")]
    [InlineData("key", "Ctrl+Shift+F8", null)]
    [InlineData("key", "13", null)]
    [InlineData("key", "", null)]
    [InlineData("line", null, null)]
    [InlineData("unknown", "a", null)]
    public void InputHasExplicitFraming(string operation, string? text, string? expected)
    {
        Assert.Equal(expected, ShellLink.Encode(operation, text, new TerminalScreen(80, 25)));
    }

    [Fact]
    public void ReadsCurrentTerminalModesForEachRequest()
    {
        var screen = new TerminalScreen(80, 25);
        Assert.Equal("\u001b[A", ShellLink.Encode("key", "Up", screen));
        Assert.Equal("one\rtwo", ShellLink.Encode("paste", "one\r\ntwo", screen));
        screen.Feed("\u001b[?1h\u001b[?2004h");
        Assert.Equal("\u001bOA", ShellLink.Encode("key", "Up", screen));
        Assert.Equal("\u001b[200~one\rtwo\u001b[201~", ShellLink.Encode("paste", "one\n\0\u001btwo", screen));
    }
}
