using System.Text;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViStorageTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("t80-vi-tests-");
    private string FileName(string name) => Path.Combine(dir.FullName, name);
    public void Dispose() => dir.Delete(recursive: true);

    [Fact]
    public void EmptyAndTrailingLinesIncludeTheirEndpoint()
    {
        var empty = Rope.From("");
        Assert.Equal(1, empty.Lines);
        Assert.Equal(0, empty.Start(0));
        Assert.Equal(0, empty.End(0));
        Assert.Equal(0, empty.LineAt(0));
        var text = empty.Replace(0, 0, "a\n\n😀\n");
        Assert.Equal(4, text.Lines);
        Assert.Equal([0, 2, 3, 6], Enumerable.Range(0, 4).Select(text.Start));
        Assert.Equal([1, 2, 5, 6], Enumerable.Range(0, 4).Select(text.End));
        Assert.Equal([0, 0, 1, 2, 2, 2, 3], Enumerable.Range(0, 7).Select(text.LineAt));
        Assert.Equal("😀", text.Slice(3, 2));
        Assert.Same(text, text.Replace(3, 2, "😀"));
        Assert.Throws<ArgumentOutOfRangeException>(() => text.Start(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => text.End(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => text.LineAt(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => text.Replace(5, 2, "x"));
    }

    [Fact]
    public void RandomEditingLinePositionsAndSearchAgreeWithFlatText()
    {
        var rng = new Random(1984);
        string flat = string.Concat(Enumerable.Repeat("αβxyzABCD\n", 1400));
        var original = Rope.From(flat);
        var text = original;
        for (int i = 0; i < 500; i++)
        {
            int start = rng.Next(flat.Length + 1);
            int count = i % 3 == 0 ? 0 : rng.Next(Math.Min(1300, flat.Length - start) + 1);
            string inserted = i % 3 == 1 ? "" : string.Concat(Enumerable.Repeat("xyZ\nä", rng.Next(260)));
            flat = flat.Remove(start, count).Insert(start, inserted);
            text = text.Replace(start, count, inserted);
            Assert.Equal(flat, text.ToString());
            Assert.Equal(1 + flat.AsSpan().Count('\n'), text.Lines);

            int p = rng.Next(flat.Length + 1);
            int line = flat.AsSpan(0, p).Count('\n');
            Assert.Equal(line, text.LineAt(p));
            Assert.Equal(flat.AsSpan(0, p).LastIndexOf('\n') + 1, text.Start(line));
            int end = flat.IndexOf('\n', p);
            Assert.Equal(end < 0 ? flat.Length : end, text.End(line));
            if (p < flat.Length) Assert.Equal(flat[p], text[p]);

            const string needle = "XYZ\näx";
            int span = Math.Min(flat.Length, p + needle.Length);
            Assert.Equal(flat.IndexOf(needle, p, StringComparison.OrdinalIgnoreCase),
                text.Find(needle, p, false, true));
            Assert.Equal(flat.AsSpan(0, span).LastIndexOf(needle, StringComparison.OrdinalIgnoreCase),
                text.Find(needle, p, true, true));
        }
        Assert.Equal(string.Concat(Enumerable.Repeat("αβxyzABCD\n", 1400)), original.ToString());
    }

    [Fact]
    public void LiteralSearchCrossesLeavesAndScanBlocksInEitherDirection()
    {
        const string needle = "A.*Ω";
        string gap = new('x', 4095);
        var text = Rope.From(gap + needle + gap + needle + gap);
        int a = gap.Length, b = 2 * gap.Length + needle.Length;
        Assert.Equal(a, text.Find(needle, 0, false));
        Assert.Equal(a, text.Find(needle, a, false));
        Assert.Equal(b, text.Find(needle, a + 1, false));
        Assert.Equal(b, text.Find(needle, text.Length, true));
        Assert.Equal(b, text.Find("a.*ω", b, true, true));
        Assert.Equal(a, text.Find(needle, b - 1, true));
        Assert.Equal(-1, text.Find(needle, a - 1, true));
        Assert.Equal(-1, text.Find(needle, b + 1, false));
        Assert.Equal(-1, text.Find("a.*ω", b, true));
        Assert.Equal(a, text.Find(needle + gap + needle, 0, false));
        Assert.Equal(a, text.Find(needle + gap + needle, text.Length, true));
    }

    [Fact]
    public void UndoAndRedoExposeEachDisjointDeltaWithTheCorrectIntermediateText()
    {
        var doc = new Document();
        doc.Replace(0, 0, "abcdef", 0, 6);
        int mark = 3;
        var seen = new List<(int Start, int Removed, int Inserted, string Text)>();
        doc.Changed += (p, r, n) =>
        {
            mark = Document.Track(mark, p, r, n);
            seen.Add((p, r, n, doc.Text.ToString()));
        };
        doc.Replace(3, 0, "\r\n", 3, 4);
        doc.Replace(4, 0, "X", 4, 5, join: true);
        doc.Replace(0, 1, "yy", 0, 2, join: true);
        Assert.Equal(6, mark);
        Assert.Equal(3, doc.Undo());
        Assert.Equal(3, mark);
        Assert.Equal(2, doc.Redo());
        Assert.Equal(6, mark);
        Assert.Equal(new[]
        {
            (3, 0, 1, "abc\ndef"), (4, 0, 1, "abc\nXdef"), (0, 1, 2, "yybc\nXdef"),
            (0, 2, 1, "abc\nXdef"), (3, 2, 0, "abcdef"),
            (3, 0, 2, "abc\nXdef"), (0, 1, 2, "yybc\nXdef")
        }, seen);
        Assert.Equal(8, doc.Revision);
        Assert.Equal(3, doc.Undo());
        doc.Replace(0, 0, "!", 0, 1, join: true);
        Assert.Null(doc.Redo());
        Assert.Equal(0, doc.Undo());
        Assert.Equal("abcdef", doc.Text.ToString());
    }

    [Fact]
    public void SavingCreatesAHistoryBoundaryAndNoOpEditsKeepRedo()
    {
        var doc = Document.Open(FileName("new"));
        Assert.False(doc.Dirty);
        Assert.Null(doc.Undo());
        doc.Replace(0, 0, "one\r\ntwo", 0, 7);
        doc.Save();
        Assert.Equal("one\ntwo"u8.ToArray(), File.ReadAllBytes(doc.Path!));
        doc.Replace(6, 1, "", 7, 6, join: true);
        doc.Replace(5, 1, "", 6, 5, join: true);
        Assert.True(doc.Dirty);
        Assert.Equal(7, doc.Undo());
        Assert.False(doc.Dirty);
        long revision = doc.Revision;
        doc.Replace(3, 1, "\r\n", 3, 4);
        Assert.Equal(revision, doc.Revision);
        Assert.Equal(5, doc.Redo());
        Assert.True(doc.Dirty);
        Assert.Equal("one\nt", doc.Text.ToString());
    }

    [Fact]
    public void SaveAndSaveAsPreserveBomEncodingAndMixedTerminators()
    {
        Encoding[] formats = [new UTF8Encoding(false), new UTF8Encoding(true),
            new UnicodeEncoding(false, true), new UnicodeEncoding(true, true),
            new UTF32Encoding(false, true), new UTF32Encoding(true, true)];
        foreach (var encoding in formats)
        {
            byte[] Bytes(string s) => [.. encoding.GetPreamble(), .. encoding.GetBytes(s)];
            const string source = "Å\r\nβ\nΔ\r金😀\u2028";
            string path = FileName("source");
            string copy = FileName(Path.GetRandomFileName());
            File.WriteAllBytes(path, Bytes(source));
            var doc = Document.Open(path);
            Assert.Equal("Å\nβ\nΔ\n金😀\u2028", doc.Text.ToString());
            doc.Save();
            Assert.Equal(Bytes(source), File.ReadAllBytes(path));
            doc.Save(copy);
            Assert.Equal(Bytes(source), File.ReadAllBytes(copy));
            doc.Replace(0, 1, "å\n!", 0, 3);
            doc.Save();
            Assert.Equal(Bytes("å\r\n!\r\nβ\nΔ\r金😀\u2028"), File.ReadAllBytes(copy));
            doc.Undo();
            doc.Save();
            Assert.Equal(Bytes(source), File.ReadAllBytes(copy));
        }
    }

    [Fact]
    public void AdjacentCrAndLfAfterDeletionStillRepresentTwoSeparateLineBreaks()
    {
        string path = FileName("mixed");
        File.WriteAllText(path, "a\rb\nc");
        var doc = Document.Open(path);
        doc.Replace(2, 1, "", 2, 2);
        doc.Save();
        Assert.Equal("a\n\nc", Document.Open(path).Text.ToString());
    }

    [Fact]
    public void LargeSingleLineAndSurrogateSplitAcrossLeavesRoundTrip()
    {
        string path = FileName("long");
        string source = new string('a', 511) + "😀" + new string('b', 2_097_152 - 513);
        File.WriteAllText(path, source);
        var doc = Document.Open(path);
        Assert.Equal(source.Length, doc.Text.End(0));
        Assert.Equal(511, doc.Text.Find("😀bb", 0, false));
        doc.Replace(doc.Text.Length - 1, 1, "z", 0, 0);
        doc.Save();
        Assert.Equal(source[..^1] + "z", File.ReadAllText(path));
    }

    [Fact]
    public void StaleContentDeletionAndNewFileCollisionsRequireExplicitForce()
    {
        string path = FileName("original"), other = FileName("other");
        File.WriteAllText(path, "old");
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        var doc = Document.Open(path);
        doc.Replace(0, 3, "new", 0, 3);
        File.WriteAllText(path, "xxx");
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.ThrowsAny<IOException>(() => doc.Save());
        Assert.Equal("xxx", File.ReadAllText(path));
        Assert.True(doc.Dirty);
        doc.Save(force: true);
        Assert.Equal("new", File.ReadAllText(path));
        File.Delete(path);
        Assert.ThrowsAny<IOException>(() => doc.Save());
        Assert.False(File.Exists(path));
        var pending = Document.Open(other);
        File.WriteAllText(other, "theirs");
        Assert.ThrowsAny<IOException>(() => pending.Save());
        Assert.ThrowsAny<IOException>(() => doc.Save(other));
        Assert.Equal(path, doc.Path);
        Assert.Equal("theirs", File.ReadAllText(other));
        doc.Save(other, force: true);
        Assert.Equal("new", File.ReadAllText(other));
    }

    [Fact]
    public void AWriteLockProtectsTheOldVersionUntilRetry()
    {
        string path = FileName("locked");
        File.WriteAllText(path, "old");
        var doc = Document.Open(path);
        doc.Replace(0, 3, "new", 0, 3);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            Assert.ThrowsAny<IOException>(() => doc.Save());
        Assert.Equal("old", File.ReadAllText(path));
        Assert.True(doc.Dirty);
        Assert.Single(dir.GetFiles());
        doc.Save();
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void BinaryInputAndBrokenEncodingCannotDamageTheTarget()
    {
        string path = FileName("source");
        foreach (byte[] bytes in new byte[][] { [0, 97], [0xff], [0xff, 0xfe, 0, 0, 1], [1, 2] })
        {
            File.WriteAllBytes(path, bytes);
            Assert.Throws<InvalidDataException>(() => Document.Open(path));
        }
        File.WriteAllText(path, "safe");
        var doc = Document.Open(path);
        doc.Replace(0, 0, "\ud800", 0, 1);
        Assert.Throws<EncoderFallbackException>(() => doc.Save());
        Assert.True(doc.Dirty);
        Assert.Equal("safe", File.ReadAllText(path));
        Assert.Single(dir.GetFiles());
    }
}
