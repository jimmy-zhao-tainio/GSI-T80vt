using System.Numerics;
using System.Text;
using T80.Correlation;
using Xunit;

namespace T80.Tests;

public sealed class SourceIndexTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("GSI-Index-");

    private string FileOf(string name, string text, Encoding? encoding = null)
    {
        string path = Path.Combine(root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private SourceIndex Read(string path, Normalization? normalization = null) =>
        SourceIndex.Read(path, normalization ?? new(), CancellationToken.None);

    [Fact]
    public void OnlyCrAndLfSplitPhysicalLinesAsInTheEditor()
    {
        string file = FileOf("mixed.py", "x = 'a\u2028b'\r\n\ry = 'c\u0085d'\nz = 1");
        var index = Read(file);
        Assert.Equal([1, 3, 4], index.Points.Select(p => p.Line));
        Assert.Equal("x = 'a\u2028b'", index.Points[0].Text);
        Assert.Equal("y = 'c\u0085d'", index.Points[1].Text);
    }

    [Fact]
    public void TreeOrderAndSourceCoordinatesSurviveExclusionsBomAndComments()
    {
        string last = FileOf(@"z\last.CS", "// first\r\n\r\n    Call(4);   // test\t \r\n");
        string first = FileOf("a.py", "# header\n\n\tprint('åβ')  \n", Encoding.Unicode);
        FileOf("diagram.png", "ignored");
        FileOf(@"bin\generated.cs", "Ignored();");
        FileOf(@".git\private.py", "ignored()");
        FileOf("bad.cs", "\0binary");
        var index = Read(root.FullName);
        Assert.Equal(1, index.Skipped);
        Assert.Equal(new[] { first, last }, index.Points.Select(p => p.Path));
        Assert.All(index.Points, p => Assert.Equal(3, p.Line));
        Assert.Equal("\tprint('åβ')  ", index.Points[0].Text);
        Assert.Equal("    Call(4);   // test\t ", index.Points[1].Text);
        Assert.All(index.Points, p => Assert.Equal(0UL, p.Print.Context));
        Assert.Equal(index.Points, Read(root.FullName).Points);
    }

    [Fact]
    public void NormalizationChannelsRetainOperatorsCallsAndIdentifierEvidence()
    {
        Fingerprint Print(string s, Normalization? mode = null) =>
            Assert.Single(Read(FileOf("test.cs", s), mode).Points).Print;
        var a = Print("  var left = Calc(input, 2); // original");
        var b = Print("var  right= Calc(other,2);");
        Assert.Equal(a.Tokens, b.Tokens);
        Assert.Equal(a.Shape, b.Shape);
        Assert.NotEqual(a.Names, b.Names);
        Assert.NotEqual(a.Tokens, Print("var right = Other(input,2);").Tokens);
        Assert.NotEqual(a.Tokens, Print("var right = Calc(other,3);").Tokens);
        Assert.Equal(a.Shape, Print("var right = Calc(other,3);").Shape);
        Assert.NotEqual(Print("x += y;").Shape, Print("x -= y;").Shape);
        Assert.Equal(Print("x = 0xfe - 1;").Shape, Print("x = 0xfe-1;").Shape);
        Assert.NotEqual(Print("x += x;").Tokens, Print("x += y;").Tokens);
        Assert.NotEqual(Print("a(); // c", new(Comments: false)).Tokens, Print("a();").Tokens);
        Assert.NotEqual(Print("  a();", new(Whitespace: false)).Tokens, Print("a();").Tokens);
        Assert.NotEqual(Print("a = 1", new(LocalIdentifiers: false)).Tokens,
            Print("b = 1", new(LocalIdentifiers: false)).Tokens);
        Assert.Equal(Print("a = 0xfe; Go(\"a\");", new(Literals: true)).Tokens,
            Print("b = 23; Go(\"b\");", new(Literals: true)).Tokens);
    }

    [Fact]
    public void CommentsAreLexicalAndDoNotEatExpressionsInOtherLanguages()
    {
        Fingerprint[] Lines(string ext, string source) =>
            Read(FileOf("tokens." + ext, source)).Points.Select(p => p.Print).ToArray();
        var csharp = Lines("cs", "/* block\nmore */ Show(\"https://x\"); // tr\nShow(\"https://x\");\nShow(\"https://y\");");
        Assert.Equal(3, csharp.Length);
        Assert.Equal(csharp[0].Tokens, csharp[1].Tokens);
        Assert.NotEqual(csharp[1].Tokens, csharp[2].Tokens);
        var python = Lines("py", "a = x // 2 # comment\nb = y // 2\na = x // 3\ns = '#a'\ns = '#b'");
        Assert.Equal(python[0].Tokens, python[1].Tokens);
        Assert.NotEqual(python[1].Tokens, python[2].Tokens);
        Assert.NotEqual(python[3].Tokens, python[4].Tokens);
        var lisp = Lines("lisp", "#| comment #| inner |#\nmore |#\n(+ x y) ; ok\n(+ a b)\n(- a b)\n(write-string \";x\")\n(write-string \";y\")");
        Assert.Equal(5, lisp.Length);
        Assert.Equal(lisp[0].Tokens, lisp[1].Tokens);
        Assert.NotEqual(lisp[1].Tokens, lisp[2].Tokens);
        Assert.NotEqual(lisp[3].Tokens, lisp[4].Tokens);
    }

    [Fact]
    public void OneMissingValidationAmongSeventeenBodiesMapsToActualSourceLines()
    {
        string Method(int i) => $"void F{i}(int arg{i})\n{{\n  Begin(arg{i});\n" +
            (i == 16 ? "" : $"  Validate(arg{i});\n") + $"  Commit(arg{i});\n}}\n";
        string text = string.Concat(Enumerable.Range(0, 17).Select(Method));
        var index = Read(FileOf("batch.cs", text));
        var gap = Assert.Single(index.FindGaps(index, 16, default));
        Assert.Equal(16, gap.Support);
        Assert.Equal(4, index.Points[gap.X].Line);
        Assert.Equal("  Validate(arg0);", index.Points[gap.X].Text);
        Assert.Equal(100, index.Points[gap.Y].Line);
        Assert.Equal("  Commit(arg16);", index.Points[gap.Y].Text);
        Assert.Empty(index.FindGaps(index, 17, default));
        Assert.Equal(index.Points[2].Print.Context, index.Points[6].Print.Context);
        Assert.NotEqual(index.Points[3].Print.Context, index.Points[gap.Y].Print.Context);
    }

    [Fact]
    public void SeparateAxesDoNotBridgeFilesAndAbstainOnEquallyCommonAlternatives()
    {
        const string valid = "open()\nvalidate()\ncommit()\n";
        string reference = FileOf(@"base\before.py", string.Concat(Enumerable.Repeat(valid, 4)));
        string other = FileOf(@"test\after.py", "open()\n\ncommit()");
        var left = Read(Path.GetDirectoryName(reference)!);
        var right = Read(Path.GetDirectoryName(other)!);
        Assert.Equal(new Gap(1, 1, 4), Assert.Single(left.FindGaps(right, 3, default)));
        Assert.Empty(right.FindGaps(left, 1, default));
        FileOf(@"split\one.py", "open()");
        FileOf(@"split\two.py", "commit()");
        Assert.Empty(left.FindGaps(Read(Path.Combine(root.FullName, "split")), 3, default));
        FileOf(@"base\choice.py", string.Concat(Enumerable.Repeat("open()\nreview()\ncommit()\n", 4)));
        Assert.Empty(Read(Path.GetDirectoryName(reference)!).FindGaps(right, 3, default));
    }

    [Fact]
    public void MultipleMissingStepsHaveDistinctWitnessesWhenAvailable()
    {
        var full = Read(FileOf("before.lisp", string.Concat(Enumerable.Repeat("(open x)\n(test x)\n(close x)\n", 4))));
        var shortForm = Read(FileOf("after.lisp", "(open a)\n(close a)\n(open b)\n(close b)"));
        Assert.Equal([new Gap(1, 1, 4), new Gap(4, 3, 4)], full.FindGaps(shortForm, 3, default));
    }

    [Fact]
    public void TreeSkipsInvalidEncodingAndLargeFilesWithoutLosingTheFollowingFile()
    {
        string malformed = FileOf("a.cs", "");
        File.WriteAllBytes(malformed, [0xff, 0x80]);
        string large = FileOf("b.cs", "");
        using (var stream = File.OpenWrite(large)) stream.SetLength(32 * 1024 * 1024 + 1);
        string good = FileOf("c.cs", "Go();");
        var index = Read(root.FullName);
        Assert.Equal(2, index.Skipped);
        Assert.Equal(good, Assert.Single(index.Points).Path);
        Assert.Throws<InvalidDataException>(() => Read(malformed));
        Assert.Throws<InvalidDataException>(() => Read(large));
    }

    [Fact]
    public void ExplicitTracesKeepBareEventsAndRejectBinaryData()
    {
        var trace = Read(FileOf("actual.trace", "OPEN\nCHECK\nCLOSE\n"));
        var shortTrace = Read(FileOf("short.unlisted", "OPEN\nCLOSE\n"));
        Assert.Equal(new Gap(1, 1, 1), Assert.Single(trace.FindGaps(shortTrace, 1, default)));
        Assert.Throws<InvalidDataException>(() => Read(FileOf("not-a-trace.bin", "a\0b")));
    }

    [Fact]
    public void DenseRepeatsHaveBoundedSketchesAndCanBeCancelled()
    {
        string file = FileOf("many.cs", string.Concat(Enumerable.Repeat("Accept(x);\n", 30000)));
        var index = Read(file);
        Assert.Equal(30000, index.Points.Length);
        var f = index.Points[15000].Print;
        foreach (ulong channel in new[] { f.Tokens, f.Shape, f.Context, f.Names })
            Assert.InRange(BitOperations.PopCount(channel), 1, 9);
        Assert.Empty(index.FindGaps(index, 1, default));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => SourceIndex.Read(file, new(), cancel.Token));
        Assert.Throws<OperationCanceledException>(() => index.FindGaps(index, 1, cancel.Token));
    }

    public void Dispose() => root.Delete(true);
}
