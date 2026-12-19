using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class ScopeSessionTests
{
    [Fact]
    public void WireSendsOnlySettingsForRepeatedPathsAndForgetsThemAtAnInstrumentBoundary()
    {
        var sender = new ScopeWire();
        var receiver = new ScopeWire();
        static Reply Frame(int handle, float level, float x) => new(Handle: handle,
            View: new("stack", Children: [new("text", ["data"]), new("scope", Width: 12, Height: 6,
                Layers: [new([1, 0, 0, 10, 5, 1], Intensity: level), new([2, x, 3, 1])])]));
        static ScopeLayer[] Layers(Reply reply) => reply.View!.Children![1].Layers!;

        var first = receiver.Decode(sender.Encode(Frame(1, .5f, 4)));
        var wire = sender.Encode(Frame(1, 1, 5));
        Assert.True(Layers(wire)[0].Reuse);
        Assert.Empty(Layers(wire)[0].Commands);
        Assert.False(Layers(wire)[1].Reuse);
        Assert.Throws<InvalidDataException>(() => new ScopeWire().Decode(wire));
        var second = receiver.Decode(wire);
        Assert.Same(Layers(first)[0].Commands, Layers(second)[0].Commands);
        Assert.Equal(1, Layers(second)[0].Intensity);
        Assert.Equal(.5f, Layers(first)[0].Intensity);
        Assert.Equal(5, Layers(second)[1].Commands[1]);
        foreach (var next in new[] { Frame(2, 1, 5), Frame(1, 1, 5) })
            Assert.All(Layers(sender.Encode(next)), layer => Assert.False(layer.Reuse));
        sender.Encode(new Reply(Error: "Interrupted"));
        Assert.All(Layers(sender.Encode(Frame(1, 1, 5))), layer => Assert.False(layer.Reuse));
    }

    private static async Task<Reply> Ask(LispSession session, Request request)
    {
        var reply = await session.Ask(request).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(reply.Error);
        return reply;
    }

    [Fact]
    public async Task NumbersPathsAndCurvesReachTheWireWithoutPixelRounding()
    {
        using var session = new LispSession();
        var reply = await Ask(session, new("eval", """
            (defun lead (p) (segment p #C(1d0 2.25d0) 102))
            (scope :width 200 :height 97 :name "beam"
              (scope-line 1/4 -1/2 4.75d0 3/2 127.5)
              (layer :intensity 1/4 :width 3/2 :transform '(1 1/2 -1/4 1 4/5 5)
                     :pivot #C(-3/4 5/2) :spin -1/2
                (lead #C(1/2 1/4))
                (arc '(12 13) 4/3 1/2 (- pi) 51)
                (cubic 0 #(1 2) '(3 4) (complex 5d0 6.5d0))
                (trajectory '(#C(3.0d0 2d0) #C(7 5) (2 3)))
                (point-cloud #(#(1/4 1/8) #C(1 5)) 0))
              (scope-dot 11/3 3/4))
            """));
        var panel = reply.View!;
        Assert.Equal(("scope", 200, 97, "beam"), (panel.Kind, panel.Width, panel.Height, panel.Name));
        Assert.Null(panel.Pixels);
        Assert.Equal(3, panel.Layers!.Length);
        Assert.Equal([1f, 0.25f, -0.5f, 4.75f, 1.5f, 0.5f], panel.Layers[0].Commands);
        var middle = panel.Layers[1];
        Assert.Equal((0.25f, 1.5f, -0.75f, 2.5f, -0.5f),
            (middle.Intensity, middle.Width, middle.PivotX, middle.PivotY, middle.Spin));
        Assert.Equal([1f, 0.5f, -0.25f, 1, 0.8f, 5], Assert.IsType<float[]>(middle.Transform));
        Assert.Equal(new float[]
        {
            1, 0.5f, 0.25f, 1, 2.25f, 0.4f,
            3, 12, 13, 4f / 3, 0.5f, -MathF.PI, 0.2f,
            4, 0, 0, 1, 2, 3, 4, 5, 6.5f, 1,
            1, 3, 2, 7, 5, 1, 1, 7, 5, 2, 3, 1,
            2, 0.25f, 0.125f, 0, 2, 1, 5, 0
        }, middle.Commands);
        Assert.Equal([2f, 11f / 3, 0.75f, 1], panel.Layers[2].Commands);
    }

    [Fact]
    public async Task LiveLayerChangesReuseGeometryAndLeaveTheSnapshotAlone()
    {
        using var session = new LispSession();
        var first = await Ask(session, new("eval", """
            (let* ((position (vector 1 0 0 1 0 0))
                   (vertices (vector #C(1 1) #C(2 3)))
                   (trace (geometry (polyline vertices)))
                   (moving (live
                     (lambda ()
                       (scope
                         (layer :geometry trace :transform position
                                :intensity (/ (aref position 4) 4) :spin (aref position 5))
                         (layer :geometry trace :width 2)))
                     (lambda (key x y part)
                       (when (and (eq key :click) (equal part "scope"))
                         (setf (aref vertices 0) 7
                               (aref position 4) x (aref position 5) y))))))
              (row (snapshot moving) moving))
            """));
        Assert.True(first.Handle > 0);
        var changed = await Ask(session, new("event", Handle: first.Handle, Key: "CLICK", Part: "scope", X: 2, Y: 7));
        foreach (var panel in changed.View!.Children!)
        {
            Assert.Equal((640, 360, "scope"), (panel.Width, panel.Height, panel.Name));
            Assert.All(panel.Layers!, l => Assert.Equal([1f, 1, 1, 2, 3, 1], l.Commands));
            Assert.Equal((1f, 2f, 0f), (panel.Layers![1].Intensity, panel.Layers[1].Width, panel.Layers[1].Spin));
            Assert.Null(panel.Layers[1].Transform);
        }
        var frozen = changed.View.Children[0].Layers![0];
        var moving = changed.View.Children[1].Layers![0];
        Assert.Same(first.View!.Children![1].Layers![0].Commands, moving.Commands);
        Assert.Equal([1f, 0, 0, 1, 0, 0], Assert.IsType<float[]>(frozen.Transform));
        Assert.Equal((0f, 0f), (frozen.Intensity, frozen.Spin));
        Assert.Equal([1f, 0, 0, 1, 2, 7], Assert.IsType<float[]>(moving.Transform));
        Assert.Equal((0.5f, 7f), (moving.Intensity, moving.Spin));
        var description = await Ask(session, new("eval", "(inspect-panel *)"));
        Assert.Contains("\"scope\" \"scope\" 640 360", description.Value);
    }

    [Fact]
    public async Task DeflectorsStaySeparateFromRetainedSkyGeometry()
    {
        using var session = new LispSession();
        var reply = await Ask(session, new("eval", """
            (scope (layer :deflect '((#C(3 5) 16 1/2 (4 5)) ((6 7) -2))
                     (point 1))
                   (point 2))
            """));
        var layers = reply.View!.Layers!;
        Assert.Equal([new Deflector(3, 5, 16, .5f, 4, 5), new Deflector(6, 7, -2, 0, 0, 0)],
            layers[0].Deflect!);
        Assert.Null(layers[1].Deflect);
        Assert.Equal([2f, 1, 0, 1], layers[0].Commands);
    }

    [Fact]
    public async Task GridsUseLocalScopeDimensionsAndResetTheDynamicPen()
    {
        using var session = new LispSession();
        var reply = await Ask(session, new("eval", """
            (scope :width 30 :height 20
              (layer (grid :polar :rings 1 :spokes 1))
              (layer (grid :cartesian :step 16))
              (crosshair #C(3 5) 1/2))
            """));
        var layers = reply.View!.Layers!;
        Assert.Equal(new float[] { 3, 15, 10, 10, 0, MathF.Tau, 1, 1, 15, 10, 25, 10, 1 }, layers[0].Commands);
        Assert.Equal(new float[]
        {
            1, 0, 0, 0, 20, 1, 1, 16, 0, 16, 20, 1,
            1, 0, 0, 30, 0, 1, 1, 0, 16, 30, 16, 1
        }, layers[1].Commands);
        Assert.Equal([1f, 2.5f, 5, 3.5f, 5, 1, 1, 3, 4.5f, 3, 5.5f, 1], layers[2].Commands);
        Assert.NotNull((await session.Ask(new("eval", "(scope-dot 1 2)"))).Error);
    }

    [Fact]
    public async Task RejectsInvalidGeometryAndCountsEveryInstanceAcrossThePanelTree()
    {
        using var session = new LispSession();
        foreach (string source in new[]
        {
            "(scope (layer :deflect '((1 1 1))))",
            "(scope (layer :deflect (make-list 9 :initial-element '(1 1))))",
            "(scope (point 1) (layer :deflect '((1 1))))",
            "(scope :height 4097)", "(scope :width 1/2)", "(scope :name 42)",
            "(scope (layer :intensity -1))", "(scope (layer :width 129))",
            "(scope (layer :spin 1001))", "(scope (layer :transform #(1 2)))",
            "(scope (layer :transform '(1 0 0 1 10000001 0)))",
            "(scope (point #C(1 10000001)))", "(scope (point #C(0 1) 256))",
            "(scope (arc 0 1 0 7))", "(scope (circle 0 -2))",
            "(scope (layer :geometry (geometry (point 0)) (point 1)))",
            "(scope (grid :cartesian :step 0))", "(scope (layer (layer (point 3))))",
            "(scope (trajectory '(1 . 2)))", "(scope (point-cloud (make-array 131074)))",
            "(scope (dotimes (i 65) (layer (point 1))))",
            "(let ((s (scope (dotimes (i 33) (layer (point 1)))))) (row s s))",
            // 2,049 x 32 x 2 commands. Each individual scope is legal.
            "(let* ((g (geometry (point-cloud (make-array 2049 :initial-element 1)))) " +
                "(s (scope (dotimes (i 32) (layer :geometry g))))) (row s s))",
            // Below the command count limit, above the float limit.
            "(let ((g (geometry (dotimes (i 1639) (cubic 0 1 2 3))))) " +
                "(scope (dotimes (i 64) (layer :geometry g))))",
            "(stack (plot 2048 2048) (scope (point 0)))"
        })
        {
            var reply = await session.Ask(new("eval", source)).WaitAsync(TimeSpan.FromSeconds(45));
            Assert.True(!string.IsNullOrEmpty(reply.Error), source);
            Assert.Null(reply.View);
        }
        var valid = await Ask(session, new("eval", "(scope (dotimes (i 64) (layer (point i))))"));
        Assert.Equal(64, valid.View!.Layers!.Length);
    }
}
