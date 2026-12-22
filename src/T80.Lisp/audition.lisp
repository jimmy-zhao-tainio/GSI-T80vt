;;; Compare held-out, paired measurements. All frequency rows use one gain
;;; offset for B. Changing seats never changes either calibration.
(defpackage :t80-audition
  (:nicknames :audition)
  (:use :cl)
  (:import-from :cl-user :read-wave :fft :signal-stats :scope :scope-label
                :scope-line :scope-dot :scope-fill :polyline :layer :live :stack :inverse)
  (:export :compare :display))

(in-package :t80-audition)

(defun db (power)
  (* 10d0 (log (max 1d-16 power) 10d0)))

(defun load-trace (input rate origin low high probe tail-ms)
  (multiple-value-bind (ir clock)
      (if (stringp input) (read-wave input) (values input rate))
    (unless (and (= clock rate) (vectorp ir) (not (stringp ir)) (<= 1 (length ir) 1048576))
      (error "Expected a mono impulse at ~D Hz" rate))
    (let* ((zero (or origin (nth-value 2 (signal-stats ir))))
           (n (ash 1 (integer-length (1- (max rate (length ir))))))
           (step (/ rate (float n 1d0))))
      (unless (and (integerp zero) (<= 0 zero)
                   (<= (+ zero (round (* rate tail-ms) 1000)) (length ir)))
        (error "Insufficient impulse after the specified origin"))
      ;; Mean squared transfer magnitude in each [f-0.5, f+0.5) Hz band.
      ;; No independent peak normalization or time shifting.
      (let* ((bins (fft (adjust-array (copy-seq ir) n :initial-element 0d0)))
             (power (loop for f from low to high
                          for i = (ceiling (- f .5d0) step)
                          for j = (ceiling (+ f .5d0) step)
                          collect (/ (loop for k from i below j sum (expt (abs (aref bins k)) 2))
                                     (- j i))))
             (total (reduce #'+ power)))
        (unless (> total (* (length power) 1d-16)) (error "No usable response in the comparison band"))
        (list :nfft n :power total :db (map 'vector #'db power) :origin zero
              :tail (getf (pulse:trial ir rate probe :origin zero :tail-ms tail-ms) :before-db))))))

(defun rms (errors)
  (sqrt (/ (loop for x across errors sum (* x x)) (length errors))))

(defun deviations (trace target offset)
  (map 'vector (lambda (x y) (- (+ x offset) y)) (getf trace :db) target))

(defun spread (rows key)
  (let ((curves (loop for row in rows collect (getf row key))))
    (apply #'map 'vector (lambda (&rest vs) (- (reduce #'max vs) (reduce #'min vs))) curves)))

(defun compare (sites &key (rate 48000) (low 20) (high 160) (target 0) reference
                            (probe 42) (tail-ms 200))
  "Compare (name A B [origin-A origin-B]) pairs. TARGET is dB or a function of Hz."
  (unless (and (listp sites) (<= 1 (length sites) 32)
               (integerp rate) (<= 8000 rate 192000)
               (integerp low) (integerp high) (integerp probe) (<= 15 low probe high 160)
               (< low high) (integerp tail-ms) (<= 25 tail-ms 500))
    (error "Expected 1-32 sites, 8-192 kHz, a band and probe in 15-160 Hz and a 25-500 ms tail"))
  (unless (or (null reference) (realp reference)) (error "Reference must be in dB"))
  (let* ((count (length sites))
         (shape (map 'vector (lambda (f) (if (functionp target) (funcall target f) target))
                     (loop for f from low to high collect f)))
         (area (loop for v across shape do
                 (unless (and (realp v) (<= -160 v 160)) (error "Invalid target in dB"))
                 sum (expt 10d0 (/ v 10d0))))
         (names nil)
         (pairs (loop for site in sites
                      for (name a b oa ob) = site do
                  (unless (<= 3 (length site) 5) (error "Expected a name, A, B and optional origins"))
                  (unless (and (stringp name) (<= 1 (length name) 24)
                               (every #'graphic-char-p name) (not (member name names :test #'equal)))
                    (error "Expected distinct site names of 1-24 characters"))
                  (push name names)
                  collect (list name (load-trace a rate oa low high probe tail-ms)
                                     (load-trace b rate ob low high probe tail-ms))))
         (pa (loop for pair in pairs sum (getf (second pair) :power)))
         (pb (loop for pair in pairs sum (getf (third pair) :power)))
         (offset (* 10d0 (log (/ pa pb) 10d0)))
         (base (or reference (* 10d0 (log (/ pa (* count area)) 10d0))))
         (curve (map 'vector (lambda (x) (+ base x)) shape))
         (rows (loop for (name a b) in pairs
                     for av = (deviations a curve 0)
                     for bv = (deviations b curve 0)
                     for mv = (deviations b curve offset)
                     collect (list :site name :a av :b bv :matched mv
                                   :rms-a (rms av) :rms-b (rms bv) :rms-matched (rms mv)
                                   :origin-a (getf a :origin) :origin-b (getf b :origin)
                                   :tail-a (getf a :tail) :tail-b (getf b :tail)))))
    (let ((nfft (getf (second (first pairs)) :nfft)))
      (loop for (name a b) in pairs do
        (unless (= nfft (getf a :nfft) (getf b :nfft))
          (error "Inconsistent FFT grid at ~A. Use the same export length for all WAVs" name))))
    (list :rate rate :low low :high high :target curve :offset offset
          :probe probe :tail-ms tail-ms :sites rows
          :spread-a (spread rows :a) :spread-b (spread rows :b))))

(defun reading (db)
  (if db (format nil "~,1F" db) "--"))

(defun display (report)
  "Select seats with up/down, frequency with left/right and raw B with M."
  (let* ((rows (getf report :sites)) (count (length rows))
         (low (getf report :low)) (high (getf report :high))
         (probe (getf report :probe)) (freq probe) (seat 0) (matched t)
         (sa (getf report :spread-a)) (sb (getf report :spread-b))
         (step (max 1 (ceiling (max (reduce #'max sa) (reduce #'max sb)) 2)))
         (span (max 1 (ceiling (loop for r in rows maximize
                                 (loop for key in '(:a :b :matched)
                                       maximize (reduce #'max (getf r key) :key #'abs)))
                               2))))
    (labels
        ((x (f) (+ 88d0 (* 956d0 (/ (log (/ f (float low 1d0))) (log (/ high (float low 1d0)))))))
         (y (v) (- 161d0 (/ (* 57d0 v) span)))
         (z (v) (- 429d0 (/ (* 44d0 v) step)))
         (path (values map-y)
           (loop for v across values for f from low collect (list (x f) (funcall map-y v))))
         (rule (at db)
           (scope-label 72 at db :align :right)
           (scope-line 88 at 1044 at (if (zerop db) 86 31)))
         (pair (a b map-y)
           (let ((pa (path a map-y)) (pb (path b map-y)))
             (scope-fill (append pa (reverse pb)) 255 .09)
             (polyline pa 148)
             (layer :width 1.5 (polyline pb 255))
             (layer :width 6
               (scope-dot (x freq) (second (nth (- freq low) pa)) 148)
               (scope-dot (x freq) (second (nth (- freq low) pb)) 255))))
         (paint ()
           (let* ((r (nth seat rows)) (a (getf r :a)) (b (getf r (if matched :matched :b)))
                  (i (- freq low)) (delta (map 'vector #'- b a)))
             (stack
              (scope :width 1080 :height 478 :name "audition"
                (scope-label 88 16 (format nil "ERROR   A ~A   B ~A dB" (reading (aref a i))
                                            (reading (aref b i))) :align :left :ink 255)
                (scope-label 1044 16 (format nil "RMS   A ~A   B ~A dB" (reading (getf r :rms-a))
                                              (reading (getf r (if matched :rms-matched :rms-b))))
                             :align :right)
                (loop for k from -2 to 2 do (rule (y (* span k)) (* span k)))
                (scope-line (x freq) 40 (x freq) 277 117)
                (pair a b #'y)
                (scope-label 1044 308
                             (format nil "TAIL ~D Hz   A ~A   B ~A dB" probe
                                     (reading (getf r :tail-a)) (reading (getf r :tail-b)))
                             :align :right)
                (if (> count 1)
                    (progn
                      (scope-label 88 308 (format nil "SPREAD   A ~A   B ~A dB"
                                                 (reading (aref sa i)) (reading (aref sb i)))
                                   :align :left :ink 255)
                      (loop for k from 0 to 2 do (rule (z (* k step)) (* k step)))
                      (scope-line (x freq) 339 (x freq) 429 117)
                      (pair sa sb #'z))
                    (let ((s (max 1 (ceiling (reduce #'max delta :key #'abs)))))
                      (scope-label 88 308 (format nil "B - A   ~A dB" (reading (aref delta i)))
                                   :align :left :ink 255)
                      (flet ((d (v) (- 385d0 (/ (* 44d0 v) s))))
                        (loop for k from -1 to 1 do (rule (d (* k s)) (* k s)))
                        (scope-line (x freq) 339 (x freq) 429 117)
                        (polyline (path delta #'d) 255))))
                (scope-label 42 457 "Hz" :align :right)
                (dolist (f (list* low high '(15 20 25 30 40 50 60 80 100 125 160)))
                  (when (<= low f high)
                    (scope-line (x f) 433 (x f) 439 155)
                    (scope-label (x f) 457 f))))
              (inverse (format nil " A/B  ~D/~D  ~A   ~D Hz   ~A   B trim ~A dB   TARGET ~A dB"
                               (1+ seat) count (getf r :site) freq (if matched "MATCH" "RAW")
                               (reading (if matched (getf report :offset) 0))
                               (reading (aref (getf report :target) i)))))))
         (receive (key u v part)
           (declare (ignore v))
           (case key
             (:up (setf seat (mod (1- seat) count)))
             (:down (setf seat (mod (1+ seat) count)))
             ((:left :wheel-down) (setf freq (max low (1- freq))))
             ((:right :wheel-up) (setf freq (min high (1+ freq))))
             (:click (when (equal part "audition")
                       (setf freq (min high (max low (round (* low (expt (/ high (float low 1d0))
                                                                         (/ (- u 88) 956d0)))))))))
             (:m (setf matched (not matched))))))
      (live #'paint #'receive))))

(in-package :cl-user)

(defun compare-room (sites &rest options)
  (audition:display (apply #'audition:compare sites options)))
