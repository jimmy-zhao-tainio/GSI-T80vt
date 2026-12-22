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
           ((24 -4 3) (54 5 4)) (5 10 -6 5))
    (:sub3  7.8d0 .57d0 19 ((5.1d0 .22d0) (9.3d0 .37d0) (13.8d0 .24d0))
           ((39 4 5) (78 -5 3)) (-4 7 3 -5))
    (:sub4 10.4d0 .52d0 22 ((2.3d0 .34d0) (6.6d0 .23d0) (19.8d0 .42d0))
           ((32 -4 3) (58 3 6)) (6 -3 -5 6))
    (:sub5 15.1d0 .45d0 20 ((3.8d0 .32d0) (8.1d0 .28d0) (18.2d0 .26d0))
           ((43 4 3) (72 -4 4)) (-6 3 6 2))
    (:sub6  6.9d0 .62d0 18 ((4.4d0 .28d0) (7.2d0 .41d0) (14.3d0 .17d0))
           ((27 3 5) (63 -4 3)) (4 -6 -3 8))))
(defparameter *modes* '((34 12) (49 14) (65 10) (87 9)))

(defun section (hz high)
  ;; Second-order Butterworth, positive feedback convention. Two passes
  ;; realize the electrical LR24, independently of ROOM's complex prototype.
  (let* ((w (* 2d0 pi (/ hz 48000d0))) (c (cos w))
         (a (/ (sin w) (sqrt 2d0))) (d (+ 1 a))
         (b (/ (if high (+ 1 c) (- 1 c)) (* 2 d))))
    (vector b (* (if high -2 2) b) b (/ (* 2 c) d) (/ (- a 1) d))))

(defun local-section (filter)
  (ecase (first filter)
    (:peak (apply #'pulse:bell 48000 (rest filter)))
    (:ap
     ;; An allpass reverses the denominator to form its numerator.
     (destructuring-bind (hz q) (rest filter)
       (let* ((w (* 2d0 pi (/ hz 48000d0))) (alpha (/ (sin w) (* 2 q)))
              (c (/ (* 2d0 (cos w)) (+ 1 alpha))) (a (/ (- 1 alpha) (+ 1 alpha))))
         (vector a (- c) 1d0 c (- a)))))))

(defun render-path (source settings correction &optional filters)
  "Forward model from physical control values only. No fitted spectra or IRs."
  (destructuring-bind (id arrival gain roll reflections voice coupling) source
    (declare (ignore id))
    (let* ((sub (not (null correction)))
           (leg (or correction '(0 0 1)))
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
          (setf v (biquad v (pulse:bell 48000 hz db q))))
        (dolist (filter filters) (setf v (biquad v (local-section filter)))))
      (setf v (biquad v (section roll t)))
      (loop for (hz db q) in voice do (setf v (biquad v (pulse:bell 48000 hz db q))))
      (loop for (hz q) in *modes* for db in coupling do
        (setf v (biquad v (pulse:bell 48000 hz db q))))
      v)))

(defun preset (settings)
  ;; Two unchanged main channels followed by one correction per sub.
  (loop with filters = (getf settings :filters)
        for source in *sources* for leg in (list* nil nil (getf settings :subs))
        append (list (first source) (render-path source settings leg (and leg (pop filters))))))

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
  ;; The bench uses Setup's default output order, starting at output 1.
  (first (nth (1- (getf node :out)) *sources*)))

(defun survey (record bank directory n)
  (let ((system (studio::defaults "simulation")))
    (setf (getf system :subs) n)
    (let ((takes (studio:schedule system)))
      (loop for m in (studio::mains system)
            for name = (format nil "fit-M1-~A" (getf m :id))
            for data = (loop for take in takes when (eq m (getf take :main)) collect
                         (multiple-value-bind (ir result)
                             (funcall record bank (mapcar #'source-id (getf take :active))
                                      (source-id (getf take :ref)))
                           (save directory (getf take :file) ir)
                           (cons (getf take :tag) result)))
            collect (flet ((take (tag) (cdr (assoc tag data :test #'equal))))
                      (list* :marker-frame (getf (take "main") :marker-frame)
                             (room:site-set name :fit (getf (take "main") :ir)
                               (loop for i from 1 to n collect (getf (take (format nil "sub~D" i)) :ir))
                               (getf (take "sum") :ir) (getf (take "repeat") :ir))))))))

(defun both-inputs (sites)
  ;; Only the simulator starts every recording on the same sample. Undo
  ;; the R survey's different marker origin, retaining physical flight time.
  ;; The L survey and LR replay both use the right speaker as their marker.
  (destructuring-bind (left right) sites
    (let ((ms (/ (- (getf right :marker-frame) (getf left :marker-frame)) 48d0)))
      (list :main (map 'vector (lambda (l r phase) (* .5d0 (+ l (* r phase))))
                       (getf left :main) (getf right :main)
                       (room::bins (lambda (f) (room::phase-at f ms))))
            :subs (getf left :subs)))))

(defun verify-preset (record bank name directory routes)
  ;; Record again, including an unseen coherent all-output stimulus.
  ;; The opposite survey references require an explicit clock conversion for LR.
  (loop for (side paths ref) in routes collect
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

(defun pressure-losses (bank ids)
  ;; Verification only. All forward paths share the simulator clock.
  ;; Never combine survey L and R, which use opposite acoustic references.
  (let* ((l (room::resolve-ir (getf bank :left))) (r (room::resolve-ir (getf bank :right)))
         (subs (loop for id in ids collect (room::resolve-ir (getf bank id)))))
    (flet ((half (v) (map 'vector (lambda (x) (* .5d0 x)) v)))
      (list (room::group-cancellation l subs 160)
            (room::group-cancellation r subs 160)
            (room::group-cancellation (half l) subs 160 (half r))))))

(defun experiment (&optional directory (n 2))
  "One seat and N subs. Fit separate L and R sets. Verify on fresh L, R and LR takes."
  (unless (and (integerp n) (<= 1 n (- (length *sources*) 2)))
    (error "Use 1..6 subwoofers for stereo simulation"))
  (when directory
    (setf directory (concatenate 'string (string-right-trim "/\\" directory) "/"))
    (when (probe-file directory) (error "Supply a new simulation folder")))
  (let* ((sound (room-signal:stimulus))
         (record (recorder sound))
         (baseline (room:retune (room::flat-plan n) (design)))
         (bank (preset (room:settings baseline)))
         (sites (survey record bank directory n))
         (lab (room:prepare sites :simulated t))
         (models (append sites (list (both-inputs sites))))
         (ids (mapcar #'first (subseq *sources* 2 (+ 2 n))))
         (routes (list (list "L" (cons :left ids) :right)
                       (list "R" (cons :right ids) :left)
                       (list "LR" (list* :left :right ids) :right)))
         (target (getf lab :target))
         (plans (list (list "Original" baseline)
                      (list "Fixed" (room:fit lab :design (design 0)))
                      (list "Response" (room:fit lab :design (design)))
                      (list "Settling" (room:fit lab :design (design 20 :decay)))
                      (list "Crossover" (room:fit lab :design (design 20 :blend)))
                      (list "Summation" (room:fit lab :design (design 20 :summation)))))
         (before (verify-preset record bank "Original" directory routes))
         (trials
           (loop for (name plan) in plans
                 for settings = (room:settings plan)
                 for outputs = (if (eq plan baseline) bank (preset settings))
                 for after = (if (eq plan baseline) before
                                  (verify-preset record outputs name directory routes))
                 for predictions = (mapcar (lambda (s) (room:predict s plan)) models)
                 collect (list :name name :plan plan :settings settings :losses (pressure-losses outputs ids)
                               :rows (loop for (side) in routes for a in before for b in after
                                           for v in predictions collect (score side a b v target)))))
         (check (room::resolve-ir (funcall record bank (second (third routes)) :right))))
    (list :lab lab :trials trials :count n :repeat (room::residual-db check (third before)))))

(defun eq-number (x)
  (if (integerp x) (format nil "~D" x) (format nil "~F" (float x 1d0))))

(defun eq-type (filter)
  (ecase (first filter) (:ap "AP") (:peak "PK")))

(defun eq-summary (p)
  (let ((shared (length (getf p :cuts)))
        (local (loop for sections in (getf p :filters) sum (length sections))))
    (if (zerop local) (format nil "~D PEQ" shared)
        (format nil "~D shared   ~D local" shared local))))

(defun report (run)
  (let ((lab (getf run :lab)))
    (format t "SIM   20..160 Hz   ref ~,3F dB   LR repeat ~,2F dB~%" (getf lab :reference-db) (getf run :repeat))
    (dolist (site (getf lab :sites))
      (format t "~A  closure ~,2F dB   repeat ~,2F dB~%" (getf site :name)
              (getf site :closure-db) (getf site :repeat-db)))
    (dolist (trial (getf run :trials))
      (let* ((p (getf trial :plan)) (s (getf trial :settings)))
        (format t "~A   HP ~D   LP ~D" (getf trial :name) (getf p :hp) (getf p :lp))
        (loop for leg in (getf s :subs) for j from 1 do
          (format t "   ~A" (room::leg-text (format nil "S~D" j) leg)))
        (format t "   cuts ~A~%" (getf s :shared-cuts))
        (loop for filters in (getf s :filters) for j from 1 do
          (dolist (filter filters)
            (format t "  EQ S~D ~A~{ ~A~}~%" j (eq-type filter) (mapcar #'eq-number (rest filter)))))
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
         (legs (room::legs p)) (many (> (length legs) 2))
         (local (some #'identity (getf p :filters)))
         (compact (and (or many local) (not vectors)))
         (inputs (getf (nth (if (= side 1) 1 0) sites) :subs))
         (paths (list* (list "L" (getf (first sites) :main) 229)
                       (list "R" (getf (second sites) :main) 143)
                       (loop for v in inputs for n from 1 for ink in '(203 122 248 154 181 106)
                             collect (list (format nil "S~D" n) v ink))))
         (limit (max 15 (* 5 (ceiling (abs (getf r :error)) 5))
                     (* 5 (ceiling (loop for v across a for t0 across target
                                         maximize (abs (- (room::db v) t0))) 5))))
         (depth (if compact 121 144))
         (peak (max 15 (* 5 (ceiling (loop for v in inputs
                                            maximize (- (room::db (reduce #'max v :key #'abs)) base)) 5)))))
    (labels ((x (f) (+ 60 (* 690 (/ (log (/ f 20d0)) (log 8d0)))))
             (error-y (v) (- 161 (* 120d0 (/ v limit))))
             (top (v j) (error-y (- (room::db v) (aref target j))))
             (level-y (v) (+ 346 (* depth (/ (- peak (max -30 (min peak v))) (+ 30d0 peak)))))
             (bottom (v j) (declare (ignore j)) (level-y (- (room::db v) base)))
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
      (loop with step = (if (> limit 20) 10 5)
            for d from (- (* step (floor limit step))) to limit by step for y = (error-y d) do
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
            (loop for d from -30 to peak by 15 for y = (level-y d) do
              (scope-label 47 y d :align :right) (scope-line 60 y 750 y 34))
            (scope-line (x hz) 346 (x hz) (+ 346 depth) 121)
            (loop for (name v ink) in paths for k from 0
                  for x0 = (+ 60 (* 172 (mod k 4)))
                  for y0 = (if (and many (< k 4)) 486 509) do
              (curve v #'bottom ink)
              (scope-label x0 y0 (format nil "~A  ~,1F dB" name (- (room::db (aref v i)) base))
                           :align :left :ink ink))))
      (item 15 "RMS   20-160 Hz" "BEFORE   REPLAY")
      (loop for row in rows for j from 0 for cy from 51 by 31
            for ink = (if (= side j) 255 145) do
        (when (= side j) (scope-line 782 (- cy 8) 782 (+ cy 8) ink))
        (item cy (nth j '("Left" "Right" "Both")) (format nil "~5,2F    ~5,2F" (getf row :raw) (getf row :rms)) ink))
      (item (if compact 137 151) "RMS   57-113 Hz" (format nil "~5,2F    ~5,2F" (getf r :old-cross) (getf r :cross)))
      (item (if compact 161 181) "Late / early" (format nil "~6,2F   ~6,2F" (getf r :early) (getf r :late)))
      (item (if compact 185 211) "Largest error" (format nil "~,1F dB   ~D Hz" (getf r :error) (getf r :worst)))
      (if vectors
          (item 241 "Cancellation" (format nil "~5,2F    ~5,2F"
                                (getf (nth side (getf (first (getf run :trials)) :losses)) :mean-db)
                                (getf (nth side (getf trial :losses)) :mean-db)))
          (item (if compact 209 241) "Prediction" (format nil "~,2F dB RMS" (getf r :predicted))))
      (if compact
          (item 238 "LR24" (format nil "HP ~D LOCK   LP ~D Hz" (getf p :hp) (getf p :lp)))
          (progn
            (item 279 "Main HP     LR24" (format nil "~D Hz   LOCK" (getf p :hp)))
            (item 310 "Sub LP      LR24" (format nil "~D Hz" (getf p :lp)))))
      (if vectors
          (room::cancellation-table (nth side (getf (first (getf run :trials)) :losses))
                                    (nth side (getf trial :losses)) hz 353 (= side 2))
          (progn
            (loop for leg in legs for j from 1
                  for cy from (if compact 269 355) by (if many (floor 145 (1- (length legs))) 31) do
              (item cy (format nil "Sub ~D" j)
                    (format nil "~,2F ms   ~D dB   ~A" (float (first leg) 1d0) (second leg)
                            (if (minusp (third leg)) "INV" " + "))))
            (let ((cy (cond (many 446) (local 335) (t 429))))
              (loop for (f gain q) in (getf p :cuts) do
                (item cy (case (length legs) (1 "Sub EQ") (2 "Both subs") (t "All subs"))
                      (format nil "~D Hz   ~D dB   Q ~D" f gain q) 174)
                (incf cy 25))
              (loop for sections in (getf p :filters) for j from 1 do
                (dolist (section sections)
                  (item cy (format nil "Sub ~D ~A" j (eq-type section))
                        (apply #'format nil (if (eq (first section) :ap)
                                                "~A Hz   Q ~A" "~A Hz   ~A dB   Q ~A")
                               (mapcar #'cl-user::graph-number (rest section))))
                  (incf cy 25)))))))))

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
                 (room::path-view series hz (room::sum-label (nth side '("L" "R" "(L+R)/2")) (getf run :count))
                                  focus)))
             (controls ()
               (loop for name in '("Left" "Right" "Both") for j from 0 for x from 94 by 98 do
                 (scope-label x 535 name :ink (if (= j side) 255 126)))
               (scope-label 458 535 (if paths "F Overview" "F Paths") :ink 208)
               (scope-label 630 535 (if (and vectors (not paths)) "V Settings" "V Cancellation")
                            :ink (if (and vectors (not paths)) 255 179))
               (loop for name in '("1 Fix" "2 Fit" "3 Tail" "4 XO" "5 Sum")
                     for j from 1 for cx from 780 by 82 do
                 (scope-label cx 535 name :ink (if (= j index) 255 126))))
             (paint ()
               (let* ((trial (nth index (getf run :trials))) (p (getf trial :plan)))
                 (stack (scope :width 1152 :height 552 :name "room-replay"
                          (if paths (responses trial) (plot run index side hz vectors))
                          (controls))
                        (dim (cond (paths (format nil " ~A   HP ~D  LP ~D Hz   ~A"
                                                  (room::leg-summary p (or (room::focused-sub focus) 1))
                                                  (getf p :hp) (getf p :lp) (eq-summary p)))
                                   (vectors (format nil " CANCELLATION   Forward model   dB below aligned pressure   ~A"
                                                    (eq-summary p)))
                                   (t " ISOLATED OUTPUTS   Original preset   dB relative to REF")))
                        (inverse (format nil " ROOM   SIM   2.~D   ~A~A   ~A   ~D Hz   REF ~,2F dB   LR repeat ~,1F dB"
                                  (getf run :count) (if paths "PATHS   " "") (string-upcase (getf trial :name))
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
                                 ((>= x 794) (setf focus (room::path-pick series focus y x)))))
                          ((and (<= 60 x 750) (>= y 500)) (receive :v x y part))
                          ((<= 60 x 750) (setf hz (round (* 20 (expt 8d0 (/ (- x 60) 690d0))))))
                          ((and (>= x 778) (<= 36 y 128)) (setf side (floor (- y 36) 31)))))))))
      (live #'paint #'receive))))
(in-package :cl-user)
(cond
  ((equal *arguments* '(:load-only)) nil)
  ((null *arguments*) (room-replay:display (room-replay:experiment)))
  (t
   (destructuring-bind (dir &optional (count "2")) *arguments*
     (let* ((run (room-replay:experiment dir (parse-integer count)))
            (file (concatenate 'string (string-right-trim "/\\" dir) "/report.txt")))
       (with-open-file (*standard-output* file :direction :output :if-exists :error :if-does-not-exist :create)
         (room-replay::report run))
       (room-replay::report run)))))
