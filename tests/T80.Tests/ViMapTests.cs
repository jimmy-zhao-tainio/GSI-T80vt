using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ViMapTests
{
    [Fact]
    public void ColdMapKeepsCaseQuotesAndStrictPrefixes()
    {
        var map = new ViMap();
        Assert.Equal("command-history", map.Key("q:"));
        Assert.Equal("search-history", map.Key("q/"));
        Assert.Equal("repeat-ex", map.Key("@:"));
        Assert.Equal("history", map.Command("history"));
        Assert.Equal("select-match", map.Key("gn"));
        Assert.Equal("select-match-back", map.Key("gN"));
        Assert.Equal("word", map.Key("w"));
        Assert.Equal("WORD", map.Key("W"));
        Assert.Equal("write", map.Command("w"));
        Assert.Equal("write-quit", map.Command("wq"));
        Assert.Equal("register", map.Key("\""));
        Assert.Equal("right", map.Key(";"));
        Assert.Equal("top", map.Key("gg"));
        Assert.Equal("screen-down", map.Key("gj"));
        Assert.Equal("screen-up", map.Key("gk"));
        Assert.True(map.Prefix(" "));
        Assert.Equal("eval-form", map.Key(" e"));
        Assert.False(map.Prefix("<C-x>"));
        Assert.Equal("bottom", map.Key("G"));
        Assert.True(map.Prefix("g"));
        Assert.False(map.Prefix("gg"));
        Assert.True(map.Prefix("<C-w>"));
        Assert.Equal("cycle", map.Key("<C-w><C-w>"));
        Assert.Equal("reverse-cycle", map.Key("<C-w>W"));
        Assert.Equal("search-word-back", map.Key("#"));
        Assert.Equal("force-quit", map.Key("ZQ"));
        Assert.Null(map.Command(":wq!"));
        Assert.Null(map.Key("unbound"));
    }

    [Fact]
    public async Task LispAndColdMapShareDeclarationsAndTransformsRetainState()
    {
        using var session = new LispSession();
        var map = new ViMap();
        session.Replied += map.Apply;
        session.Resetting += map.Reset;
        async Task<Reply> Ask(Request request, bool expectError = false)
        {
            var reply = await session.Ask(request).WaitAsync(TimeSpan.FromSeconds(45));
            if (expectError) Assert.NotNull(reply.Error);
            else Assert.Null(reply.Error);
            return reply;
        }

        // Re-evaluate the distributed reference with the real Common Lisp reader
        // and compare every declaration with the editor's independent cold map.
        var cold = new ViMap();
        var file = Path.Combine(AppContext.BaseDirectory, "lisp", "vi.lisp");
        var source = await File.ReadAllTextAsync(file);
        var replay = await Ask(new("eval", source));
        var declarations = Assert.IsType<ViBinding[]>(replay.Vi);
        Assert.Equal(source.Split('\n').Count(s => s.StartsWith("(vi-", StringComparison.Ordinal)), declarations.Length);
        foreach (var b in declarations)
            Assert.Equal(b.Action, b.Command ? cold.Command(b.Key) : cold.Key(b.Key));

        var mapped = await Ask(new("eval", """
            (vi-bind "J" "down")
            (vi-bind "gx" (let ((n 0))
                            (lambda (s) (format nil "~d. ~a" (incf n) s))))
            (vi-command "slug" (lambda (s)
                                 (substitute #\- #\Space
                                             (string-downcase (string-trim " " s)))))
            (vi-bind "J")
            """));
        Assert.Equal("\"down\"", mapped.Value);
        Assert.Equal("down", map.Key("J"));
        Assert.Equal("join-lines", cold.Key("J"));
        var number = map.Key("gx")!;
        var slug = map.Command("slug")!;
        Assert.StartsWith("lisp:", number);
        Assert.StartsWith("lisp:", slug);
        Assert.NotEqual(number, slug);
        const string input = "#.(error \"never read this\")\r\nαβ";
        var first = await Ask(ViMap.Transform(number, input));
        Assert.Equal("1. " + input, first.Replacement);
        Assert.Null(first.Vi);
        Assert.Equal("2. more", (await Ask(ViMap.Transform(number, "more"))).Replacement);
        Assert.Equal("first-line", (await Ask(ViMap.Transform(slug, " First Line "))).Replacement);

        await Ask(new("eval", """(vi-command "slug" #'string-upcase)"""));
        Assert.NotEqual(slug, map.Command("slug"));
        await Ask(ViMap.Transform(slug, "stale"), expectError: true);
        Assert.Equal("A B", (await Ask(ViMap.Transform(map.Command("slug")!, "a b"))).Replacement);

        // A later failure does not roll back earlier definitions in this image.
        await Ask(new("eval", """
            (vi-command "slug" nil)
            (vi-bind "gx" nil)
            (vi-bind "gg" nil)
            (vi-bind "gn" nil)
            (vi-bind "gN" nil)
            (vi-bind "gj" nil)
            (vi-bind "gk" nil)
            (vi-bind "J" "misspelled-action")
            """), expectError: true);
        Assert.Null(map.Command("slug"));
        Assert.Null(map.Key("gg"));
        Assert.False(map.Prefix("g"));
        Assert.Equal("down", map.Key("J"));
        await Ask(ViMap.Transform(number, "removed"), expectError: true);

        await Ask(new("eval", """(vi-bind "K" (lambda (s) (length s)))"""));
        var bad = await Ask(ViMap.Transform(map.Key("K")!, "text"), expectError: true);
        Assert.Contains("string", bad.Error);
        session.Reset();
        Assert.True(map.Prefix("g"));
        Assert.Equal("top", map.Key("gg"));
        Assert.Equal("join-lines", map.Key("J"));
        Assert.Null(map.Key("K"));
    }
}
