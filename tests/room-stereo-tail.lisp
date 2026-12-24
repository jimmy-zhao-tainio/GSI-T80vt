;;; Silent ROOM decay fixtures. Exercise both measured and preview panels.
(let ((*arguments* nil)) (load (beside-source "../samples/measure.lisp")))
(load (beside-source "../samples/room-cal.lisp"))
(load (beside-source "../samples/room-signal.lisp"))
(load (beside-source "../samples/room-setup.lisp"))
(load (beside-source "../samples/room-stereo-tail.lisp"))
(in-package :studio)

;; Put energy at the gate boundaries, including wraparound. The offsets
;; are the first sample in the gate and the first sample after it.
(let* ((wave (make-array 1024 :initial-element 0d0))
       (origin 1010))
  (loop for i in '(-31 -30 81 82 307 308)
        for amplitude in '(99 3 4 5 12 99)
        do (setf (aref wave (mod (+ origin i) 1024)) amplitude))
  (let* ((spec (stereo-late-spectrum wave origin))
         (power (reduce #'+ spec :key #'room::power)))
    (assert (< (abs (- power (/ 169d0 25))) 1d-9))
    (assert (< (abs (- (aref spec 0) (/ 17d0 (* 32 5)))) 1d-9))))

;; The late waveform is a complex tone. Its envelope is constant, but
;; its gated spectrum must peak at the actual carrier rather than DC.
(let* ((x (room::bins (lambda (f) (if (= f 73) 1d0 0d0))))
       (v (stereo-tail-curves x x nil))
       (s (getf (first v) :spectrum)))
  (assert (= 2 (length v)))
  (assert (= 73 (position (reduce #'max s) s)))
  (assert (< (abs (- (getf (first v) :ratio) (* 10 (log (/ 226d0 112) 10d0)))) 1d-9)))

;; Different peaks must retain the origin of the original recording.
(let* ((a (room::bins (lambda (f) (cis (* -2 pi f (/ 1000d0 1024))))))
       (b (room::bins (lambda (f) (cis (* -2 pi f (/ 8d0 1024))))))
       (v (stereo-tail-curves a b a)))
  (assert (= 3 (length v)))
  (let ((changed (stereo-tail-curves b b a a)))
    (assert (= 1000 (getf (first changed) :zero)))
    (assert (< (abs (- (getf (second changed) :ratio) (getf (second v) :ratio))) 1d-9)))
  (dolist (c v)
    (assert (= 1000 (getf c :zero)))
    (assert (< (abs (- (getf c :ratio)
                       (room::tail-level (getf c :env) 1000))) 1d-9))
    (assert (< (abs (- (getf c :ratio)
                       (* 10 (log (reduce #'+ (getf c :spectrum) :key #'room::power) 10d0)))) 1d-9)))
  (dolist (hz '(20 80 160))
    (scope :width 1040 :height 510 (stereo-tail a b nil hz))
    (scope :width 1040 :height 510 (stereo-tail a b a hz))))

(in-package :cl-user)
:stereo-tail-ok
