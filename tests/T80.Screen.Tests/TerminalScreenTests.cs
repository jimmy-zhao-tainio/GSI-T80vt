using Xunit;

namespace T80.Screen.Tests;

public class TerminalScreenTests
{
    private static string Text(TerminalScreen screen, long line) =>
        string.Concat(screen.GetLine(line).Select(c => c.Continuation ? "" : c.Text == "" ? " " : c.Text));

    private static void Drip(TerminalScreen screen, string input)
    {
        for (int i = 0; i < input.Length; i++) screen.Feed(input.AsSpan(i, 1));
    }

    [Fact]
    public void PromptAndInlinePayloadCanArriveOneCodeUnitAtATime()
    {
        var screen = new TerminalScreen(20, 2);
        var received = new List<(long Line, string Payload)>();
        screen.Osc += s => received.Add((screen.TopLine + screen.CursorY, s));
        Drip(screen, "\e[?25l\e[2J\e[H\e[m\e]0;title\aPS C:\\> view\r\n");
        Drip(screen, "\e]9876;img;C:\\My File;🖼.png\e\\next\e[?25h");

        Assert.Equal([(0L, "0;title"), (1L, "9876;img;C:\\My File;🖼.png")], received);
        Assert.True(screen.CursorVisible);
        Assert.Equal("PS C:\\> view", Text(screen, 0).TrimEnd());
        Assert.Equal("next", Text(screen, 1).TrimEnd());
        Assert.Equal((4, 1), (screen.CursorX, screen.CursorY));
    }

    [Fact]
    public void UnsupportedStringsAndCancelledSequencesStayInvisible()
    {
        var screen = new TerminalScreen(20, 2);
        var payloads = new List<string>();
        screen.Osc += payloads.Add;
        Drip(screen, "A\eP1;2|data\anot text\e\\B\e_hidden\e\\C\e^private\u009cD");
        Drip(screen, "\e]title\u0018E\u009d8;;url\u009cF\e[99\u001aG\e[3 qH\e(BI");
        Assert.Equal("ABCDEFGHI", Text(screen, 0).TrimEnd());
        Assert.Equal(["8;;url"], payloads);
    }

    [Fact]
    public void OversizedOscRecoversAtBellWithoutDispatchingAPartialMessage()
    {
        var screen = new TerminalScreen(5, 1);
        var messages = new List<string>();
        screen.Osc += messages.Add;
        screen.Feed("\e]" + new string('x', 1024 * 1024 + 1));
        screen.Feed("ignored\aOK\e]next\a");
        Assert.Equal("OK   ", Text(screen, 0));
        Assert.Equal(["next"], messages);
    }

    [Fact]
    public void MalformedParametersCannotMoveCursorOutsideGrid()
    {
        var screen = new TerminalScreen(4, 2);
        screen.Feed("\e[" + new string('8', 1000) + ";" + new string('9', 1000) + "HX");
        screen.Feed("\e[" + new string('1', 5000) + "D\rY");
        Assert.Equal("Y  X", Text(screen, 1));
        Assert.Equal((1, 1), (screen.CursorX, screen.CursorY));
    }

    [Fact]
    public void RepliesAndModeChangesNeverEchoToDisplay()
    {
        var screen = new TerminalScreen(80, 24);
        var replies = new List<string>();
        screen.Reply += replies.Add;
        Drip(screen, "\e[?1;2004h\e[?25l\e[17;9H\e[6n\e[5n\e[c\e[>c\e[18t\e[?2004$p");
        Assert.Equal(["\e[17;9R", "\e[0n", "\e[?1;2c", "\e[>0;1;0c", "\e[8;24;80t", "\e[?2004;1$y"], replies);
        Assert.True(screen.ApplicationCursorKeys);
        Assert.True(screen.BracketedPaste);
        Assert.False(screen.CursorVisible);
        Assert.Equal(new string(' ', 80), Text(screen, 16));
        screen.Feed("\e[?1;2004l\e[?25h");
        Assert.False(screen.ApplicationCursorKeys);
        Assert.False(screen.BracketedPaste);
        Assert.True(screen.CursorVisible);
    }

    [Fact]
    public void AttributesIncludeIndexedRgbAndIndependentResets()
    {
        var screen = new TerminalScreen(6, 1);
        Drip(screen, "\e[1;4;7;38;5;196;48;2;1;2;3mA\e[22;27;39mB\e[0mC");
        screen.Feed("\e[38:2::18:52:86;48:5:244mD\e[48;5;17;38;5;231mE\e[49;39mF");
        var row = screen.GetLine(0);
        Assert.Equal(new Cell("A", 0xFF0000, 0x010203, true, true, true), row[0]);
        Assert.Equal(new Cell("B", -1, 0x010203, Underline: true), row[1]);
        Assert.Equal(new Cell("C"), row[2]);
        Assert.Equal(new Cell("D", 0x123456, 0x808080), row[3]);
        Assert.Equal(new Cell("E", 0xFFFFFF, 0x00005F), row[4]);
        Assert.Equal(new Cell("F"), row[5]);
    }

    [Fact]
    public void ExplicitCursorMovementCancelsDeferredWrapWhileStylesDoNot()
    {
        var screen = new TerminalScreen(4, 2);
        screen.Feed("abcd");
        Assert.Equal((3, 0), (screen.CursorX, screen.CursorY));
        screen.Feed("\e[1mX");
        Assert.Equal("X   ", Text(screen, 1));
        Assert.True(screen.GetLine(1)[0].Bold);
        screen.Feed("yz!\rQ");
        Assert.Equal("Qyz!", Text(screen, 1));
        Assert.Equal(0, screen.TopLine);
        screen.Feed("\e[?7looooo");
        Assert.Equal("Qooo", Text(screen, 1));
        Assert.Equal(0, screen.TopLine);
    }

    [Fact]
    public void SplitUnicodeAndCombiningMarksOccupyTheirGridColumns()
    {
        var screen = new TerminalScreen(7, 2);
        Drip(screen, "A界e\u0301🤖\uFE0F🇸🇪!");
        var row = screen.GetLine(0);
        Assert.Equal("界", row[1].Text);
        Assert.True(row[2].Continuation);
        Assert.Equal("e\u0301", row[3].Text);
        Assert.Equal("🤖\uFE0F", row[4].Text);
        Assert.True(row[5].Continuation);
        Assert.Equal("", row[6].Text);
        Assert.Equal("🇸🇪", screen.GetLine(1)[0].Text);
        Assert.True(screen.GetLine(1)[1].Continuation);
        Assert.Equal("!", screen.GetLine(1)[2].Text);
        Drip(screen, "👩‍💻\uD800X");
        Assert.Equal("👩‍💻", screen.GetLine(1)[3].Text);
        Assert.Equal("�", screen.GetLine(1)[5].Text);
    }

    [Fact]
    public void ErasingInsertingOrCroppingThroughWideTextClearsBothHalves()
    {
        var screen = new TerminalScreen(6, 2);
        screen.Feed("A界BC\r\e[3G\e[X");
        Assert.Equal("A  BC ", Text(screen, 0));
        screen.Feed("\rA界BC\e[3G!");
        Assert.Equal("A !BC ", Text(screen, 0));
        screen.Feed("\r1234界\e[1G\e[@");
        Assert.Equal(" 1234 ", Text(screen, 0));
        screen.Feed("\r\nabc界");
        screen.Resize(4, 2);
        Assert.Equal("abc ", Text(screen, 1));
    }

    [Fact]
    public void HistoryUsesStableAbsoluteNumbersAcrossScrollAndResize()
    {
        var screen = new TerminalScreen(4, 2, historyLimit: 2);
        screen.Feed("A\r\nB\r\nC\r\nD\r\nE");
        Assert.Equal((1L, 3L), (screen.FirstLine, screen.TopLine));
        Assert.Equal("B   ", Text(screen, 1));
        Assert.Equal("D   ", Text(screen, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => screen.GetLine(0));
        screen.Resize(6, 4);
        Assert.Equal((1L, 1L), (screen.FirstLine, screen.TopLine));
        Assert.Equal("D     ", Text(screen, 3));
        Assert.Equal((1, 3), (screen.CursorX, screen.CursorY));
        screen.Resize(3, 2);
        Assert.Equal((1L, 3L), (screen.FirstLine, screen.TopLine));
        screen.Feed("F");
        Assert.Equal("EF ", Text(screen, 4));
    }

    [Fact]
    public void ViewingHistoryInANarrowViewportDoesNotDeleteArchivedText()
    {
        var screen = new TerminalScreen(6, 2);
        screen.Feed("abcdef\r\n1234界\r\nhello\r\nworld");
        screen.Resize(5, 2);
        Assert.Equal("abcde", Text(screen, 0));
        Assert.Equal("1234 ", Text(screen, 1));
        screen.Resize(6, 4);
        Assert.Equal("abcdef", Text(screen, 0));
        Assert.Equal("1234界", Text(screen, 1));
        Assert.True(screen.GetLine(1)[5].Continuation);
    }

    [Fact]
    public void DisablingHistoryStillAdvancesLineNumbers()
    {
        var screen = new TerminalScreen(1, 1, historyLimit: 0);
        screen.Feed("ABC");
        Assert.Equal((2L, 2L), (screen.FirstLine, screen.TopLine));
        Assert.Equal("C", Text(screen, 2));
        screen.Resize(3, 2);
        screen.Feed("D");
        Assert.Equal("CD ", Text(screen, 2));
    }

    [Fact]
    public void RegionScrollingOriginAndReverseIndexLeaveHistoryAndOutsideRowsAlone()
    {
        var screen = new TerminalScreen(4, 5);
        screen.Feed("0\r\n1\r\n2\r\n3\r\n4\e[2;4r\e[?6h\e[3;1H\nN");
        Assert.Equal(["0   ", "2   ", "3   ", "N   ", "4   "], Enumerable.Range(0, 5).Select(i => Text(screen, i)));
        screen.Feed("\e[H\eM");
        Assert.Equal(["0   ", "    ", "2   ", "3   ", "4   "], Enumerable.Range(0, 5).Select(i => Text(screen, i)));
        Assert.Equal(0, screen.TopLine);
        screen.Feed("\e[?6l\e[r\e[1;1H\e[M");
        Assert.Equal(0, screen.TopLine);
        Assert.Equal("4   ", Text(screen, 3));
        screen.Feed("\e[L");
        Assert.Equal("4   ", Text(screen, 4));
    }

    [Fact]
    public void EditorOperationsAndSavedCursorKeepCharacterAttributes()
    {
        var screen = new TerminalScreen(9, 3);
        screen.Feed("abcdef\r\e[2C\e[2P\e[@D");
        Assert.Equal("abDef    ", Text(screen, 0));
        screen.Feed("\e[4h+\e[4l\e[1m\e7\e[0m\e[2;1HBottom\e8!");
        Assert.Equal("abD+!f   ", Text(screen, 0));
        Assert.True(screen.GetLine(0)[4].Bold);
        screen.Feed("\e[2K\r!\t#");
        Assert.Equal("!       #", Text(screen, 0));
        screen.Feed("\e[2;1H\e(0lqqk\e(B");
        Assert.Equal("┌──┐om   ", Text(screen, 1));
    }

    [Fact]
    public void AlternatePageCanScrollAndResizeWithoutDestroyingPrimaryState()
    {
        var screen = new TerminalScreen(5, 2);
        screen.Feed("old\r\nmain\r\n>\e[?1049h");
        Assert.True(screen.AlternateScreen);
        screen.Feed("X\r\nY\r\nZ");
        Assert.Equal("Y    ", Text(screen, 0));
        Assert.Equal((0L, 0L), (screen.FirstLine, screen.TopLine));
        screen.Resize(7, 3);
        screen.Feed("\e[?1049l!");
        Assert.False(screen.AlternateScreen);
        Assert.Equal("old    ", Text(screen, 0));
        Assert.Equal("main   ", Text(screen, 1));
        Assert.Equal(">!     ", Text(screen, 2));
    }

    [Fact]
    public void ErasingHistoryKeepsVisibleRowsAndReportsOnlyPrimaryClears()
    {
        var screen = new TerminalScreen(5, 2);
        var erases = new List<int>();
        screen.EraseDisplay += erases.Add;
        screen.Feed("A\r\nB\r\nC\e[?1049h\e[2J\e[3J\e[?1049l\e[3J");
        Assert.Equal([3], erases);
        Assert.Equal((1L, 1L), (screen.FirstLine, screen.TopLine));
        Assert.Equal("B    ", Text(screen, 1));
        screen.Feed("\e[2J");
        Assert.Equal([3, 2], erases);
        Assert.Equal("     ", Text(screen, 2));
        Assert.Equal((1, 1), (screen.CursorX, screen.CursorY));
        screen.Feed("\ec");
        Assert.Equal([3, 2, 3], erases);
        Assert.Equal((0, 0), (screen.CursorX, screen.CursorY));
    }
}
