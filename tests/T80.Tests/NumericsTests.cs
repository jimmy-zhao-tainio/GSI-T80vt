using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class NumericsTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static async Task Check(LispSession image, string body)
    {
        var reply = await Ask(image, $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-9)))
              (if {{body}} 1 0))
            """);
        Assert.Null(reply.Error);
        Assert.Equal("1", reply.Value);
    }

    [Fact]
    public async Task LinearAlgebraRespectsRowOrderUnitsAndOriginalInputs()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((a (matrix '((4 1) (2 3))))
                   (x (solve a '(6 8)))
                   (unit (matmul a (matrix-inverse a)))
                   (q (transpose #2A((1 2 3) (4 5 6))))
                   (small (solve '((1d-18 0) (0 1)) #(3d-18 4))))
              (and (equal (array-dimensions q) '(3 2))
                   (= (aref q 1 0) 2) (= (aref q 2 1) 6)
                   (equalp (matrix-rows a) #(#(4 1) #(2 3)))
                   (near (determinant a) 10)
                   (every #'near x #(1 2)) (every #'near small #(3 4))
                   (every #'near (matmul a x) #(6 8))
                   (every #'near (matmul '((1/2 0) (0 1)) #(8 3)) #(4 3))
                   (near (aref unit 0 0) 1) (near (aref unit 0 1) 0)
                   (near (aref unit 1 0) 0) (near (aref unit 1 1) 1)))
            """);
        foreach (var form in new[] {
            "(matrix '((1) (1 2)))", "(matmul '((1 2)) #(2))", "(matrix-inverse '((1 2)))",
            "(solve '((1 2) (2 4)) #(1 2))", "(least-squares '((1 2 3)) #(0))",
            "(polyfit '(1 1 1) '(1 2 3) 2)", "(linear-regression '(1 1) '(2 3))"
        })
            Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task FitsPreserveResidualsAtLargeOffsetsAndUseAscendingPowers()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((fit (linear-regression #(1000000000000 1000000000001 1000000000002) '(2 1 6)))
                   (p (polyfit '(-2 -1 0 1 2) #(17 6 1 2 9) 2)))
              (and (near (getf fit :slope) 2) (near (getf fit :r2) 4/7)
                   (near (getf fit :intercept) -1999999999999)
                   (every #'near (getf fit :fitted) #(1 3 5))
                   (every #'near (getf fit :residuals) #(1 -2 1))
                   (null (getf (linear-regression '(0 1) '(7 7)) :r2))
                   (every #'near (least-squares '((1 0) (1 1) (1 2)) #(2 1 6)) #(1 2))
                   (every #'near p #(1 -2 3))
                   (near (polyval p 3) 22) (every #'near (polyval p #(-1 0 1)) #(6 1 2))))
            """);
    }

    [Fact]
    public async Task SpectraUseNegativeForwardPhaseAndOneSidedPeakAmplitude()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((v #(#c(1 2) 3 -2 1/2 #c(0 -3)))
                   (a (fft #(0 1 0 0)))
                   (tone #(0 1/4 0 -1/4 0 1/4 0 -1/4)))
              (and (every #'near (ifft (fft v)) v)
                   (every #'near a #(1 #c(0 -1) -1 #c(0 1)))
                   (every #'near (fft #(7)) #(7))
                   (multiple-value-bind (y x) (spectrum #(3 1 3 1) 8)
                     (and (every #'near y #(2 0 1)) (every #'near x #(0 2 4))))
                   (every #'near (spectrum #(1 0 0 0 0) 5) #(1/5 2/5 2/5))
                   (every (lambda (w) (near (aref (spectrum tone 8 :window w) 2) .25d0))
                          '(:hann :hamming :blackman :rectangular))
                   (near (aref (spectrum tone 8 :db t) 2) -12.041199826559d0)
                   (near (aref (spectrum tone 8 :db t) 0) -160)))
            """);
        foreach (var form in new[] { "(fft #())", "(spectrum #(0 1) 0)", "(spectrum #(0 1) 2 :window :bad)" })
            Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task SpectrumInstrumentKeepsTheFrequencyWhileChangingScaleAndWindow()
    {
        using var image = new LispSession();
        var start = await Ask(image, "(spectrum-plot #(0 1/4 0 -1/4 0 1/4 0 -1/4) 8)");
        static string Status(Reply result)
        {
            Assert.Null(result.Error);
            return Assert.Single(Assert.Single(result.View!.Children!, p => p.Kind == "inverse").Lines!);
        }
        async Task<string> Key(string key) =>
            Status(await image.Ask(new("event", Handle: start.Handle, Key: key)));
        Assert.Contains("HANN   X 2 Hz   Y -12.0412 dB", Status(start));
        Assert.Contains("X 2 Hz   Y 0.25 ", await Key("D"));
        Assert.Contains("X 3 Hz", await Key("RIGHT"));
        Assert.Contains("BLACKMAN   X 3 Hz", await Key("W"));
        Assert.Contains("RECTANGULAR   X 3 Hz", await Key("W"));
        Assert.Contains("X 3 Hz   Y -160 dB", await Key("D"));

        // An odd bin falls between the samples a simple 2:1 decimator would keep.
        var large = await Ask(image, """
            (let ((data (loop for i below 8192 collect (sin (* 2 pi 1027 (/ i 8192d0))))))
              (assert (= 4097 (length (spectrum data 8192))))
              (spectrum-plot data 8192 :db nil))
            """);
        Assert.Contains("X 1027 Hz   Y 1 ", Status(large));
        Assert.Contains("/2049", Status(large));
    }
}
