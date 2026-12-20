using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NetworkSessionTests
{
    private static async Task<Reply> Ask(LispSession image, Request request)
    {
        var reply = await image.Ask(request).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(reply.Error);
        Assert.Equal("network", reply.View!.Kind);
        Assert.NotNull(reply.View.Network);
        return reply;
    }

    [Fact]
    public async Task LiveUpdatesResolveLinksByIdAfterInsertingRows()
    {
        using var image = new LispSession();
        var first = await Ask(image, new("eval", """
            (let ((nodes '((:id 7 :label "Receiver" :weight 3/2 :group "West")
                           (:id "East")))
                  (links '((7 "East" 1/2))))
              (live (lambda () (network nodes links :name "sites"))
                    (lambda (key x y part)
                      (declare (ignore x y part))
                      (when (eq key :a)
                        (push '(:id "Depot") nodes)
                        (push '("East" "Depot") links)))))
            """));
        Assert.Equal("sites", first.View!.Name);
        var graph = first.View.Network!;
        Assert.Equal("force", graph.Layout);
        Assert.Null(graph.Curved);
        var straight = await Ask(image, new("eval", "(network nil nil :curved nil)"));
        Assert.False(straight.View!.Network!.Curved);
        Assert.Equal(new NetworkNode("7", "Receiver", "West", 1.5f), graph.Nodes[0]);
        Assert.Equal(new NetworkNode("East", "East", "", 1), graph.Nodes[1]);
        Assert.Equal(new NetworkLink(0, 1, .5f), Assert.Single(graph.Links));
        var next = await Ask(image, new("event", Handle: first.Handle, Key: "A"));
        Assert.Equal(first.Handle, next.Handle);
        var after = next.View!.Network!;
        Assert.Equal("Depot", after.Nodes[0].Id);
        Assert.Equal(graph.Nodes, after.Nodes[1..]);
        Assert.Equal(new[] { new NetworkLink(2, 0, 1), new NetworkLink(1, 2, .5f) }, after.Links);
        foreach (var style in new[] { "force", "fan", "bundle", "hops" })
        {
            var sample = await Ask(image, new("eval", $"(network '((:id 1)) nil :layout :{style} :curved t)"));
            Assert.Equal(style, sample.View!.Network!.Layout);
            Assert.True(sample.View.Network.Curved);
        }
    }

    [Fact]
    public async Task InvalidDataAndOversizeFramesFailWithoutLosingTheImage()
    {
        using var image = new LispSession();
        foreach (var source in new[]
        {
            "(network nil nil :layout :unknown)",
            "(network nil nil :layout \"fan\")",
            "(let ((node (list :id 1))) (setf (cddr node) node) (network (list node) nil))",
            "(network '((:id 1) (:id \"1\")) nil)",
            "(network '((:id 1 :id 2)) nil)",
            "(network '((:group \"A\")) nil)",
            "(network '((:id \"A\" :weight 0)) nil)",
            "(network '((:id 1)) '((1 2)))",
            "(network '((:id 1)) '((1 1)))",
            "(network '((:id 1) (:id 2)) '((1 2 -1)))",
            "(network '((:id 1) (:id 2)) '((1 2 3 4)))",
            "(network '((:id 1) . 2) nil)",
            "(network (loop for i below 4097 collect (list :id i)) nil)",
            "(network '((:id 1) (:id 2)) (make-list 32769 :initial-element '(1 2)))",
            "(let ((g (network (loop for i below 2049 collect (list :id i)) nil))) (row g g))"
        })
            Assert.NotNull((await image.Ask(new("eval", source)).WaitAsync(TimeSpan.FromSeconds(45))).Error);
        var empty = await Ask(image, new("eval", "(network nil nil)"));
        Assert.Equal("network", empty.View!.Name);
        Assert.Empty(empty.View.Network!.Nodes);
        Assert.Empty(empty.View.Network.Links);
    }
}
