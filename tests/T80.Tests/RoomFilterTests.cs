using System.Globalization;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomFilterTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(60));

    private static async Task Check(LispSession image, string expression)
    {
        var result = await Ask(image, $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-7)))
              (if {{expression}} 1 0))
            """);
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task AllPassChangesPhaseOnOneOutputWithoutChangingItsLevel()
    {
        using var image = new LispSession();
        // Subtract the unfiltered main and S2 to recover S1 alone. For Q=1,
        // H(f) = (1-r²-ir)/(1-r²+ir), r = tan(pi*f/48000)/tan(pi*80/48000).
        await Check(image, """
            (let* ((site (room:site "Seat" :fit #(1) #(2) #(4) #(7)))
                   (a (room:predict site (room:plan :filters '(((:ap 80 1)) nil))))
                   (b (room:predict site (room:plan :filters '(nil ((:ap 80 1)))))))
              (flet ((h (v) (/ (- v 5) 2)))
                (and (every (lambda (v) (near (abs (h v)) 1)) a)
                     (near (h (aref a 20)) #c(.384625117953d0 -.923072867460d0))
                     (near (h (aref a 100)) #c(-.180299134062d0 .983611824988d0))
                     (near (aref a 60) 3)
                     (near (aref b 60) -1))))
            """);
    }

    [Fact]
    public async Task SharedCutCombinesOnceWithIndependentStagesInPredictionAndPaths()
    {
        using var image = new LispSession();
        // At 100 Hz, 2.5 ms gives -i, the all-pass gives -1, and both
        // peaking sections are real at their centres. The main stays at +1.
        await Check(image, """
            (let* ((s (room:site "Seat" :fit #(1) #(2) #(3) #(6)))
                   (banks '(((:ap 100 1)) ((:peak 100 -6 4))))
                   (p (room:retune (room:plan :a '(5/2 -1 1) :cuts '((100 -3 2)) :filters banks)
                                   (room:crossover)))
                   (v (room:predict s p))
                   (paths (room::path-series (room:prepare (list s)) s p (getf s :sum) v))
                   (changes (second paths)))
              (and (equalp banks (getf (room:settings p) :filters))
                   (near (aref v 80) (+ 1 (* #c(0 2) (expt 10d0 -.2d0)) (* 3 (expt 10d0 -.45d0))))
                   (near (aref (second (first changes)) 80) 0)
                   (near (aref (second (second changes)) 80) -4)
                   (near (phase (aref (fifth (second changes)) 80)) (/ pi 2))
                   (near (aref (second (third changes)) 80) -9)))
            """);
    }

    [Fact]
    public async Task FlexExportsSharedThenLocalSectionsWithPositiveFeedback()
    {
        using var image = new LispSession();
        const string plan = "(room:plan :cuts '((42 -6 4)) :filters '(((:ap 80 1) (:peak 56 -5 2)) ((:peak 34 -3 4))))";
        async Task Bank(int sub, params double[][] sections)
        {
            var result = await Ask(image, $"(write-string (room:flex-text {plan} :sub {sub})) (values)");
            Assert.Null(result.Error);
            string[] fields = result.Value.Trim().ReplaceLineEndings("").Split(',');
            Assert.Equal(6 * sections.Length, fields.Length);
            string[] names = ["b0=", "b1=", "b2=", "a1=", "a2="];
            for (int i = 0; i < sections.Length; i++)
            {
                Assert.Equal($"biquad{i + 1}", fields[i * 6]);
                for (int j = 0; j < names.Length; j++)
                {
                    string field = fields[i * 6 + j + 1];
                    Assert.StartsWith(names[j], field);
                    Assert.Equal(sections[i][j], double.Parse(field[3..], CultureInfo.InvariantCulture), 12);
                }
            }
        }

        // Bilinear transform of the analogue sections prewarped at 48 kHz.
        double[] shared = [.9995162600770664, -1.9980302385992883, .9985441747973204, 1.9980302385992883, -.9980604348743867];
        await Bank(1, shared,
            [.9895827594309174, -1.9894736693458515, 1, 1.9894736693458515, -.9895827594309174],
            [.9989330641915618, -1.9950707442114028, .9961912832972559, 1.9950707442114028, -.9951243474888178]);
        await Bank(2, shared,
            [.9998070243330868, -1.998658699593606, .9988714698875404, 1.998658699593606, -.9986784942206272]);
        foreach (string selector in new[] { "", " :sub 0", " :sub 3", " :sub 3/2" })
            Assert.NotNull((await Ask(image, $"(room:flex-text {plan}{selector})")).Error);
    }

    [Fact]
    public async Task EachBankHasTenSlotsIncludingSharedFiltersAndRespectsTheFitCeiling()
    {
        using var image = new LispSession();
        const string nine = "(loop for f from 40 to 48 collect (list f -1 2))";
        await Check(image, $$"""
            (let ((p (room:plan :cuts {{nine}} :filters '(((:ap 20 1/2)) ((:peak 160 -12 10))))))
              (and (room:retune p (room:crossover))
                   (search "biquad10," (room:flex-text p :sub 1))
                   (search "biquad10," (room:flex-text p :sub 2))))
            """);
        foreach (var form in new[] {
            $"(room:plan :cuts {nine} :filters '(nil ((:ap 70 1) (:peak 90 -3 4))))",
            "(room:plan :filters '(((:ap 80 1))))",
            "(room:plan :filters '(nil nil ((:ap 80 1))))",
            "(room:plan :filters '(nil ((:ap 19 1))))",
            "(room:plan :filters '(((:ap 161 1)) nil))",
            "(room:plan :filters '(((:ap 80 1/4)) nil))",
            "(room:plan :filters '(nil ((:peak 90 -3 11))))",
            "(room:plan :filters '(nil ((:peak 90 -13 1))))",
            "(room:plan :filters '(nil ((:peak 90 1 1))))",
            "(room:plan :filters '(nil ((:peak 181/2 -6 1))))",
            "(room:plan :filters '(nil ((:peak 90 -3))))",
            "(room:plan :filters '(nil ((:unknown 80 1))))",
            "(room:retune (room:plan :filters '(nil ((:ap 121 1)))) (room:crossover :ceiling 120))"
        }) Assert.NotNull((await Ask(image, form)).Error);
    }
}
