;;; One bass take. All times are in 48 kHz frames. The acoustic reference
;;; travels via the opposite tweeter and stays fixed between programme mutes.
(defpackage :room-signal
  (:use :cl)
  (:import-from :cl-user :convolve :signal-stats :fft :ifft)
  (:export :stimulus :recover :check-signal))

(in-package :room-signal)

(defconstant +rate+ 48000)
(defconstant +first+ 14400)
(defconstant +last+ 307200)
(defconstant +start+ 57600)
(defconstant +sweep+ 192000)
(defconstant +frames+ 326400)
(defconstant +fft+ 262144)
(defconstant +check-sweep+ 72000)

(defun stimulus (&key (level -42) check)
  "Separate programme and reference streams. This function has no device I/O."
  (unless (and (realp level) (<= -60 level -30))
    (error "Expected a level from -60 to -30 dBFS"))
  ;; Keep the same timing chirps, quiet window, guard time and output
  ;; level for the shorter path check. Only the sweep rate changes.
  (let* ((sweep (if check +check-sweep+ +sweep+))
         (last (+ (- +last+ +sweep+) sweep))
         (frames (+ (- +frames+ +sweep+) sweep))
         (gain (expt 10d0 (/ level 20d0)))
         (probe (make-array frames :initial-element 0d0))
         (marker (make-array frames :initial-element 0d0))
         (ref (measure::chirp))
         (scale (/ gain (nth-value 1 (signal-stats ref))))
         (k (/ (log (/ 210d0 16d0)) sweep))
         (a (/ (* 2 pi 16d0) (* +rate+ k))))
    ;; Identical spectra limit the sensitivity of the clock estimate to room
    ;; colouration. Reversed sign distinguishes the end from another start.
    (dotimes (i (length ref))
      (let ((v (* scale (aref ref i))))
        (setf (aref marker (+ +first+ i)) v
              (aref marker (+ last i)) (- v))))
    (dotimes (i sweep)
      (let* ((edge (min 1d0 (/ i 4800d0) (/ (- sweep 1 i) 4800d0)))
             (fade (* .5d0 (- 1d0 (cos (* pi edge))))))
        (setf (aref probe (+ +start+ i))
              (* gain fade (sin (* a (- (exp (* k i)) 1d0)))))))
    (list :probe probe :marker marker :level level)))

(defun locate (mic ref lo hi)
  ;; Restrict the search to one end of the record. Only complete placements
  ;; contribute. Fit the top three samples of the signed correlation peak.
  (let* ((n (length ref))
         (c (convolve (subseq mic lo hi) (reverse ref))))
    (multiple-value-bind (energy peak k) (signal-stats c :start (1- n) :end (- hi lo))
      (declare (ignore energy))
      (unless (plusp peak) (error "Missing timing reference"))
      (let* ((at (+ lo (- k (1- n))))
             (y (aref c k)) (l (aref c (1- k))) (r (aref c (1+ k)))
             (curve (- (+ l r) (* 2 y)))
             (offset (if (zerop curve) 0d0 (/ (- l r) (* 2 curve))))
             (power (signal-stats mic :start at :end (+ at n)))
             (match (/ peak (sqrt (* (signal-stats ref) (max 1d-30 power))))))
        (unless (>= match .15d0) (error "Weak timing reference"))
        (list (+ at offset) match y)))))

(defun synchronize (mic frames last)
  (let* ((n (length mic)) (ref (measure::chirp))
         (a (locate mic ref 0 (- n (- frames +start+))))
         (b (locate mic ref (- last 12000) n))
         (ratio (/ (- (first b) (first a)) (float (- last +first+) 1d0))))
    (unless (<= -2d0 (/ (third b) (third a)) -.5d0)
      (error "Timing reference level or polarity changed"))
    (unless (<= .9995d0 ratio 1.0005d0) (error "Inconsistent timing references"))
    ;; Anchor at the centre of the first chirp, not the programme arrival.
    (let ((zero (- (+ (first a) (/ (length ref) 2))
                   (* ratio (+ +first+ (/ (length ref) 2))))))
      (unless (and (>= zero -1000) (<= (+ zero (* ratio frames)) (+ n 1000)))
        (error "Incomplete take"))
      (values zero ratio (min (second a) (second b))))))

(defun resample (mic zero ratio sweep)
  ;; At 210 Hz the worst case loss from linear interpolation is <0.001 dB.
  ;; Start 250 ms before the sweep so a main closer than the reference can
  ;; arrive at a negative relative time. Preserve one second for decay.
  (let ((v (make-array +fft+ :initial-element 0d0))
        (start (+ zero (* ratio (- +start+ 12000)))))
    (dotimes (i (+ 12000 sweep +rate+) v)
      (multiple-value-bind (k fraction) (floor (+ start (* i ratio)))
        (let ((x (aref mic k)))
          (setf (aref v i) (+ x (* fraction (- (aref mic (1+ k)) x)))))))))

(defun band-power (bins count)
  ;; Positive-frequency contribution to mean square over COUNT unpadded samples.
  (let* ((n (length bins)) (step (/ +rate+ n)))
    (/ (loop for i from (ceiling 20 step) to (floor 160 step)
             sum (expt (abs (aref bins i)) 2))
       (* n count))))

(defun skirt (hz)
  (cond ((<= hz 16) 0d0)
        ((< hz 20) (* .5d0 (- 1d0 (cos (* pi (/ (- hz 16) 4))))))
        ((<= hz 160) 1d0)
        ((< hz 205) (* .5d0 (+ 1d0 (cos (* pi (/ (- hz 160) 45))))))
        (t 0d0)))

(defun impulse (probe y sweep)
  (let* ((drive (subseq probe +start+ (+ +start+ sweep)))
         (x (fft (adjust-array drive +fft+ :initial-element 0d0)))
         (h (make-array +fft+ :initial-element 0d0))
         (limit (floor (* 205 +fft+) +rate+))
         (power (loop for i from 0 to limit maximize (expt (abs (aref x i)) 2)))
         (floor-power (* 1d-8 power)))
    (unless (plusp power) (error "Missing bass probe"))
    (loop for i from 1 to limit
          for hz = (/ (* i 48000d0) +fft+)
          for z = (aref x i)
          for gain = (/ (skirt hz) (+ (expt (abs z) 2) floor-power))
          for value = (* (aref y i) (conjugate z) gain)
          do (setf (aref h i) value (aref h (- +fft+ i)) (conjugate value)))
    ;; A loud unrelated sound during a quiet-room sweep can satisfy the
    ;; pre-roll SNR gate. An actual transfer should put most deconvolved
    ;; energy inside the retained interval. Parseval includes both mirrors.
    (let* ((ir (map 'vector #'realpart (subseq (ifft h) 0 60000)))
           (total (* (/ 2d0 +fft+)
                     (loop for i from 1 to limit sum (expt (abs (aref h i)) 2)))))
      ;; A stationary tone can put most of a short pilot inside the
      ;; 1.25 s recording window. Keep the 250 ms lead and limit the
      ;; check window to half the drive duration, including that lead.
      (unless (> (signal-stats ir :end (min (length ir) (floor sweep 2))) (* .6d0 total))
        (error "Bass response too long or unrelated to sweep"))
      ir)))

(defun analyze (stimulus mic sweep)
  (let* ((frames (+ (- +frames+ +sweep+) sweep))
         (last (+ (- +last+ +sweep+) sweep)))
    (unless (and (= frames (length (getf stimulus :probe)) (length (getf stimulus :marker)))
                 (vectorp mic) (<= (- frames 1000) (length mic) (+ frames (* 3 +rate+))))
      (error "Expected one complete 48 kHz take"))
    (let ((peak (nth-value 1 (signal-stats mic))))
      (unless (plusp peak) (error "Silent microphone"))
      (unless (< peak .99d0) (error "Microphone overloaded"))
      (multiple-value-bind (zero ratio match) (synchronize mic frames last)
        (let* ((start (round (+ zero (* ratio 1200))))
               (noise (band-power (fft (subseq mic start (+ start 12000))) 12000))
               (y (fft (resample mic zero ratio sweep)))
               (measured (band-power y sweep))
               (snr (* 10d0 (log (max 1d-12 (- (/ measured (max noise 1d-24)) 1)) 10d0))))
          (unless (and (> measured 1d-18) (>= snr 15))
            (if (plusp snr)
                (error "Weak or noisy bass sweep (~,1F dB, need 15 dB)" snr)
                (error "Weak or noisy bass sweep")))
          (list :ir (impulse (getf stimulus :probe) y sweep) :marker-frame zero
                :ppm (* 1d6 (- ratio 1d0)) :snr-db snr :peak peak :match match))))))

(defun recover (stimulus mic)
  "Return a 20..160 Hz impulse relative to the reference, with t=0 at 12000."
  (analyze stimulus mic +sweep+))

(defun check-signal (stimulus mic)
  "Use the same acceptance tests, but never offer the pilot as a measurement."
  (let ((r (analyze stimulus mic +check-sweep+)))
    (list :snr-db (getf r :snr-db) :peak (getf r :peak) :match (getf r :match))))

(in-package :cl-user)
