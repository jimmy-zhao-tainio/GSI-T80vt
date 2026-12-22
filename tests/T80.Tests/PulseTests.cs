using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class PulseTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static async Task Check(LispSession image, string form)
    {
        var result = await Ask(image, $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-8)))
              (if {{form}} 1 0))
            """);
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task LinearConvolutionPreservesDelayAndBiquadsStartFromRest()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((x #(1 2 -1)) (h #(0 3 2 -1))
                   (y (convolve x h)) (v (pulse:burst 8000 1000 1)))
              (and (= 6 (length y)) (every #'near y #(0 3 8 0 -4 1))
                   (equalp x #(1 2 -1)) (equalp h #(0 3 2 -1))
                   (= 8 (length v)) (near (aref v 2) .5d0) (near (aref v 6) -.5d0)
                   (every #'near (biquad #(1 0 0 0) #(1 0 0 .5d0 0)) #(1 .5 .25 .125))
                   (equalp (multiple-value-list (signal-stats #(9 1 -3 3 0) :start 1 :end 4))
                           '(19 3 2))))
            """);
        await Check(image, """
            (let* ((x #(1 0 0 0 0 0 0))
                   (a (pulse:transform 48000 40 .8d0 28 .71d0))
                   (b (pulse:transform 48000 28 .71d0 40 .8d0)))
              (and (every #'near (biquad (biquad x a) b) x)
                   (near (/ (+ (aref a 0) (aref a 1) (aref a 2))
                            (- 1 (aref a 3) (aref a 4)))
                         (expt (/ (tan (/ (* pi 40) 48000)) (tan (/ (* pi 28) 48000))) 2))))
            """);
        foreach (var form in new[] {
            "(biquad #(1) #(1 0 0 1 0))", "(biquad #(1) #(1 0 0 0 -1))",
            "(pulse:trial #(1) 48000 42 :origin 1)", "(pulse:burst 100 50)",
            "(pulse:display #(0 0) 48000)", "(pulse:flex-cut 40 3 4)"
        }) Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task EnergyGatesUseACommonTimeReferenceAndRejectUniformAttenuationAsAnImprovement()
    {
        using var image = new LispSession();
        // Direct unit arrival at sample 3. A half-amplitude echo starts exactly
        // one drive duration later. Tail energy must be one quarter of active.
        await Check(image, """
            (let ((ir (make-array 84 :initial-element 0)))
              (setf (aref ir 3) 1 (aref ir 83) 1/2)
              (let ((r (pulse:trial ir 8000 100 :cycles 1 :origin 3 :tail-ms 10
                                    :filter #(1/2 0 0 0 0))))
                (and (= 83 (getf r :stop)) (= 163 (length (getf r :raw)))
                     (near (getf r :before-db) -6.02059991328d0)
                     (near (getf r :after-db) (getf r :before-db))
                     (near (getf r :active-db) -6.02059991328d0))))
            """);
        await Check(image, """
            (let* ((r (pulse:trial #(1) 8000 100 :filter #(1 0 0 .95d0 0)))
                   (rows (pulse:sweep #(1) 8000 '(40 80))))
              (and (= -160 (getf r :before-db)) (> (getf r :after-db) -160)
                   (zerop (pulse:fit r)) (equalp rows '((40 -160 -160) (80 -160 -160)))))
            """);
    }

    [Fact]
    public async Task ImportedImpulseKeepsItsPeakAndTrialsKeepOneCutAcrossFrequencies()
    {
        using var image = new LispSession();
        var directory = Directory.CreateTempSubdirectory("T80 pulse ");
        try
        {
            // Independent damped modes. Reference values from direct sine
            // synthesis, SciPy fftconvolve and lfilter at the stated origin.
            byte[] data = new byte[2 * (480 + 24000)];
            for (int i = 0; i < 24000; i++)
            {
                double t = i / 48000d;
                double v = .16 * Math.Sin(Math.Tau * 42 * t) * Math.Exp(-t / .079)
                         + .10 * Math.Sin(Math.Tau * 71 * t) * Math.Exp(-t / .115)
                         + .045 * Math.Cos(Math.Tau * 102 * t) * Math.Exp(-t / .028);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(
                    data.AsSpan((480 + i) * 2), (short)Math.Round(v * 32768));
            }
            string path = Path.Combine(directory.FullName, "woofer [1].wav");
            File.WriteAllBytes(path, WaveInputTests.Wave(1, 16, data));
            string literal = path.Replace('\\', '/');
            var result = await Ask(image, $"(pulse :file \"{literal}\")");
            Assert.Null(result.Error);
            string status = Assert.Single(result.View!.Children![1].Lines!);
            Assert.Contains("IR  42 Hz x4   EQ 42 Hz 0 dB", status);
            Assert.Contains("T0 13.69 ms", status);
            await Check(image, $$"""
                (multiple-value-bind (ir rate) (read-wave "{{literal}}")
                  (multiple-value-bind (db q best)
                      (pulse:fit (pulse:trial ir rate 42 :origin 480))
                    (let ((rows (pulse:sweep ir rate '(42 102) :origin 480
                                             :filter (pulse:bell rate 42 db q))))
                      (and (= db -12) (= q 6) (near best -12.639944769607d0)
                           (near (second (first rows)) -1.820289431036d0)
                           (near (third (first rows)) best)
                           (near (second (second rows)) 4.483298769964d0)
                           (near (third (second rows)) 4.692792174222d0)))))
                """);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FlexTextUses48kPositiveFeedbackAndDeviceFieldOrder()
    {
        using var image = new LispSession();
        var result = await Ask(image, "(write-string (pulse:flex-cut 42 -6 4)) (values)");
        Assert.Null(result.Error);
        string[] fields = result.Value.Trim().ReplaceLineEndings("").Split(',');
        Assert.Equal("biquad1", fields[0]);
        Assert.Equal(["b0","b1","b2","a1","a2"], fields.Skip(1).Select(f => f[..2]));
        double[] expected = [0.9995162600770665, -1.9980302385992885, 0.9985441747973204,
                             1.9980302385992885, -0.9980604348743867];
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], double.Parse(fields[i + 1][3..], System.Globalization.CultureInfo.InvariantCulture), 12);
    }

    [Fact]
    public async Task ProbeCanMoveAcrossTheBandWhileTheTrialCutStaysPut()
    {
        using var image = new LispSession();
        var result = await Ask(image, "(pulse)");
        static string Status(Reply reply)
        {
            Assert.Null(reply.Error);
            return Assert.Single(Assert.Single(reply.View!.Children!, p => p.Kind == "inverse").Lines!);
        }
        async Task<string> Key(string key) =>
            Status(await image.Ask(new("event", Handle: result.Handle, Key: key)));
        Assert.Contains("SIM  42 Hz x4", Status(result));
        Assert.Contains("EQ 42 Hz -9 dB Q6", await Key("A"));
        Assert.Contains("TAIL", await Key("D"));
        Assert.Contains("43 Hz x4   EQ 42 Hz -9 dB Q6   TAIL", await Key("RIGHT"));
        Assert.Contains("EQ 43 Hz -9 dB Q6   MAG", await Key("F"));
        Assert.Contains("BYP 43 Hz 0 dB", await Key("B"));
        Assert.Contains("EQ 43 Hz -9 dB", await Key("B"));
        Assert.Contains("EQ 43 Hz -10 dB Q6", await Key("DOWN"));
        Assert.Contains("EQ 43 Hz -10 dB Q7", await Key("PAGEUP"));
        var clicked = await image.Ask(new("event", Handle: result.Handle, Key: "CLICK",
            Part: "pulse", X: 88, Y: 400));
        Assert.Contains("15 Hz x4   EQ 43 Hz", Status(clicked));
    }
}
