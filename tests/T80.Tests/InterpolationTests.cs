using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class InterpolationTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static async Task Check(LispSession image, string condition)
    {
        var reply = await Ask(image, $"(if {condition} 1 0)");
        Assert.Null(reply.Error);
        Assert.Equal("1", reply.Value);
    }

    [Fact]
    public async Task LinearAndCubicSamplingUseTheRequestedGridAndRespectTheKnots()
    {
        using var image = new LispSession();
        await Check(image, """
            (let ((grid (linspace 1 -1 5)))
              (and (equalp grid #(1 1/2 0 -1/2 -1))
                   (every (lambda (x) (typep x 'double-float)) grid)
                   (equalp (linspace 1/2 1/2 2) #(1/2 1/2))
                   (= (aref (linspace most-negative-double-float most-positive-double-float 3) 1) 0)
                   (= (interpolate (list most-negative-double-float most-positive-double-float)
                                   #(-1 1) 0) 0)
                   (equalp (interpolate '(-1 0 1) #(1 0 1) grid) #(1 1/2 0 1/2 1))
                   (= (interpolate '(1 3) '(4 5) 1.25d0 :method :pchip) 4.125d0)
                   (zerop (length (interpolate '(0 2) '(1 3) nil)))))
            """);

        // Secants 1 and 1/2 give derivatives 7/6, 9/13 and 1/6.
        await Check(image, """
            (let* ((knots '(0 1 3)) (values #(0 1 2))
                   (samples (interpolate knots values '(2 0 1/2 1 3) :method :pchip)))
              (and (vectorp samples)
                   (equalp (interpolate knots values knots :method :pchip) values)
                   (< (abs (- (aref samples 0) 509/312)) 1d-14)
                   (< (abs (- (aref samples 2) 349/624)) 1d-14)
                   (= (interpolate '(0 1 2) '(0 1 -9) 1/2 :method :pchip) 7/8)))
            """);

        await Check(image, """
            (let* ((xs #(0 1 2 3 4 5)) (ys #(0 10 10 -1 -3 1))
                   (samples (interpolate xs ys (linspace 0 5 501) :method :pchip)))
              (loop for i below 5 always
                (loop for k from (* 100 i) below (* 100 (1+ i))
                      for a = (aref ys i) for b = (aref ys (1+ i))
                      for u = (aref samples k) for v = (aref samples (1+ k))
                      always (if (<= a b) (<= a u v b) (>= a u v b)))))
            """);

        var plot = await Ask(image, """
            (let ((x (linspace 0 3 61)))
              (graph (interpolate '(0 1 3) '(0 1 2) x :method :pchip) :x x))
            """);
        Assert.Null(plot.Error);
        Assert.NotNull(plot.View);
    }

    [Fact]
    public async Task RejectsMalformedKnotsAndExtrapolationWithoutLosingTheLispImage()
    {
        using var image = new LispSession();
        foreach (var form in new[]
        {
            "(linspace 0 1 1)",
            "(linspace 0 1 1048577)",
            "(linspace 0 1 2.5d0)",
            "(interpolate '(1) '(3) 1)",
            "(interpolate '(0 1) '(0 1 2) 0)",
            "(interpolate '(0 1 1) '(1 2 3) 0)",
            "(interpolate '(1 0) '(1 2) 0)",
            "(interpolate '(1 2) '(1 nil) 1)",
            "(interpolate '(1 2) '(1 2) '(1/2 1))",
            "(interpolate '(1 2) '(1 2) 3 :method :pchip)",
            "(interpolate '(1 2) '(1 2) 2 :method :spline)"
        })
            Assert.NotNull((await Ask(image, form)).Error);
        await Check(image, "(= (interpolate '(0 1) '(4 8) 1/4) 5)");
        Assert.Equal(0, image.Generation);
    }
}
