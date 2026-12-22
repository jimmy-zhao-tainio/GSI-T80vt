using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class CrossoverTests
{
    private static async Task Check(LispSession image, string form)
    {
        Reply result = await image.Ask(new("eval", $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-7)))
              (if {{form}} 1 0))
            """)).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task KnownFilterResponsesAndProtectedBandAt48kHz()
    {
        using var image = new LispSession();
        // Complex references from scipy.signal.butter and sosfreqz. LR48 cascades two BW24 sections.
        await Check(image, """
            (let* ((d (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)
                                      :mains :crossover))
                   (p (room:retune (room:plan) d :high 84))
                   (reading (room:crossover-settings p)))
              (and (near (room::electrical :lr24 80 80 t) -.5d0)
                   (near (room::electrical :lr48 80 99 t) #c(.0772973997d0 -.8426206028d0))
                   (near (room::electrical :bw24 80 99 nil) #c(-.2897369192d0 .2643745873d0))
                   (near (getf reading :main-db) .10940861518d0)
                   (near (getf reading :main-deg) 4.78515117579d0)
                   (not (ignore-errors (room:retune p d :high 85)))
                   (not (ignore-errors (room:retune p d :high 79)))
                   (not (ignore-errors (room:retune p d :low 89)))))
            """);
    }

    [Fact]
    public async Task DelayChangesRespectTheMeasuredSubDelaysWithoutMovingTheMains()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((p (room:plan :a '(-1 0 1)))
                   (d (room:crossover :delays '(2 30)))
                   (q (room:retune p d))
                   (s (room:settings q)))
              (and (zerop (getf s :main-ms))
                   (= -1 (first (getf s :sub1)))
                   (zerop (first (getf s :sub2)))
                   (not (ignore-errors (room:retune p (room:crossover))))
                   (not (ignore-errors (room:retune (room:plan :b '(1/50 0 1)) d)))
                   (not (ignore-errors (room:retune p d :high 80)))
                   (not (ignore-errors (room:crossover :stage :output :high '(:lr24 79)
                                                       :low '(:lr24 80))))))
            """);
    }

    [Fact]
    public async Task MainLockKeepsFilterAndDelayEvenWithADifferentSubCorner()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((d (room:crossover :stage :output :high '(:lr24 80) :low '(:lr24 80)
                                      :ceiling 120))
                   (p (room:retune (room:plan) d :low 87))
                   (s (room:crossover-settings p)))
              (and (eq :lock (getf s :mains))
                   (equal '(:lr24 80) (getf s :high)) (equal '(:lr24 87) (getf s :low))
                   (null (getf p :high-factor)) (zerop (getf (room:settings p) :main-ms))
                   (not (ignore-errors (room:retune p d :high 81)))
                   (not (ignore-errors (room:retune (room:plan :cuts '((121 -2 5))) d)))))
            """);
    }

    [Fact]
    public async Task SingleSeatKeepsBothInputsSelectableThroughCrossoverSettlingAndSettings()
    {
        using var image = new LispSession();
        var live = await image.Ask(new("eval", """
            (let* ((data (room:model))
                   (pair (room:prepare (subseq (getf data :sites) 0 2) :simulated t)))
              (room:display pair))
            """)).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Null(live.Error);
        async Task<string> Event(string key, int x = 0, int y = 0, string part = "")
        {
            Reply result = await image.Ask(new("event", Handle: live.Handle, Key: key, X: x, Y: y, Part: part));
            Assert.Null(result.Error);
            return Assert.Single(Assert.Single(result.View!.Children!, p => p.Kind == "inverse").Lines!);
        }
        Assert.Contains("1/2", await Event("CLICK", 500, 399, "room"));
        Assert.Contains("2/2", await Event("CLICK", 500, 430, "room"));
        Assert.Contains("CROSSOVER", await Event("X"));
        Assert.Contains("SUM  2/2", await Event("X"));
        Assert.Contains("TAIL  2/2", await Event("D"));
        Assert.Contains("FLEX  2/2", await Event("P"));
        Assert.Contains("TAIL  2/2", await Event("CLICK", 572, 20, "room-back"));
        Assert.Contains("CANCEL  2/2", await Event("V"));
        Assert.Contains("CANCEL  2/2", await Event("CLICK", 200, 340, "room"));
        Assert.Contains("PLAN  2/2", await Event("CLICK", 670, 535, "room"));
        Assert.Contains("PATHS  2/2", await Event("CLICK", 576, 535, "room"));
        Assert.Contains("80 Hz", await Event("CLICK", 541, 325, "room"));
        Assert.Contains("80 Hz", await Event("CLICK", 875, 395, "room"));
        Assert.Contains("PATHS  1/2", await Event("UP"));
        Assert.Contains("81 Hz", await Event("RIGHT"));
        Assert.Contains("PLAN  1/2", await Event("F"));
    }

    [Fact]
    public async Task PathsGroupMainsAtOneSeatAndUseSelectedSubCapturesForTheSum()
    {
        using var image = new LispSession();
        // On the right input, 2 + 4 - 2 = 4. Inverting S2 gives 8 without
        // changing its magnitude. The zero-dB reference pressure here is 2.
        await Check(image, """
            (let* ((l (room:site "fit-M1-L" :fit #(1) #(7) #(1) #(9)))
                   (r (room:site "fit-M1-R" :fit #(2) #(4) #(-2) #(4)))
                   (other (room:site "fit-M2-L" :fit #(1) #(1) #(1) #(3)))
                   (sites (list other r l))
                   (lab (room:prepare sites :rise 0 :reference-db 6.020599913279624d0))
                   (p (room:plan :b '(0 0 -1)))
                   (series (room::path-series lab r p (getf r :sum) (room:predict r p))))
              (destructuring-bind (raw changes sum) series
                (flet ((val (row) (aref (second row) 60)))
                  (and (equal (mapcar #'first raw) '("Left" "Right" "Sub 1" "Sub 2"))
                       (= 1 (length (room::seat-mains sites other)))
                       (near (val (first raw)) -6.020599913d0)
                       (near (val (second raw)) 0)
                       (near (val (third raw)) 6.020599913d0)
                       (near (val (third changes)) 0)
                       (near (aref (fifth (third changes)) 60) -1)
                       (near (val (first sum)) 6.020599913d0)
                       (near (val (second sum)) 12.041199827d0)
                       (near (val (third sum)) 0)
                       (= (length sum) 3)))))
            """);
    }

    [Fact]
    public async Task PathCorrectionsIncludeGainAndEqButDoNotApplyTheOriginalCrossoverTwice()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((site (room:site "Seat" :fit #(1) #(1) #(1) #(3)))
                   (lab (room:prepare (list site)))
                   (d (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)))
                   (p (room:retune (room:plan :a '(5 -3 1) :cuts '((80 -6 5))) d))
                   (sum (room:predict site p))
                   (series (room::path-series lab site p (getf site :sum) sum sum))
                   (changes (second series)))
              (flet ((val (row) (aref (second row) 60)))
                (and (near (val (first changes)) 0)
                     (near (val (second changes)) -9)
                     (near (val (third changes)) -6)
                     (near (phase (aref (fifth (second changes)) 60)) (* -.8d0 pi))
                     (equal (mapcar #'first (third series)) '("Before" "Projected" "Replay" "Target")))))
            """);
    }

    [Fact]
    public async Task AlignmentCanReverseBothSubwoofersAndRecoverAnExactCommonArrival()
    {
        using var image = new LispSession();
        // Lags are 12, 4 and 8 ms. With both subs inverted and delayed by
        // 8 and 4 ms, all three pressures add at 12 ms for a flat 1+1.6+1.5.
        await Check(image, """
            (flet ((path (ms amplitude)
                     (let ((v (make-array 577 :initial-element 0d0)))
                       (setf (aref v (* 48 ms)) amplitude) v)))
              (let* ((m (path 12 1d0)) (a (path 4 -1.6d0)) (b (path 8 -1.5d0))
                     (s (room:site "M1" :fit m a b (map 'vector #'+ m a b)))
                     (lab (room:prepare (list s) :rise 0 :reference-db (* 20 (log 4.1d0 10d0))))
                     (p (room:fit lab :sections 0))
                     (frozen (room:fit lab :sections 0 :align nil)))
                (and (equalp (getf p :a) '(8 0 -1)) (equalp (getf p :b) '(4 0 -1))
                     (null (getf p :cuts)) (zerop (getf (room:settings p) :main-ms))
                     (near (getf (first (room:report lab p)) :trial-rms) 0)
                     (equalp (getf frozen :a) '(0 0 1)) (equalp (getf frozen :b) '(0 0 1)))))
            """);
    }

    [Fact]
    public async Task DistinguishesSubOppositionFromMainOppositionAtIdenticalTotalPressure()
    {
        using var image = new LispSession();
        // Both totals are +1 with a coherent ceiling of 3. Opposite sources differ.
        await Check(image, """
            (let* ((a (room:site "A" :fit #(1) #(1) #(-1) #(1)))
                   (b (room:site "B" :fit #(-1) #(1) #(1) #(1)))
                   (p (room:plan))
                   (u (room:cancellation a p)) (v (room:cancellation b p))
                   (ideal (room:cancellation a (room:plan :b '(0 0 -1))))
                   (w (make-array 141 :initial-element 1))
                   (n (make-array 141 :initial-element -1))
                   (z (make-array 141 :initial-element 0))
                   (stereo (room::cancellation-curves w w w 160 n)))
              (and (near (getf u :mean-db) 9.5424250944d0)
                   (near (getf v :mean-db) (getf u :mean-db))
                   (near (aref (getf u :subs) 60) (getf u :mean-db))
                   (near (aref (getf u :cross) 60) 0)
                   (near (aref (getf v :subs) 60) 0)
                   (near (aref (getf v :cross) 60) (getf v :mean-db))
                   (near (getf ideal :mean-db) 0)
                   (near (getf stereo :mean-db) 6.0205999133d0)
                   (near (aref (getf stereo :mains) 0) 6.0205999133d0)
                   (null (getf (room::cancellation-curves z z z 160) :mean-db))
                   (near (getf (room::cancellation-curves w n z 160) :mean-db) 120)))
            """);
    }

    [Fact]
    public async Task SummationPreservesFixedCornersAndIgnoresHeldOutRows()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((train (room:site "A" :fit #(2) #(1) #(1) #(4)))
                   (held (room:site "B" :check #(-2) #(1) #(2) #(1)))
                   (lab (room:prepare (list held train) :rise 0 :upper 100))
                   (d (room:crossover :focus :summation :ceiling 100))
                   (p (room:fit lab :design d :sections 0))
                   (r (room:report lab p)))
              (and (equalp p (room:fit (room:prepare (list train) :rise 0 :upper 100)
                                       :design d :sections 0))
                   (near (getf (getf (second r) :cancellation) :mean-db) 0)
                   (> (getf (getf (first r) :cancellation) :mean-db) 13)
                   (null (getf p :hp)) (null (getf p :lp))
                   (eq :summation (getf (first (room::parse-design (room::design-data d 3))) :focus))))
            """);
    }
}
