;;; ROOM stereo decay. Use one time origin for the entire comparison.
(in-package :studio)

(defun stereo-late-spectrum (wave origin)
  ;; Gate the complex waveform. Transforming its absolute envelope would
  ;; show modulation frequencies instead of the bass that is still present.
  ;; Use the same half-open sample ranges as ROOM:SETTLING. The FFT uses
  ;; a one-second grid. Parseval makes the sum of ALL bin powers equal to
  ;; late/early. The chart shows only the original 20..160 Hz band.
  (let* ((n (length wave)) (window (make-array n :initial-element 0d0))
         (start (ceiling (* -30 n) 1000)) (split (ceiling (* 80 n) 1000))
         (end (ceiling (* 300 n) 1000))
         (early (loop for i from start below split
                      sum (room::power (aref wave (mod (+ origin i) n))))))
    (when (> early 1d-40)
      (loop for i from split below end
            do (setf (aref window i) (aref wave (mod (+ origin i) n))))
      (let ((scale (sqrt (* n early))))
        (map 'vector (lambda (x) (/ (abs x) scale)) (cl-user::fft window))))))

(defun stereo-tail-curves (before predicted measured &optional anchor)
  (let ((origin (and anchor (room::time-peak (room::envelope anchor 160)))))
    (loop for v in (list before predicted measured)
          for label in '("Before" "Plan" "Measured")
          for ink in (if measured '(118 182 255) '(118 255))
          when v collect
            (multiple-value-bind (env wave) (room::envelope v 160)
              (unless origin (setf origin (room::time-peak env)))
              (let ((spec (stereo-late-spectrum wave origin)))
                (list :name label :ink ink :env env :zero origin :spectrum spec
                      :ratio (and spec (room::tail-level env origin))))))))

(defun stereo-tail (before predicted measured hz &optional anchor)
  "Draw settling and the frequency content of the same late window."
  (let* ((curves (stereo-tail-curves before predicted measured anchor))
         (peak (loop for c in curves maximize (reduce #'max (getf c :env))))
         (top (loop for c in curves for spec = (getf c :spectrum)
                    maximize (if spec (room::db (reduce #'max spec :start 20 :end 161)) -120)))
         (ceiling (* 10 (ceiling (bounded top -60 30) 10))))
    (labels ((ms-x (ms) (+ 52 (* 664 (/ (+ ms 30) 330))))
             (hz-x (f) (+ 52 (* 664 (/ (log (/ f 20d0)) (log 8d0)))))
             (time-y (db) (- 80 (* 2 (bounded db -60 0))))
             (freq-y (db) (- 266 (* 2.4 (bounded (- db ceiling) -50 0))))
             (plot (points c)
               (let ((ink (getf c :ink)))
                 (if (= ink 182)
                     (layer :width 2.3
                       (loop with prev = -20 for (x y) in points
                             when (> (- x prev) 6) do (scope-dot (setf prev x) y ink)))
                     (layer :width (if (= ink 255) 1.45 1.15) (polyline points ink)))))
             (legend (c y db)
               (let ((ink (max 150 (getf c :ink))))
                 (plot (loop for x from 760 to 790 collect (list x y)) c)
                 (label 803 y (getf c :name) ink)
                 (label 1018 y (if db (format nil "~,1F" db) "--") ink :right))))
      (label 40 58 "dB" 166 :right)
      (label (ms-x 25) 58 "EARLY" 181 :center)
      (label (ms-x 190) 58 "LATE" 227 :center)
      (label 760 58 "LATE / EARLY" 242)
      (label 1018 58 "dB" 172 :right)
      (loop for db from 0 downto -60 by 12 for y = (time-y db) do
        (label 40 y db 151 :right)
        (scope-line 52 y 716 y 34))
      (dolist (ms '(-30 0 40 80 120 160 200 240 270 300))
        (let ((x (ms-x ms)))
          (scope-line x (if (member ms '(-30 0 80 300)) 75 201) x 207
                      (if (= ms 80) 138 78))
          (label x 221 ms (if (= ms 80) 255 172) :center)))
      (label 26 221 "ms" 155 :right)
      (label 760 199 (if anchor "0 ms = peak of Bypass" "0 ms = peak of Before") 164)
      (label 760 221 "0 dB = highest peak" 164)
      (label 52 247 "LATE SPECTRUM    80 - 300 ms" 212)
      (label 716 247 "dB / Hz re EARLY" 166 :right)
      (label 760 247 (format nil "~D Hz" hz) 255)
      (label 1018 247 "dB / Hz" 172 :right)
      (loop for db from ceiling downto (- ceiling 50) by 10 for y = (freq-y db) do
        (label 40 y db 151 :right)
        (scope-line 52 y 716 y 34))
      (dolist (f '(20 25 32 40 50 63 80 100 125 160))
        (scope-line (hz-x f) 387 (hz-x f) 393 125)
        (label (hz-x f) 408 f 172 :center))
      (label 27 408 "Hz" 155 :right)
      (label 760 407 "20 - 160 Hz" 164)
      (scope-line (hz-x hz) 265 (hz-x hz) 387 125)
      (loop for c in curves for k from 0
            for env = (getf c :env) for spec = (getf c :spectrum) do
        (plot (loop for i from -30 to 307
                    for a = (aref env (mod (+ (getf c :zero) i) 1024))
                    collect (list (ms-x (* 1000 (/ i 1024))) (time-y (room::db (/ a peak))))) c)
        (legend c (+ 94 (* k 34)) (getf c :ratio))
        (when spec
          (plot (loop for f from 20 to 160
                      collect (list (hz-x f) (freq-y (room::db (aref spec f))))) c)
          (layer :width 5
            (scope-dot (hz-x hz) (freq-y (room::db (aref spec hz))) (getf c :ink))))
        (legend c (+ 287 (* k 34)) (and spec (room::db (aref spec hz))))))))

(in-package :cl-user)
