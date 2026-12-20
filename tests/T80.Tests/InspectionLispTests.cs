using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class InspectionLispTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static InspectionPlan Plan(Reply reply)
    {
        Assert.Null(reply.Error);
        Assert.Equal("inspection", reply.View?.Kind);
        return Assert.IsType<InspectionPlan>(reply.View!.Inspection);
    }

    [Fact]
    public async Task ReplayingACaptureNeedsOnlyItsIdAndTheRequestedView()
    {
        using var image = new LispSession();
        var plan = Plan(await Ask(image, """
            (inspect-data (capture "a07e") :group "Project" :sum "Bytes" :column "Path"
                          :sort "Bytes" :descending nil :filter "build" :view :treemap
                          :row 7 :inside 4 :detail t)
            """));
        Assert.Equal(new InspectionPlan("a07e", null, "Project", "Bytes", "Path", "Bytes",
            false, "build", true, 7, 4, true), plan);
        Assert.Equal(new InspectionPlan("b"), Plan(await Ask(image, "(inspect-data (capture \"b\"))")));
    }

    [Fact]
    public async Task PortableTablesKeepTypedCellsAndReturnFreshLispListsForAnalysis()
    {
        using var image = new LispSession();
        const string literal = """
            (defparameter *sales*
              (data-table '("Area" "Sales" "Active" "Note")
                '(("A" 10 :true nil)
                  ("B" 2.5d0 :false "")
                  ("A" (:number "9007199254740993.125") nil (:utf8 "w6UK"))
                  ("#.(error 42)" -3 nil "x"))))
            (inspect-data *sales* :group "Area" :sum "Sales" :sort "@sum")
            """;
        var plan = Plan(await Ask(image, literal));
        Assert.Equal("", plan.Capture);
        Assert.Equal("@sum", plan.Sort);
        var data = Assert.IsType<InspectionData>(plan.Data);
        Assert.Equal(["Area", "Sales", "Active", "Note"], data.Columns);
        Assert.Equal(4, data.Rows.Length);
        Assert.Equal<string?[]>(["sA", "n10", "btrue", null], data.Rows[0]);
        Assert.Equal<string?[]>(["sB", "n2.5", "bfalse", "s"], data.Rows[1]);
        Assert.Equal<string?[]>(["sA", "n9007199254740993.125", null, "s\u00e5\n"], data.Rows[2]);
        Assert.Equal<string?[]>(["s#.(error 42)", "n-3", null, "sx"], data.Rows[3]);

        var sum = await Ask(image, """
            (let ((values (data-column *sales* "sales")))
              (setf (car values) 0)
              (if (= (reduce #'+ (data-column *sales* "Sales"))
                     (+ 9007199254741002 5/8)) 1 0))
            """);
        Assert.Null(sum.Error);
        Assert.Equal("1", sum.Value);
        var copy = Plan(await Ask(image,
            "(inspect-data (data-table (data-fields *sales*) (reverse (data-rows *sales*))))"));
        Assert.Equal(data.Columns, copy.Data!.Columns);
        for (int i = 0; i < data.Rows.Length; i++)
            Assert.Equal(data.Rows[i], copy.Data.Rows[^(i + 1)]);
    }

    [Fact]
    public async Task InvalidInputFailsBeforeRenderingAndKeepsTheImageAlive()
    {
        using var image = new LispSession();
        foreach (var form in new[]
        {
            "(data-table nil nil)",
            "(data-table '(\"\") nil)",
            "(data-table '(\"A\" \"a\") nil)",
            "(data-table '(\"n\") '((1 2)))",
            "(data-table '(\"a\" \"b\") '((1)))",
            "(data-table '(\"n\") '(((:number \"no\"))))",
            "(data-table '(\"n\") '(((:number \"1e-32\"))))",
            "(data-table '(\"n\") '(((:utf8 \"/w==\"))))",
            "(data-table '(\"n\") '((:unexpected)))",
            "(data-table '(\"n\") '((1/3)))",
            "(data-table '(\"n\") '((1 . 2)))",
            "(data-table (make-list 129 :initial-element \"n\") nil)",
            "(inspect-data (capture \"test\") :row 0)",
            "(inspect-data (capture \"test\") :view :unknown)"
        })
            Assert.NotNull((await Ask(image, form)).Error);
        Assert.Empty(Plan(await Ask(image, "(inspect-data (data-table '(\"n\") nil))")).Data!.Rows);
        Assert.Equal(0, image.Generation);
    }
}
