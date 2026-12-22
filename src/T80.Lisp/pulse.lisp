;;; A burst experiment in the linear domain. Sample zero and the measurement
;;; gain belong to the impulse. Neither changes when the trial filter moves.
(defpackage :t80-pulse
  (:nicknames :pulse)
  (:use :cl)
  (:import-from :cl-user :biquad :signal-stats :convolve :read-wave :fft
                :scope :scope-line :scope-dot :scope-label :scope-fill
                :layer :polyline :live :stack :inverse)
  (:export :burst :bell :flex-cut :transform :model :trial :fit :sweep :display))

(in-package :t80-pulse)

(defun check-frequency (rate hz)
  (unless (and (integerp rate) (plusp rate) (< 0 hz (/ rate 2)))
    (error "Expected an integer sample rate and a frequency below Nyquist")))

(defun burst (rate hz &optional (cycles 4))
  "Hann-windowed sine. The first sample beyond the vector is the trailing zero."
  (check-frequency rate hz)
  (unless (and (integerp cycles) (plusp cycles))
    (error "Expected a positive whole number of cycles"))
  (let ((n (round (* rate cycles) hz)))
    (unless (<= 3 n 1048576) (error "Burst length out of range"))
    (let ((v (make-array n)) (k (/ (* 2d0 pi) n)))
      (dotimes (i n v)
        (let ((phase (* k i)))
          (setf (aref v i) (* .5d0 (- 1d0 (cos phase)) (sin (* cycles phase)))))))))

;; Sections throughout are normalized to a0 = 1, with the feedback signs
;; already flipped for the miniDSP advanced biquad convention.
(defun section (b0 b1 b2 a0 a1 a2)
  (vector (/ b0 a0) (/ b1 a0) (/ b2 a0) (/ (- a1) a0) (/ (- a2) a0)))

(defun bell (rate hz db q)
  "Peaking EQ. DB is signed, Q is the RBJ peaking-filter Q."
  (check-frequency rate hz)
  (unless (plusp q) (error "Expected a positive Q"))
  (let* ((a (expt 10d0 (/ db 40d0)))
         (w (/ (* 2d0 pi hz) rate))
         (alpha (/ (sin w) (* 2 q))) (c (* -2d0 (cos w)))
         (b (* alpha a)) (d (/ alpha a)))
    (section (+ 1 b) c (- 1 b) (+ 1 d) c (- 1 d))))

(defun flex-cut (hz db q)
  "Return one 48 kHz miniDSP PEQ section as text. No file or device I/O."
  (unless (and (<= 15 hz 160) (<= -12 db 0) (<= 1 q 24))
    (error "Expected a 15-160 Hz cut of up to 12 dB and Q 1-24"))
  (apply #'format nil "biquad1,~%b0=~,16F,~%b1=~,16F,~%b2=~,16F,~%a1=~,16F,~%a2=~,16F~%"
         (coerce (bell 48000 hz db q) 'list)))

(defun box-polynomial (rate hz q)
  (check-frequency rate hz)
  (unless (plusp q) (error "Expected a positive Q"))
  (let* ((k (tan (/ (* pi hz) rate))) (kk (* k k)) (d (/ k q)))
    (list (+ 1 kk d) (* 2 (- kk 1)) (- (+ 1 kk) d))))

(defun transform (rate from-hz from-q to-hz to-q)
  "Sealed second-order box only. Unity at Nyquist. Check boost and excursion."
  (apply #'section (append (box-polynomial rate from-hz from-q)
                           (box-polynomial rate to-hz to-q))))

(defun model (&optional (rate 48000))
  "Synthetic box, low-pass crossover, two modes and a delayed reflection."
  (unless (and (integerp rate) (<= 8000 rate 192000)) (error "Model rate out of range"))
  (let ((ir (make-array (round rate 2) :initial-element 0d0))
        (k (tan (/ (* pi 96) rate))))
    (setf (aref ir 0) 1d0)
    (setf ir (biquad ir (apply #'section 1 -2 1 (box-polynomial rate 24 .75d0)))
          ir (biquad ir (apply #'section (* k k) (* 2 k k) (* k k)
                               (box-polynomial rate 96 .707d0))))
    (setf ir (biquad ir (bell rate 42 11 5.4d0))
          ir (biquad ir (bell rate 73 8 7.5d0)))
    (let ((lag (round (* rate .014d0))))
      (loop for i downfrom (1- (length ir)) to lag do
        (incf (aref ir i) (* .27d0 (aref ir (- i lag))))))
    (values ir rate)))

(defun level (ratio)
  (* 10d0 (log (max 1d-16 ratio) 10d0)))

(defun tail-db (samples start stop end)
  ;; Same gates for both traces. The denominator is that trace's energy
  ;; during the drive, so cutting the entire signal cannot improve the ratio.
  (let ((active (signal-stats samples :start start :end stop)))
    (when (plusp active)
      (level (/ (signal-stats samples :start stop :end end) active)))))

(defun probe (ir rate hz cycles origin tail-ms)
  (unless (and (integerp origin) (<= 0 origin) (< origin (length ir)))
    (error "Origin must be an index in the impulse"))
  (let* ((drive (burst rate hz cycles))
         (stop (+ origin (length drive))) (tail (round (* rate tail-ms) 1000))
         (end (+ stop tail)))
    (unless (and (plusp tail) (<= end 1048576)) (error "Tail interval out of range"))
    ;; A short IR implies zero response beyond its last sample. Pad the raw
    ;; output before filtering to let even a one-sample IR excite an IIR tail.
    (let* ((n (min (length ir) end))
           (response (convolve drive (subseq ir 0 n)))
           (raw (adjust-array response end :initial-element 0d0)))
      (list :rate rate :hz hz :origin origin :stop stop :end end :drive drive
            :raw raw :before-db (tail-db raw origin stop end)))))

(defun predict (record coefficients)
  (let* ((raw (getf record :raw))
         (after (if coefficients (biquad raw coefficients) raw))
         (start (getf record :origin)) (stop (getf record :stop))
         (active (signal-stats raw :start start :end stop)))
    (list* :filter coefficients :after after
           :active-db (when (plusp active)
                        (level (/ (signal-stats after :start start :end stop) active)))
           :after-db (tail-db after start stop (getf record :end)) record)))

(defun trial (ir rate hz &key filter (cycles 4) (origin 0) (tail-ms 200))
  "Return a plist with the drive, raw and filtered waveforms and energy ratios."
  (predict (probe ir rate hz cycles origin tail-ms) filter))

(defun fit (record &key (cuts '(-3 -6 -9 -12)) (widths '(2 4 6 8 12)))
  "Try a single cut at the burst frequency. Return dB, Q and predicted tail dB."
  (let ((best (getf record :before-db)) (db 0) (q 1))
    (unless best (error "No energy in the drive interval"))
    (dolist (gain cuts)
      (unless (<= -12 gain 0) (error "Expected a cut between -12 and 0 dB"))
      (dolist (width widths)
        (let* ((c (bell (getf record :rate) (getf record :hz) gain width))
               (score (tail-db (biquad (getf record :raw) c)
                               (getf record :origin) (getf record :stop) (getf record :end))))
          (when (and score (< score best))
            (setf best score db gain q width)))))
    (values db q best)))

(defun sweep (ir rate frequencies &rest options)
  "One (Hz raw-tail-dB filtered-tail-dB) row per burst. Keep the same filter."
  (map 'list (lambda (hz)
               (let ((r (apply #'trial ir rate hz options)))
                 (list hz (getf r :before-db) (getf r :after-db))))
       frequencies))

;; Spectrum of the unmodified IR, zero-padded for at least 1 Hz resolution.
;; The filter curve below is evaluated at precisely these same frequencies.
(defun band (ir rate)
  (let* ((size (ash 1 (integer-length (1- (max rate (length ir))))))
         (bins (fft (adjust-array (copy-seq ir) size :initial-element 0d0)))
         (step (/ rate (float size 1d0)))
         (points (loop for i from (ceiling 15 step) to (floor 160 step)
                       collect (list (* step i) (abs (aref bins i)))))
         (peak (reduce #'max points :key #'second)))
    (unless (plusp peak) (error "No bass response"))
    (loop for (hz mag) in points collect
      (list hz (level (expt (/ mag peak) 2))))))

(defun hz-x (hz) (+ 88d0 (* 968d0 (/ (log (/ hz 15d0)) (log (/ 160d0 15d0))))))
(defun x-hz (x) (round (* 15 (expt (/ 160d0 15d0) (/ (- x 88) 968d0)))))

(defun bell-db (hz rate center db q)
  ;; Squared magnitude of the same peaking section used by BELL.
  (let* ((w (/ (* 2d0 pi center) rate)) (x (/ (* 2d0 pi hz) rate))
         (a (expt 10d0 (/ db 20d0))) (d (expt (- (cos x) (cos w)) 2))
         (s (expt (/ (* (sin w) (sin x)) (* 2 q)) 2)))
    (level (/ (+ d (* s a)) (+ d (/ s a))))))

(defparameter *probes*
  '(15 16 17 18 19 20 21 22 23 24 25 26 27 28 29 30 31 32 33 34 35 36 37 38 39 40
    41 42 43 44 45 46 47 48 49 50 52 54 56 58 60 63 66 69 73 77 81 85 90 95 100 106
    112 118 125 132 140 150 160))

(defun ruler (hz center)
  (dolist (tick '(15 20 25 30 40 50 60 80 100 125 160))
    (let ((x (hz-x tick)))
      (scope-line x 472 x 478 150)
      (scope-label x 494 tick)))
  (scope-label 72 494 "Hz" :align :right)
  (scope-line (hz-x hz) 324 (hz-x hz) 473 101)
  (scope-line (- (hz-x center) 4) 318 (+ (hz-x center) 4) 318 255))

(defun draw-scan (rows hz center)
  ;; Only draw tested frequencies. Missing drive energy leaves a gap.
  (let* ((valid (loop for (f a b) in rows when (and a b) collect (list f a b)))
         (levels (loop for (f a b) in valid append (list a b)))
         (high (* 10 (ceiling (reduce #'max levels :initial-value 0) 10)))
         (step (* 5 (max 1 (ceiling (- high (reduce #'min levels :initial-value -10)) 15)))))
    (flet ((y (level) (+ 334d0 (* 45d0 (/ (- high level) step)))))
      (ruler hz center)
      (loop for k from 0 to 3 for tick = (- high (* k step)) do
        (scope-label 72 (y tick) tick :align :right)
        (scope-line 88 (y tick) 1056 (y tick) 34))
      (scope-label 16 334 "dB" :align :left)
      (loop for (f a b) in valid for u = (hz-x f) do
        (scope-line u (y a) u (y b) 113))
      (layer :width 5
        (loop for (f a b) in valid do (scope-dot (hz-x f) (y a) 121)))
      (layer :width 3
        (loop for (f a b) in valid do (scope-dot (hz-x f) (y b) 255))))))

(defun draw-band (points rate hz center db q)
  ;; Reserve the full cut range so the ordinate stays fixed during tuning.
  (let ((raw nil) (after nil)
        (step (max 10 (* 5 (ceiling (- 12 (reduce #'min points :key #'second)) 15)))))
    (flet ((y (level) (- 334 (* 45d0 (/ level step)))))
      (loop for i from 0 to 3 for tick = (- (* i step)) do
        (scope-label 72 (y tick) (format nil "~D" tick) :align :right)
        (scope-line 88 (y tick) 1056 (y tick) 34))
      (scope-label 16 334 "dB" :align :left)
      (ruler hz center)
      (loop for (f v) in points for x = (hz-x f) do
        (push (list x (y v)) raw)
        (push (list x (y (+ v (bell-db f rate center db q)))) after))
      (scope-fill (append raw (reverse after)) 255 .14)
      (polyline raw 137)
      (layer :width 1.5 (polyline after 255)))))

(defun reading (db)
  (cond ((null db) "--") ((<= db -160) "<-160") (t (format nil "~,1F" db))))

(defun draw-burst (r)
  (let* ((drive (getf r :drive)) (raw (getf r :raw)) (after (getf r :after))
         (start (getf r :origin)) (end (getf r :end)) (rate (getf r :rate))
         (span (- end start))
         (peak (max (nth-value 1 (signal-stats raw :start start))
                    (nth-value 1 (signal-stats after :start start))))
         (scale (if (plusp peak) (/ 49d0 peak) 0d0)))
    (labels ((x (n) (+ 88d0 (/ (* 968d0 n) span)))
             (trace-row (name y signal offset gain ink)
               (scope-label 72 y name :align :right :ink ink)
               (scope-line 88 y 1056 y 50)
               (polyline
                (loop for j from 0 to 1200 for i = (round (* j (1- span)) 1200)
                      for v = (if (< (+ offset i) (length signal)) (aref signal (+ offset i)) 0)
                      collect (list (x i) (- y (* v gain)))) ink)))
      (let ((stop (x (length drive))))
        (scope-line stop 8 stop 280 107)
        (scope-label (+ stop 8) 15 (format nil "+~D ms" (round (* 1000 (- end (getf r :stop))) rate)) :align :left))
      (scope-label 1056 15 (format nil "TAIL ~A -> ~A dB" (reading (getf r :before-db))
                                   (reading (getf r :after-db))) :align :right :ink 255)
      (scope-label 1056 51 (format nil "ACTIVE ~A dB" (reading (getf r :active-db))) :align :right)
      (scope-label 72 298 "ms" :align :right)
      (loop for ms from 0 by (if (> span (* .45d0 rate)) 100 50)
            for i = (* ms (/ rate 1000d0)) while (<= i span)
            do (scope-line (x i) 278 (x i) 283 135)
               (scope-label (x i) 298 ms))
      (trace-row "DRIVE" 34 drive 0 24d0 162)
      (trace-row "RAW" 110 raw start scale 182)
      (trace-row "EQ" 221 after start scale 255))))

(defun display (ir rate &key (hz 42) (cycles 4) (center hz) (db 0) (q 4)
                            (origin 0) (tail-ms 200) (label "IR"))
  "Explore a single parametric cut without changing the source impulse."
  (unless (and (integerp rate) (<= 8000 rate 192000) (integerp hz) (<= 15 hz 160)
               (integerp center) (<= 15 center 160) (<= -12 db 0) (<= 1 q 24)
               (integerp cycles) (<= 1 cycles 8) (<= 25 tail-ms 500))
    (error "Expected 8-192 kHz, 15-160 Hz, 1-8 cycles, 25-500 ms, -12..0 dB and Q 1-24"))
  (let ((data (band ir rate)) (scan nil) (record nil) (result nil) (bypass nil))
    (labels ((gain () (if bypass 0 db))
             (refresh (&optional changed)
               (when changed (setf scan nil))
               (setf result (predict record (unless (zerop (gain)) (bell rate center (gain) q)))))
             (tune (f)
               (let ((freq (min 160 (max 15 f))))
                 (setf record (probe ir rate freq cycles origin tail-ms) hz freq)
                 (refresh)))
             (paint ()
               (stack
                (scope :width 1080 :height 512 :name "pulse"
                  (draw-burst result)
                  (if scan (draw-scan scan hz center) (draw-band data rate hz center (gain) q)))
                (inverse (format nil " PULSE  ~A  ~D Hz x~D   ~A ~D Hz ~A dB Q~A   ~A   T0 ~,2F ms   ~D Hz"
                                 label hz cycles (if bypass "BYP" "EQ") center
                                 (cl-user::graph-number (gain)) (cl-user::graph-number q)
                                 (if scan "TAIL" "MAG") (* 1000d0 (/ origin rate)) rate))))
             (receive (key x y part)
               (case key
                 ((:left :wheel-down) (tune (1- hz)))
                 ((:right :wheel-up) (tune (1+ hz)))
                 (:click (when (and (equal part "pulse") (>= y 315)) (tune (x-hz x))))
                 (:d (setf scan (unless scan
                                  (sweep ir rate *probes* :filter (getf result :filter)
                                         :cycles cycles :origin origin :tail-ms tail-ms))))
                 (:b (setf bypass (not bypass)) (refresh t))
                 (:f (setf center hz) (refresh t))
                 (:a (multiple-value-setq (db q) (fit record))
                     (setf center hz bypass nil) (refresh t))
                 ((:up :down :pageup :pagedown)
                  (case key
                    (:up (setf db (min 0 (1+ db))))
                    (:down (setf db (max -12 (1- db))))
                    (:pageup (setf q (min 24 (1+ q))))
                    (:pagedown (setf q (max 1 (1- q)))))
                  (setf bypass nil) (refresh t)))))
      (tune hz)
      (live #'paint #'receive))))

(in-package :cl-user)

(defun pulse (&key file (hz 42) (cycles 4) (center hz) (db (if file 0 -6)) (q 4) origin (tail-ms 200))
  "Run a silent model or convolve a mono WAV impulse response with a burst."
  (multiple-value-bind (ir rate) (if file (read-wave file) (pulse:model))
    (pulse:display ir rate :hz hz :cycles cycles :center center :db db :q q
                   :origin (or origin (if file (nth-value 2 (signal-stats ir)) 0))
                   :tail-ms tail-ms :label (if file "IR" "SIM"))))
