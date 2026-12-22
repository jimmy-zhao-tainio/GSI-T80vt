using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomQualityTests
{
    [Fact]
    public async Task PhaseMismatchCanBeCorrectedOnEitherSubWithoutFittingTheControlSeat()
    {
        // The main and one sub carry the same 80 Hz phase turn. A constant
        // delay cannot make the remaining flat output track both of them.
        // At the held-out position all paths are already aligned.
        using var image = new LispSession();
        var result = await image.Ask(new("eval", """
            (if
              (loop for swap in '(nil t) always
                (let* ((d (room:crossover :focus :summation))
                       (u (room::bins (constantly 1d0)))
                       (ap (room::bins (lambda (f)
                            (let* ((x (/ (tan (* pi (/ f 48000d0))) (tan (* pi (/ 80d0 48000d0)))))
                                   (s (complex (- 1 (* x x)) x)))
                              (/ (conjugate s) s)))))
                       (sum (map 'vector #'+ u ap ap))
                       (s (room::measured "Seat" :fit ap (if swap (list ap u) (list u ap)) sum))
                       (held (room::measured "Test" :check u (list u u) (map 'vector #'+ u u u)))
                       (lab (room:prepare (list held s) :rise 0 :reference-db (room::db 3d0)))
                       (p (room:fit lab :design d))
                       (r (room:report lab p)))
                  (and (< (getf (second r) :trial-rms) 1d-7)
                       (> (getf (first r) :trial-rms) 4)
                       (equal (getf p :filters)
                            (if swap '(nil ((:ap 80 1))) '(((:ap 80 1)) nil)))
                       (equal (getf p :subs) '((0 0 1) (0 0 1))))))
              1 0)
            """)).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }
}
