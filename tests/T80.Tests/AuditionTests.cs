using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class AuditionTests
{
    [Fact]
    public async Task PairedSitesUseOnePowerMatchAndOneTargetAcrossSelections()
    {
        using var image = new LispSession();
        // Flat impulses. B's two levels are 1 and 2, yielding mean power 2.5.
        var start = await image.Ask(new("eval", """
            (let* ((a (make-array 4000 :initial-element 0))
                   (b (make-array 4000 :initial-element 0)))
              (setf (aref a 10) 1 (aref b 30) 2)
              (defparameter *audition-test*
                (audition:compare (list (list "Left" a a) (list "Right" a b))
                                  :rate 8000 :low 41 :high 43 :reference 0
                                  :target (lambda (hz) (- hz 42))))
              (audition:display *audition-test*))
            """)).WaitAsync(TimeSpan.FromSeconds(45));
        static string Status(Reply result)
        {
            Assert.Null(result.Error);
            return Assert.Single(Assert.Single(result.View!.Children!, p => p.Kind == "inverse").Lines!);
        }
        async Task<string> Key(string key) =>
            Status(await image.Ask(new("event", Handle: start.Handle, Key: key)));
        Assert.Contains("Left   42 Hz   MATCH   B trim -4.0 dB", Status(start));
        Assert.Contains("Right   42 Hz   MATCH   B trim -4.0 dB", await Key("DOWN"));
        Assert.Contains("43 Hz   MATCH   B trim -4.0 dB   TARGET 1.0 dB", await Key("RIGHT"));
        Assert.Contains("43 Hz   RAW   B trim 0.0 dB   TARGET 1.0 dB", await Key("M"));
        var result = await image.Ask(new("eval", """
            (let* ((report *audition-test*)
                   (rows (getf report :sites))
                   (left (first rows)) (right (second rows)))
              (flet ((near (x y) (< (abs (- x y)) 1d-8)))
                (if (and (near (getf report :offset) -3.97940008672d0)
                         (every #'near (getf left :a) #(1 0 -1))
                         (near (getf left :rms-a) (sqrt (/ 2d0 3)))
                         (near (aref (getf left :matched) 1) -3.97940008672d0)
                         (near (aref (getf right :matched) 1) 2.04119982656d0)
                         (near (aref (getf right :b) 1) 6.02059991328d0)
                         (near (aref (getf report :spread-a) 1) 0)
                         (near (aref (getf report :spread-b) 1) 6.02059991328d0)
                         (= 10 (getf right :origin-a)) (= 30 (getf right :origin-b))
                         (near (getf right :tail-a) -160) (near (getf right :tail-b) -160)) 1 0)))
            """));
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task RejectsTruncatedSilentOrAmbiguousPairs()
    {
        using var image = new LispSession();
        foreach (var form in new[] {
            "(audition:compare nil)", "(audition:compare '((\"Short\" #(1) #(1))))",
            "(audition:compare (list (list \"Zero\" (make-array 10000 :initial-element 0) #(1))))",
            "(audition:compare (list (list \"X\" #(1) #(1) 0 0 1)))",
            "(let ((x (pulse:model 8000))) (audition:compare (list (list \"S\" x x) (list \"S\" x x)) :rate 8000))"
        })
            Assert.NotNull((await image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45))).Error);
    }
}
