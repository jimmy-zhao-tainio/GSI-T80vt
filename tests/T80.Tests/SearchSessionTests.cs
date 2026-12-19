using T80.Correlation;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class SearchSessionTests
{
    private static readonly ViContext Editor = new("", 1, null, 0, 0, 0, false, 1, "", false, false);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static Task<Reply> Eval(LispSession image, string form, CancellationToken token = default) =>
        image.Ask(new("eval", form, Directory: Path.GetTempPath(), Editor: Editor), token: token).WaitAsync(Timeout);

    [Fact]
    public async Task MultipleQueriesInOneFormReturnLispDataAndOnlyOneFinalReply()
    {
        using var image = new LispSession();
        var calls = new List<SearchCall>();
        var replies = new List<Reply>();
        image.Replied += replies.Add;
        image.Search = call =>
        {
            calls.Add(call);
            return call.Op switch
            {
                "start" => """{"ref":"S1"}""",
                "page" => """
                    {"families":[{"ref":"S1.4","member-count":16,"score":0.875}],"visited":7800000000,
                     "provisional":false,"error":null,"self":true,"skipped":[]}
                    """,
                "inspect" => """{"x":{"text":"#.(error \"unsafe\") Ω\n"}}""",
                _ => throw new IOException("Unexpected operation")
            };
        };
        var reply = await Eval(image, """
            (defparameter *ref*
              (corr-search "before v1" :against "after" :normalize '(literals)
                           :compare (lambda (ts sh cx ns) (declare (ignore cx ns)) (* ts sh)) :support 4
                           :gain -24 :minimum 0.6d0 :count 3))
            (let* ((page (corr-page *ref*))
                   (family (first (getf page :families)))
                   (detail (corr-inspect (getf family :ref))))
              (and (= 16 (getf family :member-count)) (= 7/8 (getf family :score))
                   (eql 7800000000 (getf page :visited)) (eq t (getf page :self))
                   (not (or (getf page :error) (getf page :missing) (getf page :skipped) (getf page :provisional)))
                   (equal (getf (getf detail :x) :text)
                          (concatenate 'string "#.(error \"unsafe\") Ω" (string #\Newline)))))
            """);
        Assert.Null(reply.Error);
        Assert.Equal("T", reply.Value);
        Assert.Same(reply, Assert.Single(replies));
        Assert.NotNull(reply.Editor);
        Assert.True(reply.Editor.Searched);
        Assert.Null(reply.Editor.SearchVisit);
        Assert.Null(reply.Editor.Point);
        Assert.Empty(reply.Editor.Changes);
        var recipe = Assert.IsType<Recipe>(calls[0].Recipe);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "before v1"), recipe.X);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "after"), recipe.Y);
        Assert.Equal(new Normalization(false, false, false, true), recipe.Normalize);
        Assert.Equal((true, -24d, 4), (recipe.Background, recipe.GainDb, recipe.Support));
        Assert.Equal(6561, recipe.Compare.Table!.Length);
        Assert.Equal(64, recipe.Compare.Table[((4 * 9 + 4) * 9 + 1) * 9 + 3]);
        Assert.Equal([new SearchCall("start", Count: 3, Minimum: .6, Recipe: recipe),
            new("page", "S1", Count: 0), new("inspect", "S1.4")], calls);
    }

    [Fact]
    public async Task SearchActionsUseTheSavedReferenceButVisitIsStagedOnlyOnSuccess()
    {
        using var image = new LispSession();
        var calls = new List<SearchCall>();
        image.Search = call => { calls.Add(call); return """{"ref":"S1"}"""; };
        var start = await Eval(image, """(defparameter *id* (corr-search ".")) *id*""");
        Assert.Null(start.Error);
        Assert.Equal("\"S1\"", start.Value);
        string folder = Path.GetFullPath(".", Path.GetTempPath());
        Assert.Equal(new("start", Recipe: new(folder, folder, new(), Weights.Structure, Background: true)), Assert.Single(calls));
        calls.Clear();
        var actions = await Eval(image, """
            (corr-status *id*) (corr-page *id* :offset 7 :count 1)
            (corr-members "F" :offset 1) (corr-dismiss "M") (corr-undo "M")
            (corr-cancel *id*) (corr-release *id*)
            """);
        Assert.Null(actions.Error);
        Assert.Equal([new SearchCall("status", "S1"), new("page", "S1", 7, 1), new("members", "F", 1),
            new("dismiss", "M"), new("undo", "M"), new("cancel", "S1"), new("release", "S1")], calls);
        calls.Clear();
        var failed = await Eval(image, """(corr-visit "M") (error "abort")""");
        Assert.Contains("abort", failed.Error);
        Assert.Null(failed.Editor);
        var visit = await Eval(image, """(corr-visit "M")""");
        Assert.Equal("M", visit.Editor?.SearchVisit);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task HostErrorsAndInterruptDuringQueryDrainBeforeTheNextEvaluation()
    {
        using var image = new LispSession();
        using var stop = new CancellationTokenSource();
        image.Search = _ => throw new IOException("Invalid occurrence");
        var error = await Eval(image, """(defparameter *n* 41) (corr-inspect "bad")""");
        Assert.Contains("Invalid occurrence", error.Error);
        image.Search = _ => { stop.Cancel(); return "{}"; };
        var interrupted = await Eval(image, """(corr-status "S1") (loop)""", stop.Token);
        Assert.Contains("interrupt", interrupted.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("42", (await Eval(image, "(incf *n*)")).Value);
        Assert.Equal(0, image.Generation);
    }

    [Fact]
    public async Task IntermediateCallbacksDoNotResetScopeGeometry()
    {
        using var image = new LispSession { Search = _ => "{}" };
        var first = await Eval(image, """
            (live (lambda () (corr-status "S1") (scope (point 5))))
            """);
        Assert.Null(first.Error);
        var again = await image.Ask(new("event", Handle: first.Handle, Editor: Editor)).WaitAsync(Timeout);
        Assert.Null(again.Error);
        Assert.Same(first.View!.Layers![0].Commands, again.View!.Layers![0].Commands);
    }
}
