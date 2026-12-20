using System.Text;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

// Go through the same token boundary used by the window. No fixture
// mutates the document or command state directly.
public sealed class ViCommandTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("t80-vi-");
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;
    private string Body => Pane.Document.Text.ToString();
    private int At => Pane.Caret;
    private string FileName => Path.Combine(dir.FullName, "draft [2] $x.txt");

    public ViCommandTests() => vi = new ViDesk(image, () => { });

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
        dir.Delete(true);
    }

    private void Start(string contents)
    {
        File.WriteAllText(FileName, contents);
        vi.Open(FileName);
        Assert.True(vi.Visible, vi.Message);
        Assert.Equal(contents.ReplaceLineEndings("\n"), Body);
    }

    private void Feed(string input)
    {
        foreach (char ch in input)
            if (ch == '\e') Assert.True(vi.Key(Keys.Escape));
            else if (ch == '\n') Assert.True(vi.Key(Keys.Enter));
            else if (ch == '\b') Assert.True(vi.Key(Keys.Back));
            else if (ch == '\x17') Assert.True(vi.Key(Keys.Control | Keys.W));
            else vi.Type(ch);
    }

    [Fact]
    public void PlainYankCopiesToWindowsAndRegisterZeroSurvivesADelete()
    {
        Start("alpha beta gamma\r\ndelta\r\n");
        var copies = new List<string>();
        vi.CopyToClipboard = copies.Add;
        Feed("yiwwdiw");
        Assert.Equal("alpha  gamma\ndelta\n", Body);
        Feed("\"0P");
        Assert.Equal("alpha alpha gamma\ndelta\n", Body);
        Assert.Equal(["alpha"], copies);
        Feed("Gyyggv4ly");
        Assert.Equal(["alpha", "delta\r\n", "alpha"], copies);
        Feed("G\"ayiwgg\"_yy");
        Assert.Equal(3, copies.Count);
        Feed("\"aP");
        Assert.StartsWith("deltaalpha", Body);
    }

    [Fact]
    public void ClipboardOptionControlsOnlyImplicitCopies()
    {
        Start("one two");
        var copies = new List<string>();
        vi.CopyToClipboard = copies.Add;
        Feed(":set clipboard?\n");
        Assert.Equal("clipboard=unnamedplus", vi.Message);
        Feed(":set clipboard=\nyiwP");
        Assert.Null(vi.Message);
        Assert.Equal("oneone two", Body);
        Assert.Empty(copies);
        Feed("w\"+yiw");
        Assert.Equal(["two"], copies);
        Feed(":set clipboard=unnamedplus\n0/two\nygn");
        Assert.Null(vi.Message);
        Assert.Equal(["two", "two"], copies);
        Feed("ciwthree\e");
        Assert.Equal(2, copies.Count);
    }

    [Fact]
    public void LineYanksPreserveTextAndOnlyConvertDocumentNewlines()
    {
        const string text = "one\u2028two\nthree\n";
        File.WriteAllText(FileName, text);
        vi.Open(FileName);
        Assert.Equal(text, Body);
        string? copied = null;
        vi.CopyToClipboard = text => copied = text;
        Feed("2yy");
        Assert.Equal("one\u2028two\r\nthree\r\n", copied);
    }

    [Fact]
    public void ABusyClipboardDoesNotLoseTheLocalYank()
    {
        Start("alpha beta");
        vi.CopyToClipboard = _ => throw new System.Runtime.InteropServices.ExternalException("busy");
        Feed("yiw");
        Assert.Contains("clipboard", vi.Message, StringComparison.OrdinalIgnoreCase);
        Feed("P");
        Assert.Equal("alphaalpha beta", Body);
    }

    [Fact]
    public void WrapIsLocalToEachSplitAndLeavesTheFileAndUndoHistoryAlone()
    {
        const string text = "one two three four five six\r\nsecond line\r\n";
        Start(text);
        var saved = File.ReadAllBytes(FileName);
        Assert.False(Pane.SoftWrap);
        Feed(":set wrap\n:vsplit\n");
        Assert.Null(vi.Message);
        Assert.True(Pane.SoftWrap);
        Assert.True(vi.Key(Keys.Alt | Keys.Z));
        Assert.False(Pane.SoftWrap);
        Assert.True(vi.Panes.All[0].SoftWrap);
        Feed(":set wrap!\n");
        Assert.True(Pane.SoftWrap);
        Feed(":set nowrap\n");
        Assert.False(Pane.SoftWrap);
        Assert.False(vi.Dirty);
        Feed(":w\n");
        Assert.Equal(saved, File.ReadAllBytes(FileName));
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void SettingWrapWhileReadingKeepsTheScrollPositionUntilAMotion()
    {
        Start(string.Join('\n', Enumerable.Range(0, 40).Select(i => $"line {i}")));
        var area = new Rectangle(0, 0, 80, 64);
        using var font = new VgaSurface(area.Size, 1);
        void Paint() => vi.Draw(font, area, true);
        Paint();
        Pane.Scroll(14);
        foreach (char ch in ":set wrap")
        {
            vi.Type(ch);
            Paint();
            Assert.Equal(14, Pane.Top);
        }
        Feed("\n");
        Paint();
        Assert.True(Pane.SoftWrap);
        Assert.Equal(14, Pane.Top);
        Assert.Equal(0, At);
        Feed("/line 2\n");
        Paint();
        Assert.Equal(2, Pane.Top);
        Assert.Equal(14, At);
    }

    [Fact]
    public void DisplayMotionsAndLineMotionsUseDifferentRowsAndColumns()
    {
        Start("abc def ghi jkl\n0123456789");
        Pane.Place(new(0, 0, 48, 64), 8, 16);
        Feed(":set wrap\nl2gj");
        Assert.Equal(9, At);
        Feed("gk");
        Assert.Equal(5, At);
        Feed("j");
        Assert.Equal(21, At);
        Feed("k");
        Assert.Equal(5, At);
        Assert.True(vi.Key(Keys.Down));
        Assert.Equal(9, At);
        Assert.True(vi.Key(Keys.PageUp));
        Assert.Equal(1, At);
        Feed("dgj");
        Assert.Equal("aef ghi jkl\n0123456789", Body);
        Feed("u");
        Assert.Equal("abc def ghi jkl\n0123456789", Body);
    }

    [Fact]
    public void WrappedInsertionAndSearchKeepSourceOffsetsAcrossWordBreaks()
    {
        Start("abc def ghi jkl\nnext line");
        Pane.Place(new(0, 0, 48, 64), 8, 16);
        Assert.True(vi.Key(Keys.Alt | Keys.Z));
        Feed("/def ghi\n");
        Assert.Equal(4, At);
        Feed("i");
        Assert.True(vi.Key(Keys.Down));
        Assert.Equal(8, At);
        Assert.True(vi.Key(Keys.Right));
        Assert.True(vi.Key(Keys.Up));
        Assert.Equal(5, At);
        Feed("!\e");
        Assert.Equal("abc d!ef ghi jkl\nnext line", Body);
        Feed("u");
        Assert.Equal("abc def ghi jkl\nnext line", Body);
        Assert.True(Pane.SoftWrap);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void CountedOperatorsAndInsertedTextAreOneChangeEach()
    {
        Start("one two three four five six\nnext\n");
        Feed("2d2w");
        Assert.Equal("five six\nnext\n", Body);
        Feed("ciwSIX\e");
        Assert.Equal("SIX six\nnext\n", Body);
        Feed("w.");
        Assert.Equal("SIX SIX\nnext\n", Body);
        Feed("2u");
        Assert.Equal("five six\nnext\n", Body);
        Assert.True(vi.Key(Keys.Control | Keys.R));
        Assert.Equal("SIX six\nnext\n", Body);
        Feed("uu");
        Assert.False(vi.Dirty);
        Assert.Equal(0, At);
        Assert.Equal(0, image.Generation);
    }

    [Fact]
    public void NewLinesPasteAndBackspaceStayInOneTransaction()
    {
        Start("alpha\nbeta");
        Feed("A!\nhi\b");
        vi.Paste("ere\r\n42");
        Feed("\e");
        Assert.Equal("alpha!\nhere\n42\nbeta", Body);
        Feed("u");
        Assert.Equal("alpha\nbeta", Body);
        Feed("oONE\eOZERO\e");
        Assert.Equal("alpha\nZERO\nONE\nbeta", Body);
        Feed("J");
        Assert.Equal("alpha\nZERO ONE\nbeta", Body);
        Feed("Gdd");
        Assert.Equal("alpha\nZERO ONE", Body);
        Feed("p");
        Assert.Equal("alpha\nZERO ONE\nbeta", Body);
    }

    [Fact]
    public void RealWorldMotionCombinationsRespectLineEndsAndColumn()
    {
        Start("0123456789\na\nABCDEFGHIJ\n");
        Feed("7ljj");
        Assert.Equal(20, At);
        Feed("gg$jk");
        Assert.Equal(9, At);
        Feed("0f6");
        Assert.Equal(6, At);
        Feed("dT2");
        Assert.Equal("012789\na\nABCDEFGHIJ\n", Body);
        Feed("ggdG");
        Assert.Equal("", Body);
        Feed("2uG");
        Assert.Equal(13, At);
        Feed("gg:set jkl;\n;;kj");
        Assert.Equal(11, At);
        Feed("l;");
        Assert.Equal(1, At);
        Feed(":set hjkl\nh");
        Assert.Equal(0, At);
    }

    [Fact]
    public void MatchIgnoresStringsAndOperatorsUseTheExactObject()
    {
        Start("f(\"ignore )\", (a + b)) tail");
        Feed("%");
        Assert.Equal(21, At);
        Feed("%");
        Assert.Equal(1, At);
        Feed("d%");
        Assert.Equal("f tail", Body);
        Feed("u/a +\nci(4\e");
        Assert.Equal("f(\"ignore )\", (4)) tail", Body);
        Feed("da(");
        Assert.Equal("f(\"ignore )\", ) tail", Body);
    }

    [Fact]
    public void SearchesWrapAndLiteralSubstitutionUsesTheRequestedRange()
    {
        Start("blue/grey BLUE\nblue blue\nstone\n");
        Feed(":set ic\n/blue\n");
        Assert.Equal(10, At);
        Feed("n");
        Assert.Equal(15, At);
        Feed("2n");
        Assert.Equal(0, At);
        Feed("N");
        Assert.Equal(20, At);
        Feed("?stone\n");
        Assert.Equal(25, At);
        Feed(":1,2s/blue/ash/\n");
        Assert.Equal("ash/grey BLUE\nash blue\nstone\n", Body);
        Feed("u:%s/blue/r\\/g/g\n");
        Assert.Equal("r/g/grey r/g\nr/g r/g\nstone\n", Body);
        Feed("u");
        Assert.False(vi.Dirty);
        Feed("ggd/grey\n");
        Assert.Equal("grey BLUE\nblue blue\nstone\n", Body);
    }

    [Fact]
    public void VisualTextObjectsSelectWhatTheCorrespondingOperatorWouldEdit()
    {
        Start("one (two three) end\n");
        Feed("2wviwd");
        Assert.False(vi.Inserting);
        Assert.Equal("one ( three) end\n", Body);
        Feed("uva(d");
        Assert.Equal("one  end\n", Body);
        Feed("u02wvaw~");
        Assert.Equal("one (TWO three) end\n", Body);
    }

    [Fact]
    public void RegistersVisualEditsAndMacrosCompose()
    {
        Start("one\ntwo\nthree\n");
        Feed("\"ayyjyyG\"ap");
        Assert.Equal("one\ntwo\nthree\none\n", Body);
        Feed("ggVjd");
        Assert.Equal("three\none\n", Body);
        Feed("P");
        Assert.Equal("one\ntwo\nthree\none\n", Body);
        Feed("ggqaI> \ejq2@a");
        Assert.Equal("> one\n> two\n> three\none\n", Body);
        Feed("0vld");
        Assert.Equal("> one\n> two\n> three\ne\n", Body);
        Feed("u");
        Assert.Equal("> one\n> two\n> three\none\n", Body);
    }

    [Fact]
    public void ViewsOfSharedBufferTrackChangesAndCanCloseIndependently()
    {
        Start("abc\ndef\nghi\n");
        Feed("jl:vsplit\n");
        var first = vi.Panes.All[0];
        Assert.Equal(5, first.Caret);
        Assert.Same(first.Document, Pane.Document);
        Feed("ggOxyz\e");
        Assert.Equal(9, first.Caret);
        Feed("\u0017h");
        Assert.Same(first, Pane);
        Feed("u");
        Assert.Equal("abc\ndef\nghi\n", Body);
        Assert.Equal(0, At); // The edit started at gg, before opening a line.
        Feed("j:split\n");
        Assert.Equal(3, vi.Panes.All.Count);
        Feed("A!\e:q\n");
        Assert.Equal(2, vi.Panes.All.Count);
        Feed("\u0017w:only\n:q\n");
        Assert.Single(vi.Panes.All);
        Assert.True(vi.Visible);
        Assert.Contains("Unsaved", vi.Message);
        Feed(":wq\n");
        Assert.False(vi.Visible);
        Assert.Equal("abc\ndef!\nghi\n", File.ReadAllText(FileName));
    }

    [Fact]
    public void HidingADirtyBufferNeverMakesQuitLoseIt()
    {
        Start("draft");
        Feed("A!\e:vnew\nix\e:only\n");
        Assert.Equal("x", Body);
        Feed(":q!\n");
        Assert.True(vi.Visible);
        Assert.Contains("Unsaved", vi.Message);
        Feed(":b1\n");
        Assert.Equal("draft!", Body);
        Feed(":wa\n");
        Assert.True(vi.Visible);
        Assert.Contains("name", vi.Message);
        Feed(":bn\n:wqa other.txt\n");
        Assert.True(vi.Visible);
        Feed(":w other.txt\n:wqa\n");
        Assert.False(vi.Visible);
        Assert.Equal("draft!", File.ReadAllText(FileName));
        Assert.Equal("x", File.ReadAllText(Path.Combine(dir.FullName, "other.txt")));
    }

    [Fact]
    public void WriteQuitVerifiesOriginalAndNeverQuietlyOverwritesAnotherFile()
    {
        Start("abc\r\ndef\r\n");
        Feed("A!\e");
        File.WriteAllText(FileName, "concurrent");
        Feed(":wq\n");
        Assert.Equal("concurrent", File.ReadAllText(FileName));
        Assert.True(vi.Visible && vi.Dirty);
        string other = Path.Combine(dir.FullName, "second file.txt");
        File.WriteAllText(other, "untouched");
        Feed(":wq second file.txt\n");
        Assert.Equal("untouched", File.ReadAllText(other));
        Assert.True(vi.Visible && vi.Dirty);
        Feed(":wq!\n");
        Assert.False(vi.Visible);
        Assert.Equal("abc!\r\ndef\r\n", File.ReadAllText(FileName));
    }

    [Fact]
    public void NewFilesAndReloadUseTheActiveDirectory()
    {
        vi.Open(directory: dir.FullName);
        Feed("i42\e:w new [1].txt\n");
        string path = Path.Combine(dir.FullName, "new [1].txt");
        Assert.Equal("42", File.ReadAllText(path));
        File.WriteAllText(path, "next");
        Feed("A!\e:e\n");
        Assert.Equal("42!", Body);
        Feed(":e!\n");
        Assert.Equal("next", Body);
        Feed(":vs new [1].txt\n");
        Assert.Same(vi.Panes.All[0].Document, Pane.Document);
        Feed(":qa\n");
        Assert.False(vi.Visible);
    }

    [Fact]
    public void HugeAddressesReportAnErrorAndLeaveTheCurrentDocumentIntact()
    {
        Start("abc");
        Feed(":2147483648\n");
        Assert.Contains("range", vi.Message);
        Feed(":1,2147483648s/a/b/\n");
        Assert.Contains("range", vi.Message);
        Assert.False(vi.Dirty);
    }

    [Fact]
    public void InsertVerticalMotionAndReplacementNeverSplitACardGlyph()
    {
        Start("\U0001F680");
        Feed("Ox");
        vi.Key(Keys.Down);
        Feed("y\e");
        Assert.Equal("x\n\U0001F680y", Body); // one display cell to the right of the glyph
        Feed("urZ");
        Assert.Equal("Z", Body);
        Feed("uvrZ");
        Assert.Equal("Z", Body);
    }

    [Fact]
    public void PasteCancelsAnUnfinishedMotionAndPromptBackspaceRemovesOneGlyph()
    {
        Start("");
        Feed("r");
        vi.Paste("\U0001F680");
        vi.Paste("a");
        Assert.Equal("a\U0001F680", Body);
        Feed(":s/a/");
        vi.Paste("\U0001F680");
        Feed("\bx/\n");
        Assert.Equal("x\U0001F680", Body);
    }

    [Fact]
    public void CardFallbackDoesNotDestroyTheSource()
    {
        const string text = "a\U0001F680b \u00e5";
        Start(text);
        Feed("lx");
        Assert.Equal("ab \u00e5", Body);
        Feed("uA!\e:wq\n");
        Assert.Equal(Encoding.UTF8.GetBytes(text + "!"), File.ReadAllBytes(FileName));
    }
}
