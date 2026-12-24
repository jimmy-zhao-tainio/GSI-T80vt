using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomFitTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(60));

    private static async Task Check(LispSession image, string form)
    {
        Reply result = await Ask(image, $"(if {form} 1 0)");
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task InvertsAKnownPeakOnOneSubOnly()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((z (make-array 141 :initial-element 0))
                   (u (make-array 141 :initial-element 1))
                   (v (make-array 141)))
              ;; Independent analogue-to-digital bell, +8 dB at 60 Hz. The
              ;; partner sub and target are flat. There is no need to change them.
              (dotimes (i 141)
                (let* ((b (/ (tan (* pi (/ (+ 20 i) 48000d0))) (tan (* pi (/ 60d0 48000)))))
                       (a (expt 10d0 (/ 8d0 40)))
                       (s (complex 0 (* 4 (- b (/ b))))))
                  (setf (aref v i) (/ (+ s a) (+ s (/ a))))))
              (let* ((result (%room-stereo-refine z v z u z #(#("PK" 48 -3 2)) #() 0 1.9d0))
                     (bank (aref result 0)) (pk (aref bank 0)))
                (and (= 0 (length (aref result 1))) (= 1 (length bank))
                     (equal (aref pk 0) "PK") (= 60 (aref pk 1))
                     (< (abs (+ 8d0 (aref pk 2))) .15d0) (< (abs (- 4d0 (aref pk 3))) .2d0))))
            """);
    }

    [Fact]
    public async Task SharedDriveFindsThePhaseErrorHiddenFromSingleSideMagnitude()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((z (make-array 141 :initial-element 0))
                   (u (make-array 141 :initial-element 1))
                   (v (make-array 141)))
              ;; Unit magnitude throughout, with destructive interference
              ;; around 86 Hz. An all-pass can correct the relative phase.
              (dotimes (i 141)
                (let* ((b (/ (tan (* pi (/ (+ 20 i) 48000d0))) (tan (* pi (/ 86d0 48000)))))
                       (s (complex 0 (* 3 (- b (/ b))))))
                  (setf (aref v i) (/ (+ s 1) (- s 1)))))
              (let* ((result (%room-stereo-refine z u z v z #() #(#("APF" 76 0 2)) 0 1.9d0))
                     (ap (aref (aref result 1) 0))
                     (correction (room::coefficients (list :ap (aref ap 1) (aref ap 3))))
                     (sum (map 'vector #'+ u (room::cascade v (list correction)))))
                (and (equal (aref ap 0) "APF") (= 0 (aref ap 2))
                     (< (abs (- 86 (aref ap 1))) 2)
                     ;; A null before correction. Afterwards the common signal
                     ;; must add constructively, not merely fit the separate paths.
                     (< (abs (+ 1 (aref v 66))) 1d-8)
                     (> (reduce #'min sum :key #'abs) 1.8d0))))
            """);
    }

    [Fact]
    public async Task BoostLimitAppliesToTheWholeCascadeEvenAfterRounding()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((z (make-array 141 :initial-element 0))
                   (u (make-array 141 :initial-element 1))
                   (tgt (make-array 141 :initial-element 6))
                   (bank #(#("PK" 110 6 4) #("PK" 122 6 3) #("PK" 25 3 2))))
              (let ((result (%room-stereo-refine z u z u tgt bank bank 1.5d0 1 80))
                    (cuts-only (%room-stereo-refine z u z u tgt bank bank 0 1)))
                (loop for i below 2 always
                  (let* ((b (aref result i))
                         (filters (loop for e across b collect
                                    (pulse:bell 48000 (aref e 1) (aref e 2) (aref e 3))))
                         (gain (room::cascade nil filters)))
                    (and (plusp (length b))
                         (zerop (length (aref cuts-only i)))
                         (every (lambda (h) (<= (room::db h) 1.5001d0)) gain))))))
            """);
    }

    [Fact]
    public async Task SymmetricRoomDoesNotRequireAnInvertibleHessian()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((z (make-array 141 :initial-element 0))
                   (u (make-array 141 :initial-element 1))
                   (result (%room-stereo-refine z u z u z #(#("APF" 90 0 3)) #(#("PK" 68 -5 5)) 0 1.9d0)))
              ;; A symmetric flat path admits rank-deficient search directions.
              (and (realp (aref result 2)) (< 0 (aref result 2) 4000)))
            """);
    }

    [Fact]
    public async Task MalformedInputsAreRejectedAtTheWorkerBoundary()
    {
        using var image = new LispSession();
        foreach (var tail in new[] {
            "#(1) #() #() 6 1",
            "v #() #() 7 1",
            "v #() #() 0 -1",
            "v #() #() 6 1 20",
            "v #() #(#(\"APF\" 70 3 2)) 6 1",
            "v #(#(\"PK\" 60 -2 0)) #() 6 1",
            "v #() (make-array 11 :initial-element #(\"PK\" 60 -3 2)) 0 1"
        })
        {
            Reply result = await Ask(image, $"(let ((v (make-array 141 :initial-element 1))) (%room-stereo-refine v v v v {tail}))");
            Assert.NotNull(result.Error);
        }
    }
}
