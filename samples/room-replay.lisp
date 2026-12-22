;;; ROOM virtual bench. No endpoints, no hardware controls.
;;; Every recording includes the T80 probe and acoustic timing markers.
(in-package :cl-user)
(let ((*arguments* nil)) (load (beside-source "measure.lisp")))
(load (beside-source "room-signal.lisp"))
(load (beside-source "room-cal.lisp"))
(load (beside-source "room-setup.lisp"))

(defpackage :room-replay
  (:use :cl)
  (:import-from :cl-user :biquad :convolve :scope :scope-label :scope-line
                :layer :polyline :circle :stack :dim :inverse :live)
  (:export :experiment :display))
(in-package :room-replay)

;; One microphone. For each radiator specify direct arrival in ms, pressure,
;; acoustic roll-off, reflected arrivals (excess ms, signed pressure ratio),
;; driver colouration, and coupling in dB to four common room resonances.
;; These are synthetic transfer paths, not measurements of commercial drivers.
(defparameter *sources*
  '((:left  9.0d0 1.00d0 31 ((2.2d0 .14d0) (5.8d0 .17d0) (13.5d0 .10d0))
           ((122 -1 3)) (1 2 -1 2))
    (:right 9.5d0 .97d0 32 ((2.7d0 .16d0) (6.6d0 .19d0) (14.1d0 .12d0))
           ((144 1 4)) (-2 1 2 -1))
    (:sub1  5.7d0 .78d0 17 ((4.7d0 .41d0) (8.5d0 .34d0) (17.2d0 .22d0))
           ((29 5 3) (68 -6 4)) (9 -5 7 -4))
    (:sub2 12.6d0 .63d0 21 ((3.1d0 .32d0) (9.9d0 .47d0) (16.6d0 .29d0))
           ((24 -4 3) (54 5 4)) (5 10 -6 5))))
(defparameter *modes* '((34 12) (49 14) (65 10) (87 9)))

(defun section (hz high)
  ;; Second-order Butterworth, positive feedback convention. Two passes
  ;; realize the electrical LR24, independently of ROOM's complex prototype.
  (let* ((w (* 2d0 pi (/ hz 48000d0))) (c (cos w))
         (a (/ (sin w) (sqrt 2d0))) (d (+ 1 a))
         (b (/ (if high (+ 1 c) (- 1 c)) (* 2 d))))
    (vector b (* (if high -2 2) b) b (/ (* 2 c) d) (/ (- a 1) d))))

(defun render-path (source settings)
  "Forward model from physical control values only. No fitted spectra or IRs."
  (destructuring-bind (id arrival gain roll reflections voice coupling) source
    (let* ((sub (member id '(:sub1 :sub2)))
           (leg (if sub (getf settings id) '(0 0 1)))
           (xo (getf settings :crossover))
           (spec (getf xo (if sub :low :high)))
           (v (make-array 48000 :initial-element 0d0)))
      (unless (and (eq (first spec) :lr24) (zerop (getf settings :main-ms)))
        (error "The simulated processor uses LR24 and locked main timing"))
      (loop for (extra g) in (cons '(0 1) reflections)
            for level = (* g gain (third leg) (expt 10d0 (/ (second leg) 20d0))) do
        (multiple-value-bind (k fraction) (floor (* 48 (+ arrival extra (first leg))))
          (incf (aref v k) (* level (- 1 fraction)))
          (incf (aref v (1+ k)) (* level fraction))))
      (dotimes (i 2) (setf v (biquad v (section (second spec) (not sub)))))
      (when sub
        (loop for (hz db q) in (getf settings :shared-cuts) do
          (setf v (biquad v (pulse:bell 48000 hz db q)))))
      (setf v (biquad v (section roll t)))
      (loop for (hz db q) in voice do (setf v (biquad v (pulse:bell 48000 hz db q))))
      (loop for (hz q) in *modes* for db in coupling do
        (setf v (biquad v (pulse:bell 48000 hz db q))))
      v)))

(defun preset (settings)
  (loop for source in *sources* append (list (first source) (render-path source settings))))

(defun mix (bank paths)
  ;; Mono programme has -6.02 dB on each input. Bass management adds
  ;; those inputs before driving each sub, so the sub feed stays at unity.
  (let ((both (and (member :left paths) (member :right paths)))
        (ir (make-array 48000 :initial-element 0d0)))
    (dolist (key paths ir)
      (let ((s (getf bank key)) (factor (if (and both (member key '(:left :right))) .5d0 1d0)))
        (dotimes (i (length ir)) (incf (aref ir i) (* factor (aref s i))))))))

(defun recorder (sound)
  ;; A fresh deterministic microphone noise stream for each take.
  (let ((seed 12345) (serial 0))
    (lambda (bank paths ref)
      (let* ((response (mix bank paths))
             (mic (convolve (getf sound :probe) response))
             (marker (convolve (getf sound :marker) (getf bank ref)))
             (gain (+ 1d0 (* .002d0 (sin (incf serial))))))
        (dotimes (i (length mic))
          (setf seed (mod (* 16807 seed) 2147483647))
          (setf (aref mic i)
                (+ (* gain (+ (aref mic i) (aref marker i)))
                   (* 2d-5 (- (/ seed 1073741824d0) 1d0)))))
        (let ((result (room-signal:recover sound mic)))
          (values (getf result :ir) result mic))))))

(defun design (&optional (span 20) (focus :response))
  (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)
                  :mains :lock :span span :focus focus))

(defun save (directory name samples)
  (when directory
    (let ((file (concatenate 'string directory name)))
      (ensure-directories-exist file)
      (measure:write-wave file samples))))

(defun source-id (node)
  (ecase (getf node :out) (1 :left) (2 :right) (3 :sub1) (4 :sub2)))

(defun survey (record bank directory)
  (let* ((system (studio::defaults "simulation"))
         (data (loop for take in (studio:schedule system)
                     for result = (nth-value 1 (funcall record bank (mapcar #'source-id (getf take :active))
                                                        (source-id (getf take :ref)))) do
                       (save directory (getf take :file) (getf result :ir))
                     collect result)))
    (loop for name in '("fit-M1-L" "fit-M1-R") for i in '(0 5)
          for group = (subseq data i (+ i 5))
          collect (list* :marker-frame (getf (first group) :marker-frame)
                         (apply #'room:site name :fit (mapcar (lambda (r) (getf r :ir)) group))))))

(defun both-inputs (sites)
  ;; Only the simulator starts every recording on the same sample. Undo
  ;; the R survey's different marker origin, retaining physical flight time.
  ;; The L survey and LR replay both use the right speaker as their marker.
  (destructuring-bind (left right) sites
    (let ((ms (/ (- (getf right :marker-frame) (getf left :marker-frame)) 48d0)))
      (list :main (map 'vector (lambda (l r phase) (* .5d0 (+ l (* r phase))))
                       (getf left :main) (getf right :main)
                       (room::bins (lambda (f) (room::phase-at f ms))))
            :a (getf left :a) :b (getf left :b)))))

(defparameter *routes*
  '(("L" (:left :sub1 :sub2) :right)
    ("R" (:right :sub1 :sub2) :left)
    ("LR" (:left :right :sub1 :sub2) :right)))

(defun verify-preset (record bank name directory)
  ;; Record again, including an unseen coherent four-output stimulus.
  ;; The opposite survey references require an explicit clock conversion for LR.
  (loop for (side paths ref) in *routes* collect
    (multiple-value-bind (ir result mic) (funcall record bank paths ref)
      (declare (ignore result))
      (save directory (format nil "playback/~A-~A.wav" name side) ir)
      (when (equal side "LR") (save directory (format nil "mic/~A.wav" name) mic))
      (room::resolve-ir ir))))

(defun crossover-error (v target)
  (sqrt (/ (loop for f from 57 to 113 for i = (- f 20)
                 sum (/ (expt (- (room::db (aref v i)) (aref target i)) 2) f))
           (loop for f from 57 to 113 sum (/ 1d0 f)))))

(defun score (side original measured prediction target)
  (let* ((a (room::envelope original 160)) (b (room::envelope measured 160))
         (k (room::time-peak a))
         (err (map 'vector (lambda (x y) (- (room::db x) y)) measured target))
         (worst (position (reduce #'max err :key #'abs) err :key #'abs)))
    (list :side side :before original :after measured :prediction prediction
          :raw (room::rms-db original target) :rms (room::rms-db measured target)
          :delta (room::residual-db prediction measured)
          :max-gap (loop for x across prediction for y across measured
                         maximize (abs (- (room::db x) (room::db y))))
          :predicted (room::rms-db prediction target)
          :worst (+ 20 worst) :error (aref err worst)
          :old-cross (crossover-error original target) :cross (crossover-error measured target)
          :early (room::tail-level a k) :late (room::tail-level b k))))

(defun pressure-losses (bank)
  ;; Verification only. All four forward paths share the simulator clock.
  ;; Never combine survey L and R, which use opposite acoustic references.
  (let* ((l (room::resolve-ir (getf bank :left))) (r (room::resolve-ir (getf bank :right)))
         (a (room::resolve-ir (getf bank :sub1))) (b (room::resolve-ir (getf bank :sub2))))
    (flet ((half (v) (map 'vector (lambda (x) (* .5d0 x)) v)))
      (list (room::cancellation-curves l a b 160)
            (room::cancellation-curves r a b 160)
            (room::cancellation-curves (half l) a b 160 (half r))))))

(defun experiment (&optional directory)
  "One seat. Train on separate L and R sets. Verify on fresh L, R and LR takes."
  (when directory
    (setf directory (concatenate 'string (string-right-trim "/\\" directory) "/"))
    (when (probe-file directory) (error "Supply a new simulation folder")))
  (let* ((sound (room-signal:stimulus))
         (record (recorder sound))
         (baseline (room:retune (room:plan) (design)))
         (bank (preset (room:settings baseline)))
         (sites (survey record bank directory))
         (lab (room:prepare sites :simulated t))
         (routes (append sites (list (both-inputs sites))))
         (target (getf lab :target))
         (plans (list (list "Original" baseline)
                      (list "Fixed" (room:fit lab :design (design 0)))
                      (list "Response" (room:fit lab :design (design)))
                      (list "Settling" (room:fit lab :design (design 20 :decay)))
                      (list "Crossover" (room:fit lab :design (design 20 :blend)))
                      (list "Summation" (room:fit lab :design (design 20 :summation)))))
         (before (verify-preset record bank "Original" directory))
         (trials
           (loop for (name plan) in plans
                 for settings = (room:settings plan)
                 for outputs = (if (eq plan baseline) bank (preset settings))
                 for after = (if (eq plan baseline) before
                                  (verify-preset record outputs name directory))
                 for predictions = (mapcar (lambda (s) (room:predict s plan)) routes)
                 collect (list :name name :plan plan :settings settings :losses (pressure-losses outputs)
                               :rows (loop for (side) in *routes* for a in before for b in after
                                           for v in predictions collect (score side a b v target)))))
         (check (room::resolve-ir (funcall record bank (second (third *routes*)) :right))))
    (list :lab lab :trials trials :repeat (room::residual-db check (third before)))))

(defun report (run)
  (let ((lab (getf run :lab)))
    (format t "SIM   20..160 Hz   ref ~,3F dB   LR repeat ~,2F dB~%" (getf lab :reference-db) (getf run :repeat))
    (dolist (site (getf lab :sites))
      (format t "~A  closure ~,2F dB   repeat ~,2F dB~%" (getf site :name)
              (getf site :closure-db) (getf site :repeat-db)))
    (dolist (trial (getf run :trials))
      (let* ((p (getf trial :plan)) (s (getf trial :settings)))
        (format t "~A   HP ~D   LP ~D   ~A   ~A   cuts ~A~%" (getf trial :name)
                (getf p :hp) (getf p :lp) (room::leg-text "S1" (getf s :sub1))
                (room::leg-text "S2" (getf s :sub2)) (getf s :shared-cuts))
        (loop for r in (getf trial :rows) for loss in (getf trial :losses) do
          (format t " ~2A  RMS ~,3F   57..113 ~,3F   tail ~,2F   worst ~,2F at ~D Hz"
                  (getf r :side) (getf r :rms) (getf r :cross)
                  (getf r :late) (getf r :error) (getf r :worst))
          (format t "   cancellation ~,3F dB" (getf loss :mean-db))
          (format t "   predicted ~,3F   residual ~,2F dB   max gap ~,3F dB"
                  (getf r :predicted) (getf r :delta) (getf r :max-gap))
          (terpri))))))


(defun plot (run index side hz vectors)
  (let* ((lab (getf run :lab)) (sites (getf lab :sites))
         (trial (nth index (getf run :trials))) (rows (getf trial :rows))
         (p (getf trial :plan)) (r (nth side rows)) (base (getf lab :reference-db))
         (target (getf lab :target)) (i (- hz 20))
         (a (getf r :before)) (b (getf r :after))
         (paths (list (list "L" (getf (first sites) :main) 229)
                      (list "R" (getf (second sites) :main) 143)
                      (list "S1" (getf (first sites) :a) 203)
                      (list "S2" (getf (first sites) :b) 122))))
    (labels ((x (f) (+ 60 (* 690 (/ (log (/ f 20d0)) (log 8d0)))))
             (top (v j) (- 161 (* 8 (max -15 (min 15 (- (room::db v) (aref target j)))))))
             (bottom (v j) (declare (ignore j))
               (- 394 (* 3.2d0 (max -30 (min 15 (- (room::db v) base))))))
             (curve (v scale ink)
               (polyline (loop for value across v for j from 0
                               collect (list (x (+ j 20)) (funcall scale value j))) ink))
             (item (y title value &optional (ink 214))
               (scope-label 794 y title :align :left :ink ink)
               (scope-label 1130 y value :align :right :ink ink)))
      (scope-label 60 15 (format nil "~A    ~D Hz    ERROR FROM TARGET" (getf r :side) hz)
                   :align :left :ink 245)
      (scope-label 750 15
        (format nil "BEFORE ~,1F    REPLAY ~,1F dB"
                (- (room::db (aref a i)) (aref target i)) (- (room::db (aref b i)) (aref target i)))
        :align :right :ink 245)
      (loop for d from -15 to 15 by 5 for y = (- 161 (* 8 d)) do
        (scope-label 47 y d :align :right)
        (scope-line 60 y 750 y (if (zerop d) 108 34)))
      (dolist (f '(20 25 32 40 50 63 80 100 125 160))
        (scope-label (x f) 308 f)
        (scope-line (x f) 281 (x f) 287 148))
      (scope-line (x hz) 41 (x hz) 281 121)
      (curve a #'top 123)
      (layer :width 1.65 (curve b #'top 255))
      (circle (list (x hz) (top (aref b i) i)) 4 255)
      (if vectors
          (room::cancellation-view (nth side (getf trial :losses)) hz 60 750 346 490)
          (progn
            (loop for d from -30 to 15 by 15 for y = (- 394 (* 3.2d0 d)) do
              (scope-label 47 y d :align :right) (scope-line 60 y 750 y 34))
            (scope-line (x hz) 346 (x hz) 490 121)
            (loop for (name v ink) in paths for x0 from 60 by 172 do
              (curve v #'bottom ink)
              (scope-label x0 509 (format nil "~A  ~,1F dB" name (- (room::db (aref v i)) base))
                           :align :left :ink ink))))
      (item 15 "RMS   20-160 Hz" "BEFORE   REPLAY")
      (loop for row in rows for j from 0 for cy from 51 by 31
            for ink = (if (= side j) 255 145) do
        (when (= side j) (scope-line 782 (- cy 8) 782 (+ cy 8) ink))
        (item cy (nth j '("Left" "Right" "Both")) (format nil "~5,2F    ~5,2F" (getf row :raw) (getf row :rms)) ink))
      (item 151 "RMS   57-113 Hz" (format nil "~5,2F    ~5,2F" (getf r :old-cross) (getf r :cross)))
      (item 181 "Late / early" (format nil "~6,2F   ~6,2F" (getf r :early) (getf r :late)))
      (item 211 "Largest error" (format nil "~,1F dB   ~D Hz" (getf r :error) (getf r :worst)))
      (if vectors
          (item 241 "Cancellation" (format nil "~5,2F    ~5,2F"
                                (getf (nth side (getf (first (getf run :trials)) :losses)) :mean-db)
                                (getf (nth side (getf trial :losses)) :mean-db)))
          (item 241 "Prediction" (format nil "~,2F dB RMS" (getf r :predicted))))
      (item 279 "Main HP     LR24" (format nil "~D Hz   LOCK" (getf p :hp)))
      (item 310 "Sub LP      LR24" (format nil "~D Hz" (getf p :lp)))
      (if vectors
          (room::cancellation-table (nth side (getf (first (getf run :trials)) :losses))
                                    (nth side (getf trial :losses)) hz 353 (= side 2))
          (progn
            (loop for leg in (list (getf p :a) (getf p :b)) for j from 1 for cy from 355 by 31 do
              (item cy (format nil "Sub ~D" j)
                    (format nil "~,2F ms   ~D dB   ~A" (float (first leg) 1d0) (second leg)
                            (if (minusp (third leg)) "INV" " + "))))
            (loop for (f gain q) in (getf p :cuts) for cy from 429 by 25 do
              (item cy "Both subs" (format nil "~D Hz   ~D dB   Q ~D" f gain q) 174)))))))

(defun display (run)
  (let ((index 2) (side 2) (hz 34) (vectors nil) (paths nil) (focus nil)
        (lab (getf run :lab)) (series nil) (source-row nil))
    (labels ((responses (trial)
               (let ((r (nth side (getf trial :rows))))
                 (unless (eq source-row r)
                   (let ((site (nth (if (= side 1) 1 0) (getf lab :sites))))
                     (setf series (room::path-series lab site (getf trial :plan) (getf r :before)
                                                      (getf r :prediction) (getf r :after))
                           source-row r)))
                 (room::path-view series hz (nth side '("L + S1 + S2" "R + S1 + S2" "(L+R)/2 + S1+S2")) focus)))
             (controls ()
               (loop for name in '("Left" "Right" "Both") for j from 0 for x from 94 by 98 do
                 (scope-label x 535 name :ink (if (= j side) 255 126)))
               (scope-label 458 535 (if paths "F Overview" "F Paths") :ink 208)
               (scope-label 630 535 "V Cancellation" :ink (if (and vectors (not paths)) 255 179))
               (loop for name in '("1 Fix" "2 Fit" "3 Tail" "4 XO" "5 Sum")
                     for j from 1 for cx from 780 by 82 do
                 (scope-label cx 535 name :ink (if (= j index) 255 126))))
             (paint ()
               (let* ((trial (nth index (getf run :trials))) (p (getf trial :plan)))
                 (stack (scope :width 1152 :height 552 :name "room-replay"
                          (if paths (responses trial) (plot run index side hz vectors))
                          (controls))
                        (dim (cond (paths (format nil " ~A   ~A   HP ~D  LP ~D Hz   ~D PEQ"
                                                  (room::leg-text "S1" (getf p :a))
                                                  (room::leg-text "S2" (getf p :b))
                                                  (getf p :hp) (getf p :lp) (length (getf p :cuts))))
                                   (vectors " CANCELLATION   Forward model   dB below aligned pressure")
                                   (t " ISOLATED OUTPUTS   Original preset   dB relative to REF")))
                        (inverse (format nil " ROOM   SIM   ~A~A   ~A   ~D Hz   REF ~,2F dB   LR repeat ~,1F dB"
                                  (if paths "PATHS   " "") (string-upcase (getf trial :name))
                                  (nth side '("L" "R" "L + R")) hz (getf lab :reference-db)
                                  (getf run :repeat))))))
             (choose (n) (setf index n) (when (= n 5) (setf vectors t)))
             (receive (key x y part)
               (case key
                 ((:d1 :1) (choose 1)) ((:d2 :2) (choose 2)) ((:d3 :3) (choose 3))
                 ((:d4 :4) (choose 4)) ((:d5 :5) (choose 5))
                 (:f (setf paths (not paths) focus nil))
                 (:v (setf vectors (or paths (not vectors)) paths nil))
                 (:up (setf side (mod (1- side) 3))) (:down (setf side (mod (1+ side) 3)))
                 ((:left :wheel-down) (setf hz (max 20 (1- hz))))
                 ((:right :wheel-up) (setf hz (min 160 (1+ hz))))
                 (:click
                  (when (equal part "room-replay")
                    (cond ((>= y 523)
                           (cond ((< x 340) (setf side (max 0 (min 2 (floor (- x 45) 98)))))
                                 ((< x 554) (receive :f x y part))
                                 ((< x 739) (receive :v x y part))
                                 (t (choose (min 5 (1+ (floor (- x 739) 82)))))))
                          (paths
                           (cond ((<= 62 x 780) (setf hz (round (* 20 (expt 8d0 (/ (- x 62) 718d0))))))
                                 ((>= x 794) (setf focus (room::path-pick series focus y)))))
                          ((and (<= 60 x 750) (>= y 500)) (receive :v x y part))
                          ((<= 60 x 750) (setf hz (round (* 20 (expt 8d0 (/ (- x 60) 690d0))))))
                          ((and (>= x 778) (<= 36 y 128)) (setf side (floor (- y 36) 31)))))))))
      (live #'paint #'receive))))
(in-package :cl-user)
(if *arguments*
    (let* ((dir (first *arguments*))
           (run (room-replay:experiment dir))
           (file (concatenate 'string (string-right-trim "/\\" dir) "/report.txt")))
      (with-open-file (*standard-output* file :direction :output :if-exists :error :if-does-not-exist :create)
        (room-replay::report run))
      (room-replay::report run))
    (room-replay:display (room-replay:experiment)))
