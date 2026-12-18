using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class StructureTests
{
    private static EditBuffer At(string marked)
    {
        int position = marked.IndexOf('^');
        Assert.NotEqual(-1, position);
        var buffer = new EditBuffer(marked.Remove(position, 1));
        buffer.Select(position, position);
        return buffer;
    }

    private static string[] Forms(string text) => EditBuffer.Forms(text)
        .Select(range => text.Substring(range.Start, range.Length)).ToArray();

    [Fact]
    public void ReaderPrefixesAndEscapesStayWithTheirOperands()
    {
        string[] expected =
        [
            "' ; quote\r\n (a . b)", "`(a ,x ,@ys ,.zs)", "#'(lambda (x) x)", "#+(and a b) (go)",
            "#-foo 'other", "#3(1 2)", "#2A((1) (2))", "#s(node :x 1)", "#P\"foo bar\"",
            "#1=(x . #1#)", "#xAF", "#*101", "#C(3 4)", "#:|a b|", "#.(error \"never read\")",
            @"a\ b", @"a\(b", @"x#y", @"|a\|; ()|suffix", @"#\Space", @"#\(", @"#\)", @"#\;"
        ];
        string text = " ; lead\n" + string.Join(" #| nested #|( )|# stuff |#\n", expected) + "; done";
        Assert.Equal(expected, Forms(text));
    }

    [Fact]
    public void OnlyRealDelimitersPairAndOnlyCommentsAreMuted()
    {
        var b = new EditBuffer("""(a "a\";)" #\( #\) \( |x (| #|outer #|)|# |# #(x)) ; )""");
        int vector = b.Text.IndexOf("(x)", StringComparison.Ordinal);
        Assert.Equal(vector + 3, b.Mate(0));
        Assert.Equal(vector, b.Mate(vector + 2));
        for (int i = 1; i < vector; i++) Assert.Equal(-1, b.Mate(i));
        Assert.False(b.Muted(b.Text.IndexOf(';')));
        Assert.True(b.Muted(b.Text.IndexOf("outer", StringComparison.Ordinal)));
        Assert.True(b.Muted(b.Text.IndexOf("|#", StringComparison.Ordinal) + 1));
        Assert.False(b.Muted(vector));
        Assert.True(b.Muted(b.Text.Length - 1));
        Assert.Equal(-1, b.Mate(-1));
        Assert.False(b.Muted(b.Text.Length));
    }

    [Theory]
    [InlineData("(incomplete")]
    [InlineData("'")]
    [InlineData(")")]
    [InlineData("#| open")]
    [InlineData("#\\")]
    [InlineData("a|b")]
    [InlineData("\"unterminated")]
    public void PreserveTheUnfinishedRangeForReaderDiagnostics(string tail)
    {
        Assert.Equal(new[] { "(ok)", tail }, Forms("(ok)  " + tail));
    }

    [Fact]
    public void DeepAndIncompleteInputKeepsSourceOffsets()
    {
        string source = new string('(', 20000) + "foo";
        Assert.Equal((0, source.Length), Assert.Single(EditBuffer.Forms(source)));
        var b = new EditBuffer(source);
        Assert.Equal((20000, 3), b.Expression());
        b.Type(')');
        Assert.Equal(19999, b.Mate(b.Text.Length - 1));
    }

    [Fact]
    public void PairingSkipsClosersAndProtectsNonemptyLists()
    {
        var b = new EditBuffer();
        foreach (char c in "(list \"hi\" #\\( #\\) )") b.Type(c);
        Assert.Equal("(list \"hi\" #\\( #\\) )", b.Text);
        Assert.Equal(b.Text.Length, b.Caret);
        b.Backspace();
        Assert.Equal(b.Text.Length - 1, b.Caret);
        b.Delete();
        Assert.Equal(b.Text.Length, b.Caret);
        b.Type(')');
        Assert.NotNull(b.Error);
        b.Type('(');
        Assert.Null(b.Error);
        b.Backspace();
        Assert.Equal("(list \"hi\" #\\( #\\) )", b.Text);
        b.Type('"');
        b.Delete();
        Assert.Equal(b.Text.Length, b.Caret);
    }

    [Theory]
    [InlineData("(print \"a^b\")")]
    [InlineData("(foo ; ^\n)")]
    [InlineData("#|unclosed ^")]
    [InlineData("a|foo^bar|")]
    [InlineData("a\\^")]
    [InlineData("#\\^")]
    public void ParenthesisInLiteralContextIsOneCharacter(string source)
    {
        var b = At(source);
        b.Type('(');
        Assert.Equal(source.Replace('^', '('), b.Text);
    }

    [Fact]
    public void PasteIsLiteralAndUndoRestoresSelectionDirection()
    {
        var b = new EditBuffer("old");
        b.Select(3, 0);
        b.Insert("(x\r\n)\r(");
        Assert.Equal("(x\n)\n(", b.Text);
        b.Undo();
        Assert.Equal(("old", 3, 0), (b.Selected, b.Anchor, b.Caret));
        b.Redo();
        Assert.Equal("(x\n)\n(", b.Text);
        b.Undo();
        b.Type('(');
        b.Redo();
        Assert.Equal(("(old)", "old"), (b.Text, b.Selected));
    }

    [Fact]
    public void NavigateExpandAndEvaluateAtThreeDepths()
    {
        var b = At("(list (inc val^ue) 'x) ; note\n(other)");
        Assert.Equal((11, 5), b.Expression());
        Assert.Equal((0, 21), b.Expression(true));
        b.Expand();
        Assert.Equal("value", b.Selected);
        Assert.Equal((11, 5), b.Expression(true));
        b.Expand();
        Assert.Equal("(inc value)", b.Selected);
        b.Next(1);
        Assert.Equal(20, b.Caret);
        b.Next(-1);
        Assert.Equal(18, b.Caret);
        b.Expand();
        Assert.Equal("'x", b.Selected);
        b.Expand();
        Assert.Equal("(list (inc value) 'x)", b.Selected);
        b.Next(1);
        Assert.Equal(b.Text.Length, b.Caret);
        b.Next(-1);
        Assert.Equal(b.Text.IndexOf("(other)", StringComparison.Ordinal), b.Caret);
    }

    [Fact]
    public void WrapUnwrapAndTransposeKeepCommentsAndQuotedForms()
    {
        var b = At("(f 'al^pha ; between\n #(b c))");
        b.Wrap();
        Assert.Equal("(f ('alpha) ; between\n #(b c))", b.Text);
        b.Unwrap();
        b.Transpose(1);
        Assert.Equal("(f #(b c) ; between\n 'alpha)", b.Text);
        b.Transpose(-1);
        Assert.Equal("(f 'alpha ; between\n #(b c))", b.Text);
        b.Undo();
        Assert.Equal("(f #(b c) ; between\n 'alpha)", b.Text);
    }

    [Fact]
    public void MoveDelimitersPastWholeFormsInEitherDirection()
    {
        var b = At("before '(foo^ bar) ; reason\n (g x)");
        string original = b.Text;
        b.Slurp(1);
        Assert.Equal("before '(foo bar ; reason\n (g x))", b.Text);
        b.Barf(1);
        Assert.Equal(original, b.Text);
        b.Slurp(-1);
        Assert.Equal("'(before foo bar) ; reason\n (g x)", b.Text);
        b.Barf(-1);
        Assert.Equal(original, b.Text);
        b.Slurp(1);
        b.Slurp(1);
        Assert.NotNull(b.Error);
        b.Undo();
        Assert.Equal(original, b.Text);
        Assert.Null(b.Error);
    }

    [Fact]
    public void AdjacentReaderFormsCannotFuseDuringMovement()
    {
        var empty = At("a^()b");
        empty.Unwrap();
        Assert.Equal("a b", empty.Text);
        var pair = At("(a^ b)c");
        pair.Barf(1);
        Assert.Equal("(a) b c", pair.Text);
        var atom = At("fo^o(bar)baz");
        atom.Transpose(1);
        Assert.Equal("(bar)foo baz", atom.Text);
        var quoted = At("^'(a) b");
        quoted.Slurp(1);
        Assert.Equal("'(a b)", quoted.Text);
    }

    [Fact]
    public void IndentBodyBindingAndArgumentLinesInOneUndo()
    {
        var b = new EditBuffer("(defun f (x)\n(let ((a 1)\n(b 2))\n(+ a\nb)))");
        string original = b.Text;
        b.Select(0, original.Length);
        b.Indent();
        Assert.Equal("(defun f (x)\n  (let ((a 1)\n        (b 2))\n    (+ a\n       b)))", b.Text);
        b.Undo();
        Assert.Equal(original, b.Text);
        b = At("(defun f (x)^)");
        b.NewLine();
        Assert.Equal("(defun f (x)\n  )", b.Text);
    }
}
