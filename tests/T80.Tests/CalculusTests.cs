using System.Globalization;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class CalculusTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static async Task<double> Number(LispSession image, string form)
    {
        var reply = await Ask(image, form);
        Assert.Null(reply.Error);
        return double.Parse(reply.Value.Replace('d', 'e'), CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task IntegrationHonorsDirectionToleranceAndEvaluationBounds()
    {
        using var image = new LispSession();
        Assert.InRange(Math.Abs(await Number(image, "(integrate #'sin 0 pi)") - 2), 0, 1e-9);
        Assert.InRange(Math.Abs(await Number(image,
            "(integrate #'exp 1 0 :tolerance 1d-12)") - (1 - Math.E)), 0, 1e-12);
        Assert.Equal(0, await Number(image, "(integrate #'error 2 2)"));
        Assert.Equal(.5, await Number(image, "(integrate (lambda (x) (values x 42)) 0 1)"), 12);
        Assert.Equal(1, await Number(image, """
            (let ((rate 2))
              (aref (aref (rk4 (lambda (x y) (declare (ignore y))
                                 (values (vector (* rate x)) 42))
                               #(0) 0 1 4) 4) 0))
            """), 12);
        Assert.Equal(5, await Number(image, """
            (let ((calls 0))
              (integrate (lambda (x) (incf calls) (* x x x)) 0 1 :max-depth 0)
              calls)
            """));
        var failed = await Ask(image, "(integrate (lambda (x) (expt x 4)) 0 1 :max-depth 0)");
        Assert.Contains("did not converge", failed.Error);
        foreach (var form in new[]
        {
            "(integrate #'sin 0 1 :tolerance 0)",
            "(integrate #'sin 0 1 :max-depth -1)",
            "(integrate #'sin 0 1 :max-depth 31)",
            "(integrate #'list 0 1)",
            "(integrate #'sin 0 (* 2d0 most-positive-double-float))"
        })
            Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task RungeKuttaTracksScalarAndCoupledTrajectoriesAndFeedsGraph()
    {
        using var image = new LispSession();
        double growth = await Number(image, """
            (aref (rk4 (lambda (x y) (declare (ignore x)) y) 1 0 1 64) 64)
            """);
        Assert.InRange(Math.Abs(Math.E - growth), 0, 2e-9);
        double reverse = await Number(image, """
            (multiple-value-bind (ys xs)
                (rk4 (lambda (x y) (declare (ignore y)) (* 2 x)) 9 3 -1 16)
              (assert (and (vectorp xs) (vectorp ys) (= (length xs) (length ys) 17)
                           (= (aref xs 0) 3) (= (aref xs 16) -1)))
              (loop for y across ys for x across xs maximize (abs (- y (* x x)))))
            """);
        Assert.InRange(reverse, 0, 1e-12);

        // A callback that recycles its input must not overwrite earlier samples.
        double oscillator = await Number(image, """
            (let ((initial (vector 1 0)))
              (multiple-value-bind (states xs)
                  (rk4 (lambda (x v)
                         (declare (ignore x))
                         (let ((p (aref v 0)))
                           (setf (aref v 0) (aref v 1) (aref v 1) (- p))
                           v))
                       initial 0 (* 2 pi) 256)
                (assert (and (= (aref initial 0) 1) (= (aref initial 1) 0)))
                (loop for v across states for x across xs
                      maximize (max (abs (- (aref v 0) (cos x)))
                                    (abs (+ (aref v 1) (sin x)))))))
            """);
        Assert.InRange(oscillator, 0, 2.1e-8);
        var plot = await Ask(image, """
            (multiple-value-bind (ys xs)
                (rk4 (lambda (x y) (declare (ignore x)) (- y)) 1 0 4 128)
              (graph ys :x xs))
            """);
        Assert.Null(plot.Error);
        Assert.Equal("scope", plot.View?.Children?[0].Kind);
    }

    [Fact]
    public async Task InvalidStepCountsAndStateShapesFailBeforePublishingSamples()
    {
        using var image = new LispSession();
        foreach (var form in new[]
        {
            "(rk4 #'list 1 0 2 0)",
            "(rk4 #'list 1 0 2 1/2)",
            "(rk4 #'list 1 0 2 524288)",
            "(rk4 #'list #() 0 2 2)",
            "(rk4 (lambda (x y) (declare (ignore x)) y) #2A((0 1)) 0 2 2)",
            "(rk4 #'list 1 0 1 2)",
            "(rk4 (lambda (x y) (declare (ignore x y)) #(1)) #(0 1) 0 2 2)"
        })
            Assert.NotNull((await Ask(image, form)).Error);
        Assert.Equal(42, await Number(image, "(+ 40 2)"));
    }
}
