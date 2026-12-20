using Xunit;

namespace T80.Tests;

public sealed class MarkdownCellTests
{
    [Theory]
    [InlineData("```lisp\n(foo)\n```", "(foo)")]
    [InlineData("~~~CL\r\n(foo)\r\n(bar)\r\n~~~~", "(foo)\n(bar)")]
    [InlineData("~~~cl\n; \u2028(x)\n~~~", "; \u2028(x)")]
    [InlineData("````Common-Lisp example\n```\n````", "```")]
    [InlineData("~~~lisp\n~~~", "")]
    [InlineData("```Lisp\n\n(foo)  \n\n```", "\n(foo)  \n")]
    public void FencesIncludeBothDelimitersAndExcludeAdjacentText(string block, string code)
    {
        const string prefix = "Body.\n\n";
        string text = prefix + block + "  \n\nNext.";
        var expected = new MdFence(prefix.Length, prefix.Length + block.Length, code);
        Assert.Null(MarkdownPage.FenceAt(text, expected.Start - 1));
        for (int i = expected.Start; i < expected.End; i++)
            Assert.Equal(expected, MarkdownPage.FenceAt(text, i));
        Assert.Null(MarkdownPage.FenceAt(text, expected.End));
        var page = new MarkdownPage(text, 64, _ => 1);
        Assert.Equal(expected, Assert.Single(page.Slots).Fence);
    }

    [Fact]
    public void IndentedFencesUseTheParsedBody()
    {
        const string text = "  ```lisp\n   (one)\n  (two)\n ```";
        var fence = new MdFence(2, text.Length, " (one)\n(two)");
        Assert.Equal(fence, MarkdownPage.FenceAt(text, text.IndexOf("(two)", StringComparison.Ordinal)));
        Assert.Equal(fence, Assert.Single(new MarkdownPage(text, 20, _ => 3).Slots).Fence);
        Assert.Null(MarkdownPage.FenceAt(text, -1));
        Assert.Null(MarkdownPage.FenceAt(text, text.Length));
    }

    [Theory]
    [InlineData("```Lisp\n(x)\n")]
    [InlineData("````Lisp\n(x)\n```")]
    [InlineData("```lisp\n(x)\n~~~")]
    [InlineData("```lisp\n(x)\n```suffix")]
    [InlineData("```lispish\n(x)\n```")]
    [InlineData("~~~~text\n```lisp\n(x)\n```\n~~~~")]
    [InlineData("    ```lisp\n    (x)\n    ```")]
    [InlineData("- ```lisp\n  (x)\n  ```")]
    [InlineData("> ```lisp\n> (x)\n> ```")]
    [InlineData("(x) in ordinary prose")]
    public void OnlyClosedTopLevelLispFencesAreEligible(string text)
    {
        Assert.Null(MarkdownPage.FenceAt(text, text.IndexOf('x')));
        var page = new MarkdownPage(text, 60, _ => throw new InvalidOperationException("Unexpected cell"));
        Assert.Empty(page.Slots);
    }

    [Fact]
    public void SlotsAreOptionalAndUseAbsoluteSourceAnchors()
    {
        const string block = "```lisp\n(+ 2 3)\n```";
        const string text = block + "\n\n" + block;
        var plain = new MarkdownPage(text, 80);
        Assert.Empty(plain.Slots);
        var page = new MarkdownPage(text, 80, fence => fence.Start == 0 ? 0 : 6);
        Assert.Equal(plain.Count / 2 + 1, Assert.Single(page.Slots).Row);
        var slot = page.Slots[0];
        Assert.Equal(new MdFence(block.Length + 2, text.Length, "(+ 2 3)"), slot.Fence);
        Assert.Equal(6, slot.Height);
        Assert.Equal(slot.Row + slot.Height, page.Count);
        for (int i = slot.Fence.Start; i < slot.Fence.End; i++)
            Assert.Equal(slot.Row, page.RowAt(i));
        for (int i = slot.Row; i < page.Count; i++)
        {
            Assert.Empty(page[i].Cells);
            Assert.Equal(slot.Fence.Start, page.Position(i, 2));
            Assert.Equal(slot.Fence.Start, page[i].Source);
        }
        Assert.Null(MarkdownPage.TryCreate(text, 80, _ => int.MaxValue));
    }

    [Fact]
    public void OneStopPerSlotWithoutSyntheticClipboardRows()
    {
        const string block = "~~~cl\n(abc)\n~~~";
        const string text = "A\n\n" + block + "\n\n" + block + "\n\nB";
        var page = new MarkdownPage(text, 80, _ => 7);
        var a = page.Locate(0);
        var b = page.Locate(text.Length - 1);
        var one = page.Move(a, "right", 1);
        var two = page.Move(b, "left", 1);
        Assert.Equal(page.Slots[0].Fence.Start, page.Source(one));
        Assert.Equal(page.Slots[1].Fence.Start, page.Source(two));
        Assert.Equal(two, page.Move(one, "right", 1));
        Assert.Equal(two, page.Nearest(one.Row + 1, 0));
        Assert.Equal(one, page.Nearest(two.Row - 1, 0, -1));
        Assert.Null(page.Word(page.Source(one), false, false, 1));
        Assert.Equal("A\n\nB", page.Copy(new(page.Source(a), page.Source(b), false)).Text);
        Assert.Equal("A", page.Copy(new(page.Source(one), page.Source(a), false)).Text);
        Assert.Equal("B", page.Copy(new(page.Source(one), page.Source(b), false)).Text);
        Assert.Empty(page.Copy(new(page.Source(one), page.Source(two), true)).Text);
    }
}
