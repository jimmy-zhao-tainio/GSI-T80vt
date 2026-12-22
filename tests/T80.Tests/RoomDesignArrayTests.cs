using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomDesignArrayTests
{
    private static async Task Check(string form)
    {
        using var image = new LispSession();
        var result = await image.Ask(new("eval", $"(if {form} 1 0)")).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public Task DelayBaselinesFollowTheRecordedOutputsAndConstrainCommonMoves() => Check("""
        (let* ((d (room:crossover :delays '(2 0 3 30)))
               (p (room:plan :subs '((-2 0 1) (0 0 1) (-3 0 1) (0 0 1))))
               (q (room:retune p d))
               (one (room:plan :subs '((-1 0 1)))))
          (and (zerop (getf (room:settings q) :main-ms))
               (equal (room::legs p) (room::legs q))
               (null (room::shift-output q nil :delay 1/5))
               (null (room::shift-output q nil :delay -1/5))
               (room::shift-output q 1 :delay 1/5)
               (room:retune one (room:crossover :delays '(1)))
               (not (ignore-errors (room:retune one (room:crossover))))
               (not (ignore-errors (room:retune one d)))
               (not (ignore-errors (room:retune p (room:crossover :delays '(2 0 3)))))
               (not (ignore-errors (room:retune (room::with-leg p 3 '(1/50 0 1)) d)))))
        """);

    [Fact]
    public Task SummationCanTrimAnOpposingFourthSubwoofer() => Check("""
        (flet ((path (direct echo)
                 (let ((v (make-array 5761 :initial-element 0d0)))
                   (setf (aref v 0) direct (aref v 5760) echo) v)))
          (let* ((u (path 1d0 0d0))
                 (s (room:site-set "Seat" :fit u (list u u u (path -.25d0 .08d0)) (path 3.75d0 .08d0)))
                 (lab (room:prepare (list s) :rise 0 :reference-db (* 20d0 (log 4d0 10d0))))
                 (p (room:retune (room::flat-plan 4) (room:crossover :focus :summation)))
                 (q (room::summation-step lab p)))
            (and (equal '(0 0 0 -1) (mapcar #'second (room::legs q)))
                 (< (room::loss lab q) (room::loss lab p))
                 (< (getf (room:cancellation s q) :mean-db) (getf (room:cancellation s p) :mean-db))
                 (<= (getf (room:settling s q) :after) (getf (room:settling s p) :after)))))
        """);

    [Fact]
    public Task SettlingCanAlignAnOppositeEchoOnTheFourthOutput() => Check("""
        (flet ((path (direct early late)
                 (let ((v (make-array 5761 :initial-element 0d0)))
                   (setf (aref v 0) direct (aref v 5712) early (aref v 5760) late) v)))
          ;; At 48 kHz, the fourth output is 1 ms early for cancellation.
          (let* ((u (path 1d0 0d0 0d0))
                 (s (room:site-set "Seat" :fit (path 1d0 0d0 .25d0)
                                   (list u u u (path 0d0 -.25d0 0d0)) (path 4d0 -.25d0 .25d0)))
                 (lab (room:prepare (list s) :rise 0 :reference-db (* 20d0 (log 4d0 10d0))))
                 (p (room:retune (room::flat-plan 4) (room:crossover :focus :decay)))
                 (q (room::settle-step lab p)))
            (and (= 1 (first (fourth (room::legs q))))
                 (< (getf (room:settling s q) :after) (getf (room:settling s p) :after)))))
        """);
}
