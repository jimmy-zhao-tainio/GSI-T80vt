;;; A measured transfer already contains its electrical crossover. Only a
;;; known, replaceable stage can be changed. All other filters stay in place.
(in-package :t80-room)

(defparameter *families* '(:lr24 :lr48 :bw24 :bw48 :lr12 :bw12 :bw6 :bw18 :bw30 :bw36 :bw42))

(defun crossover (&key (stage :fixed) high low (floor-hz 80) (ceiling 160)
                       (mains :lock) (span 20) (delays nil delays-p) (focus :response))
  "HIGH and LOW are the measured filters. DELAYS gives one baseline per sub, in capture order."
  (unless (and (member stage '(:fixed :bass :output)) (member mains '(:lock :crossover))
               (member focus '(:response :blend :decay :summation))
               (integerp floor-hz) (<= 40 floor-hz 140)
               (integerp ceiling) (<= floor-hz ceiling 160)
               (integerp span) (<= 0 span 40))
    (error "Check crossover type, floor, span and upper limit"))
  (when delays-p
    (unless (and (plusp (length delays))
                 (every (lambda (ms) (and (realp ms) (<= 0 ms 30)
                            (< (abs (- ms (/ (round (* ms 50)) 50))) 1d-5))) delays))
      (error "Baseline sub delays need 0..30 ms in 0.02 ms steps")))
  (if (eq stage :fixed)
      (when (or high low (not (eq mains :lock))) (error "Fixed means no crossover changes"))
      (progn
        (dolist (leg (list high low))
          (unless (and (= 2 (length leg)) (member (first leg) *families*)
                       (integerp (second leg)) (<= 20 (second leg) 160))
            (error "Specify both measured filters as (family Hz)")))
        (when (< (second high) floor-hz)
          (error "Main HP below floor. Set the desired HP and measure again"))
        (when (and (eq mains :crossover) (> (second high) ceiling))
          (error "Main HP exceeds protected band"))))
  (list* :stage stage :high high :low low :floor-hz floor-hz :ceiling ceiling
         :mains mains :span span :focus focus (when delays-p (list :delays delays))))

(defun order-of (family) (/ (parse-integer (symbol-name family) :start 2) 6))
(defun electrical (family hz f high)
  "Prewarped Butterworth poles. LR is two identical half-order sections."
  (let* ((order (order-of family)) (lr (char= (char (symbol-name family) 0) #\L))
         (n (if lr (/ order 2) order))
         (fc (tan (* pi (/ hz 48000d0)))) (w (tan (* pi (/ f 48000d0))))
         (s (if high (complex 0d0 (- (/ fc w))) (complex 0d0 (/ w fc))))
         (den (if (oddp n) (+ 1 s) 1)))
    (loop for i from 1 to (floor n 2)
          for damping = (* 2 (sin (/ (* pi (1- (* 2 i))) (* 2 n))))
          do (setf den (* den (+ 1 (* damping s) (* s s)))))
    (/ 1 (if lr (* den den) den))))

(defun ratio-at (old new f high)
  (if (or (null old) (= (second old) new)) 1d0
      (/ (electrical (first old) new f high)
         (electrical (first old) (second old) f high))))

(defun main-change (design hz)
  ;; For an upward translation of the same HP prototype, both magnitude
  ;; difference and unwrapped phase difference decrease above the new corner.
  ;; Sum phase in small steps to avoid mistaking a full turn for no change.
  (let* ((old (getf design :high)) (limit (getf design :ceiling)))
    (if (null old) (values 0d0 0d0)
        (let ((last 1d0) (angle 0d0))
          (loop for i from (second old) below hz by 1
                for z = (ratio-at old (min hz (1+ i)) limit t)
                do (incf angle (phase (/ z last))) (setf last z))
          (values (abs (db last)) (* (/ 180d0 pi) (abs angle)))))))

(defun admissible (design hp lp)
  (let* ((high (getf design :high)) (low (getf design :low))
         (top (getf design :ceiling)) (width (getf design :span)))
    (if (null high) (and (null hp) (null lp))
        (and (integerp hp) (integerp lp)
             (or (= hp (second high))
                 (and (eq (getf design :mains) :crossover)
                      (<= (second high) hp (min top (+ (second high) width)))
                      (multiple-value-bind (gain angle) (main-change design hp)
                        (and (<= gain .25d0) (<= angle 5d0)))))
             (or (= lp (second low))
                 (and (<= 30 lp top) (<= (abs (- lp (second low))) width)
                      ;; Keep the redirected bass in the vicinity of the main
                      ;; handoff. Bound the electrical gain even beyond 160 Hz.
                      (<= (/ hp 2) lp (* hp 3/2))
                      (<= (* (order-of (first low))
                             (db (/ (tan (* pi (/ lp 48000d0)))
                                    (tan (* pi (/ (second low) 48000d0)))))) 3d0)))))))

(defun delay-valid (design key ms)
  (let ((i (case key (:a 0) (:b 1) (t key))) (old (getf design :delays)))
    (and (integerp i) (>= i 0) (or (null old) (< i (length old)))
         (<= -1d-7 (+ (if old (elt old i) 0) ms) 30.0000001d0))))

(defun retune (p design &key (high (second (getf design :high))) (low (second (getf design :low))))
  "Replace the specified stage. Never lower the main HP or change its slope."
  (when (and (getf design :delays) (/= (length (getf design :delays)) (length (legs p))))
    (error "Supply one baseline delay per subwoofer in capture order"))
  (unless (and (admissible design high low)
               (loop for leg in (legs p) for i from 0 always (delay-valid design i (first leg)))
               (every (lambda (cut) (<= (first cut) (getf design :ceiling))) (getf p :cuts))
               (loop for bank in (getf p :filters) always
                 (loop for section in bank always (<= (second section) (getf design :ceiling)))))
    (error "Outside the crossover, delay or protection limits"))
  (let ((trial (copy-list p)))
    (flet ((response (key hz hp)
             (let ((old (getf design key)))
               (when (and old (/= (second old) hz))
                 (bins (lambda (f) (ratio-at old hz f hp)))))))
      (setf (getf trial :design) design (getf trial :hp) high (getf trial :lp) low
            (getf trial :high-factor) (response :high high t)
            (getf trial :low-factor) (response :low low nil)))
    trial))

(defun crossover-settings (p)
  (let ((d (getf p :design)))
    (when d
      (multiple-value-bind (gain angle) (main-change d (getf p :hp))
        (list :stage (getf d :stage) :mains (getf d :mains)
              :high (when (getf p :hp) (list (first (getf d :high)) (getf p :hp)))
              :low (when (getf p :lp) (list (first (getf d :low)) (getf p :lp)))
              :measured-hp (getf d :high) :measured-lp (getf d :low)
              :floor-hz (getf d :floor-hz) :ceiling (getf d :ceiling)
              :main-db gain :main-deg angle)))))

(defun design-step (room p)
  ;; Include the unchanged pair. No filter ratio can touch a check row
  ;; while selecting the settings. Search the two corners independently.
  (let* ((d (getf p :design)) (hp (getf p :hp)) (lp (getf p :lp))
         (best p) (cost (loss room p)))
    (when (and hp (plusp (getf d :span)))
      (let ((width (getf d :span)) (hi (second (getf d :high))) (lo (second (getf d :low))))
        (labels ((visit (h l)
                   (when (admissible d h l)
                     (let* ((q (retune p d :high h :low l)) (score (loss room q)))
                       (when (< score cost) (setf cost score best q))))))
          (when (eq :crossover (getf d :mains))
            (loop for h from hi to (min (+ hi width) (getf d :ceiling)) do (visit h lp)))
          (loop for l from (- lo width) to (+ lo width) do (visit (getf best :hp) l)))))
    best))

;;; A common time window for comparing predicted bass tails. A 1 Hz spectrum
;;; makes a one second periodic envelope, never a full-band impulse or RT60.
(defun envelope (v upper)
  (let ((bins (make-array 1024 :initial-element 0d0)))
    (loop for f from 20 to upper
          for edge = (min 10 (- f 20) (- upper f))
          for w = (* .5d0 (- 1d0 (cos (* pi (/ edge 10d0))))) do
      (setf (aref bins f) (* w (aref v (- f 20)))))
    (let ((wave (cl-user::ifft bins)))
      (values (map 'vector #'abs wave) wave))))

(defun time-peak (env)
  (let ((peak (position (reduce #'max env) env)))
    (when (zerop (aref env peak)) (error "No bass energy in this window"))
    peak))

(defun tail-level (env origin)
  (flet ((energy (a b)
           (loop for i from (ceiling (* a 1024) 1000) below (ceiling (* b 1024) 1000)
                 sum (power (aref env (mod (+ origin i) 1024))))))
    (let ((early (energy -30 80)))
      (if (> early 1d-40) (pulse::level (/ (energy 80 300) early)) 120d0))))

(defun settling (site plan &key (upper 160))
  "Relative level of energy 80..300 ms vs -30..80 ms about the recorded peak."
  (unless (and (integerp upper) (<= 40 upper 160)) (error "Expected a 40..160 Hz fit limit"))
  (let* ((a (envelope (getf site :sum) upper)) (k (time-peak a))
         (b (envelope (predict site plan) upper)))
    (list :peak k :before (tail-level a k) :after (tail-level b k) :raw a :plan b)))

(defun shift-output (p index field delta)
  ;; A common shift preserves the relative settings of the sub array.
  ;; Reject the entire move if even one output would exceed its limits.
  (flet ((moved (i leg)
           (destructuring-bind (ms gain sign) leg
             (ecase field
               (:delay (incf ms delta))
               (:trim (incf gain delta)))
             (unless (and (<= -6 gain 0) (<= -12 ms 12) (delay-valid (getf p :design) i ms))
               (return-from shift-output nil))
             (list ms gain sign))))
    (if index
        (with-leg p index (moved index (nth index (legs p))))
        (with-legs p (loop for leg in (legs p) for i from 0 collect (moved i leg))))))

(defun settle-step (room p)
  ;; Local, level-constrained search. Never consult a held-out response.
  (let* ((sites (getf room :train)) (top (getf room :upper))
         (peaks (loop for site in sites collect (time-peak (envelope (getf site :sum) top))))
         (count (length (legs p))) (best p))
    (labels ((traces (q)
               (let ((factors (transfer q)))
                 (loop for site in sites collect (combine site factors))))
             (levels (traces)
               (loop for v in traces collect (rms-db v (getf room :target) top)))
             (worst (traces)
               (loop for v in traces for k in peaks maximize (tail-level (envelope v top) k))))
      (let* ((original (traces p)) (ref (levels original)) (cost (worst original)))
        (flet ((scan (index)
                 (loop with base = best for delta in '(-1 -1/2 -1/5 1/5 1/2 1)
                       for q = (shift-output base index :delay delta)
                       when q do
                         (let ((trial (traces q)))
                           (when (every (lambda (a b) (<= a (+ b .15d0))) (levels trial) ref)
                             (let ((score (worst trial)))
                               (when (< score cost) (setf cost score best q))))))))
          (when (> count 2) (scan nil))
          (dotimes (i count) (scan i)))
        best))))

(defun extremes (values target top)
  (loop for i from 0 to (- top 20)
        for e = (- (db (aref values i)) (aref target i))
        minimize e into lo maximize e into hi
        finally (return (list lo hi))))

(defun crossover-cost (v target hp top)
  ;; Same one-octave window as the replay display. An unknown electrical
  ;; corner has no known crossover band, so retain the full-band checks.
  (when hp
    (loop for f from (max 20 (round (/ hp (sqrt 2d0)))) to (min top (round (* hp (sqrt 2d0))))
          for i = (- f 20) for e = (- (db (aref v i)) (aref target i))
          sum (/ (* e e) f))))

(defun filter-trials (room p index phase-p limit consider)
  ;; Only the selected output changes. Screen the first FIT row before
  ;; constructing a plan or computing the remaining sites and tail envelopes.
  (let* ((d (getf p :design)) (top (getf room :upper))
         (banks (or (getf p :filters) '(nil nil))) (bank (nth index banks))
         (leg (nth index (legs p))) (site (first (getf room :train)))
         (xf (transfer p)) (fixed (combine site xf (list index)))
         (source (map 'vector #'* (nth index (getf site :subs)) (nth (1+ index) xf))) (target (getf room :target))
         (changes
           (when phase-p
             (loop for ms from -12 to 12 by 1/2 when (delay-valid d index ms)
                   collect (cons ms (bins (lambda (f) (phase-at f (- ms (first leg))))))))))
    (when (>= (+ (length (getf p :cuts)) (length bank)) 10) (return-from filter-trials))
    (labels
        ((check (filter pressure ms sign)
           (when (<= (squared-error fixed target top nil pressure) limit)
             (let ((trial (with-leg p index (list ms (second leg) (* sign (third leg)))))
                   (new (copy-list banks)))
               (setf (nth index new) (append bank (list filter)) (getf trial :filters) new)
               (funcall consider trial))))
         (try (filter)
           (let ((pressure (cascade source (list (coefficients filter)))))
             (if phase-p
                 (dolist (change changes)
                   (let ((shifted (map 'vector #'* pressure (cdr change))))
                     (check filter shifted (car change) 1)
                     (check filter (map 'vector #'- shifted) (car change) -1)))
                 (check filter pressure (first leg) 1)))))
      (loop for step from 0 to 18 for hz = (round (* 20 (expt 2d0 (/ step 6d0))))
            while (<= hz top) do
        (if phase-p
            (dolist (q '(1/2 1 3/2 2))
              ;; Limit the all-pass centre group delay to 16 ms.
              (when (<= (/ (* 2 q) (* pi hz)) .016d0) (try (list :ap hz q))))
            (dolist (gain '(-1 -3 -5))
              (dolist (q '(1 3 6)) (try (list :peak hz gain q)))))))))

(defun summation-limits (room p &optional original)
  ;; For a further section, tighten the per-input limits to the current
  ;; fit. Keep the 0.15 dB peak/dip allowance anchored to Response so it
  ;; cannot accumulate over successive stages.
  (let ((xf (transfer p)) (top (getf room :upper)) (target (getf room :target)))
    (loop for site in (getf room :train) for i from 0 for prior = (nth i original)
          for v = (combine site xf)
          for k = (if prior (fourth prior) (time-peak (envelope (getf site :sum) top)))
          collect (list site (squared-error v target top)
                        (if prior (third prior) (extremes v target top))
                        k (tail-level (envelope v top) k)
                        (getf (cancellation-at site xf top) :mean-db)
                        (when prior (crossover-cost v target (getf p :hp) top))))))

(defun summation-step (room p &optional (independent t))
  ;; First fit the response, then try to recover pressure without sacrificing
  ;; response RMS or settling on ANY input. Never trade away a quiet channel.
  (let* ((top (getf room :upper)) (target (getf room :target)) (d (getf p :design))
         (hp (getf p :hp)) (lp (second (getf d :low))) (span (getf d :span))
         (best p) (count (length (legs p)))
         (limits (summation-limits room p))
         (score (loop for row in limits maximize (or (sixth row) 0d0))))
    (when (zerop score) (return-from summation-step p))
    (labels
        ((consider (q)
           (unless q (return-from consider))
           (let ((xf (transfer q)) (cost 0d0))
             (loop for (site error bounds k tail before band) in limits
                   for v = (combine site xf) do
               (when (or (> (squared-error v target top) error)
                         (and band (> (crossover-cost v target hp top) band)))
                 (return-from consider))
               (let ((range (extremes v target top)))
                 (when (or (< (first range) (- (first bounds) .15d0))
                           (> (second range) (+ (second bounds) .15d0)))
                   (return-from consider)))
               (let ((loss (getf (cancellation-at site xf top) :mean-db)))
                 (when (or (null before) (null loss) (> loss before) (>= loss score))
                   (return-from consider))
                 (setf cost (max cost loss)))
               (when (> (tail-level (envelope v top) k) tail) (return-from consider)))
             (setf best q score cost)))
         (scan (q field offsets)
           ;; Retain the full pair grid. For larger arrays visit the common
           ;; direction, then each axis. A corner always starts at the fitted
           ;; trims, whereas a delay pass can build on earlier improvements.
           (if (= count 2)
               (loop for x in offsets for a = (shift-output q 0 field x)
                     when a do (dolist (y offsets) (consider (shift-output a 1 field y))))
               (progn
                 (when (> count 2)
                   (dolist (x offsets) (consider (shift-output q nil field x))))
                 (dotimes (i count)
                   (let ((base (if (eq field :trim) q best)))
                     (dolist (x offsets)
                       (when (or (= count 1) (not (zerop x)))
                         (consider (shift-output base i field x))))))))))
      (dolist (corner (if lp
                          (loop for f from (- lp span) to (+ lp span)
                                when (admissible d hp f) collect f)
                          '(nil)))
        (scan (retune p d :high hp :low corner) :trim '(-1 0 1)))
      (dolist (step '(1/5 1/25))
        (scan best :delay (loop for i from -5 to 5 collect (* step i))))
      ;; Keep the best alignment as a fallback. Local sections may only
      ;; improve it, with no extra electrical gain. Each new section has
      ;; to recover at least 0.05 dB of mean pressure loss on the worst row.
      (when (and independent (= count 2))
        (dolist (phase-p '(t nil))
          ;; Compare the two outputs against the same starting point.
          (loop with available = '(0 1) while (and available (>= score .05d0)) do
            (let ((base best) (start score) chosen)
              (setf limits (summation-limits room base limits))
              (dolist (index available)
                (let ((previous best))
                  (filter-trials room base index phase-p (second (first limits)) #'consider)
                  (unless (eq previous best) (setf chosen index))))
              (when (< (- start score) .05d0) (setf best base score start) (return))
              (setf available (remove chosen available))))))
      best)))

(defun time-view (site p upper)
  (let* ((e (settling site p :upper upper)) (k (getf e :peak))
         (a (getf e :raw)) (b (getf e :plan)) (ref (aref a k)))
    (flet ((tx (ms) (+ 62 (* 1020 (/ (+ ms 30) 330))))
           (ty (d) (- 106 (* 6 (min 10 (max -50 d))))))
      (scope-label 62 15 (format nil "20-~D Hz    80-300 ms / -30-80 ms" upper) :align :left :ink 225)
      (scope-label 1082 15 (format nil "SUM ~,1F    PLAN ~,1F dB" (getf e :before) (getf e :after))
                   :align :right :ink 255)
      (dolist (i '(0 -10 -20 -30 -40 -50))
        (scope-label 49 (ty i) i :align :right)
        (scope-line 62 (ty i) 1082 (ty i) 40))
      (dolist (i '(-30 0 40 80 120 160 200 240 280 300))
        (scope-line (tx i) 45 (tx i) 407 (if (or (= i 0) (= i 80)) 144 34))
        (scope-label (tx i) 426 i))
      (scope-label 1128 426 "ms" :align :right)
      (loop for v in (list a b) for ink in '(122 255) do
        (polyline (loop for i from -30 to 307 collect
                    (list (tx (/ (* i 1000) 1024))
                          (ty (db (/ (aref v (mod (+ k i) 1024)) ref))))) ink)))))

(defun filter-label (spec)
  (if spec (format nil "~D Hz  ~A" (second spec) (first spec)) "KEEP"))

(defun stage-name (s)
  (ecase s (:fixed "Unconfirmed") (:bass "Bass management") (:output "Output filters")))

(defun option-rows (d rise)
  (let ((hp (getf d :high)) (lp (getf d :low)))
    (list (list "Stage" (stage-name (getf d :stage)))
          (list "Main HP" (format nil "~D Hz" (second hp)))
          (list "Slope" (symbol-name (first hp)))
          (list "Sub LP" (format nil "~D Hz" (second lp)))
          (list "Slope" (symbol-name (first lp)))
          (list "Mains" (if (eq (getf d :mains) :lock) "Locked" "XO only"))
          (list "Fit through" (format nil "~D Hz" (getf d :ceiling)))
          (list "Search" (if (zerop (getf d :span)) "Keep corners" (format nil "+/- ~D Hz" (getf d :span))))
          (list "Priority" (ecase (getf d :focus) (:response "Response") (:blend "Crossover") (:decay "Settling") (:summation "Summation")))
          (list "Bass rise" (format nil "~,1F dB" (float rise 1d0))))))

(defun design-chart (draft rise active proposed setup)
  (let* ((stage (getf draft :stage)) (hp (getf draft :high)) (lp (getf draft :low))
         (top (getf draft :ceiling)) (fixed (eq stage :fixed)))
    (labels ((x (f) (+ 62 (* 618 (log (/ f 20d0) 16d0))))
             (y (v) (- 83 (* (max -48 (min v 6)) 7.5d0)))
             (trace-filter (spec high ink)
               (polyline (loop for i from 0 to 240 for f = (* 20 (expt 16d0 (/ i 240d0)))
                     collect (list (x f) (y (db (electrical (first spec) (second spec) f high))))) ink)))
      (scope-label 62 18 (if fixed "FILTER PREVIEW" "ELECTRICAL CROSSOVER") :align :left :ink 255)
      (scope-label 680 18 (format nil "HP ~A   LP ~A" (filter-label hp) (filter-label lp)) :align :right)
      (scope-fill (list (list (x top) 50) '(680 50) '(680 444) (list (x top) 444)) 22)
      (loop for v from 0 downto -48 by 6 do
        (scope-label 47 (y v) v :align :right)
        (scope-line 62 (y v) 680 (y v) (if (zerop v) 100 48)))
      (dolist (f '(20 30 40 60 80 100 120 160 240 320))
        (scope-line (x f) 444 (x f) 450 140)
        (scope-label (x f) 468 f))
      (scope-label 47 468 "Hz" :align :right)
      (scope-line (x top) 50 (x top) 444 116)
      (trace-filter lp nil 164)
      (layer :width 1.65 (trace-filter hp t 255))
      (dolist (s (list hp lp))
        (cl-user::circle (list (x (second s)) (y (db (electrical (first s) (second s) (second s) (eq s hp))))) 4 255))
      (when (and proposed (not fixed))
        (let ((data (crossover-settings proposed)))
          (when (and data (equal (getf data :measured-hp) hp) (equal (getf data :measured-lp) lp))
            (dolist (pair (list (list hp :high t) (list lp :low nil)))
              (let ((new (getf data (second pair))))
                (unless (equal new (first pair)) (trace-filter new (third pair) 96)))))))
      (scope-label 62 501 (if fixed "Unconfirmed filters stay in place"
                        (format nil "MAIN  ~D Hz floor   Protected from ~D Hz" (getf draft :floor-hz) top))
                   :align :left :ink 200)
      (loop for (name value) in (option-rows draft rise)
            for i from 0 for cy = (+ 28 (* 42 i))
            for ink = (if (= i active) 255 170) do
        (when (= i active) (scope-line 729 (- cy 8) 729 (+ cy 8) 255))
        (scope-label 744 cy name :align :left :ink ink)
        (scope-label 909 cy "<" :ink ink)
        (scope-label 1014 cy value :ink ink)
        (scope-label 1118 cy ">" :ink ink))
      (scope-label 790 475 "Back" :ink 190)
      (scope-fill '((940 458) (1136 458) (1136 492) (940 492)) 230)
      (scope-label 1038 475 (if setup "Use settings" "Optimize") :ink 0 :paper 230))))

(defun design-view (design rise accept cancel &key setup proposed)
  "No change to the measurement or active plan until accept."
  (let ((d (copy-list design)) (at 0) (message ""))
    (setf (getf d :high) (or (getf d :high) '( :lr24 80))
          (getf d :low) (or (getf d :low) '(:lr24 80)))
    (labels
        ((change (step)
           (setf message "")
           (flet ((cycle (v choices)
                    (nth (mod (+ (or (position v choices) 0) step) (length choices)) choices)))
             (case at
               (0 (setf (getf d :stage) (cycle (getf d :stage) '(:fixed :bass :output))))
               ((1 2 3 4)
                (let* ((key (if (< at 3) :high :low)) (leg (getf d key)))
                  (setf (getf d key)
                        (if (evenp at)
                            (list (cycle (first leg) *families*) (second leg))
                            (list (first leg) (min 160 (max (if (< at 3) (getf d :floor-hz) 20)
                                                            (+ (second leg) step))))))))
               (5 (setf (getf d :mains) (cycle (getf d :mains) '(:lock :crossover))))
               (6 (setf (getf d :ceiling) (max (getf d :floor-hz) (min 160 (+ (getf d :ceiling) (* 5 step))))))
               (7 (setf (getf d :span) (min 40 (max 0 (+ (getf d :span) (* 5 step))))))
               (8 (setf (getf d :focus) (cycle (getf d :focus) '(:response :blend :decay :summation))))
               (9 (setf rise (max -6 (min 12 (+ rise step))))))))
         (apply-design ()
           (let ((args (copy-list d)))
             (when (eq :fixed (getf args :stage))
               (setf (getf args :high) nil (getf args :low) nil))
             (funcall accept (apply #'crossover args) rise)))
         (paint ()
           (stack (scope :width 1152 :height 520 :name "room-design"
                    (design-chart d rise at proposed setup))
                  (dim (cond ((plusp (length message)) message)
                             ((eq :fixed (getf d :stage)) " Preview only. Confirm the filters on the processor before selecting a stage.")
                             ((eq :lock (getf d :mains)) " Main filter, EQ, polarity, level and delay locked")
                             (t " Main HP may rise only. Above the limit   0.25 dB / 5 deg max change")))
                  (inverse (format nil " ROOM   CROSSOVER   ~A   ~D Hz   ~A"
                                   (stage-name (getf d :stage)) (getf d :ceiling) (getf d :focus)))))
         (event (key x y part)
           (handler-case
               (case key
                 ((:up :wheel-up) (setf at (mod (1- at) 10)))
                 ((:down :wheel-down) (setf at (mod (1+ at) 10)))
                 (:left (change -1)) (:right (change 1))
                 ((:a :space) (apply-design))
                 ((:x :back) (funcall cancel))
                 (:click
                  (when (equal part "room-design")
                    (cond ((and (<= 940 x 1136) (<= 458 y 492)) (apply-design))
                          ((and (<= 735 x 855) (<= 458 y 492)) (funcall cancel))
                          ((and (>= x 720) (<= 7 y 426))
                           (setf at (floor (- y 7) 42))
                           (when (>= x 875) (change (if (< x 954) -1 1))))))))
             (error (c) (setf message (princ-to-string c))))))
      (live #'paint #'event))))

;; Persist only the controls in room.txt. No reader evaluation, Lisp code,
;; hardware discovery or inference from a filename.
(defun design-data (d rise)
  (let ((hi (getf d :high)) (lo (getf d :low)))
    (mapcar #'princ-to-string
            (list (symbol-name (getf d :stage)) (symbol-name (first hi)) (or (second hi) 0)
                  (symbol-name (first lo)) (or (second lo) 0) (symbol-name (getf d :mains))
                  (getf d :floor-hz) (getf d :ceiling) (getf d :span)
                  (symbol-name (getf d :focus)) (round rise)))))

(defun parse-design (data)
  (flet ((code (i choices)
           (or (find (nth i data) choices :test #'string= :key #'symbol-name)
               (error "Unrecognized crossover setting")))
         (number (i) (parse-integer (nth i data))))
    (let ((stage (code 0 '(:fixed :bass :output))) (rise (number 10)))
      (unless (<= -6 rise 12) (error "Check target rise"))
      (list (crossover :stage stage :mains (code 5 '(:lock :crossover))
                       :high (unless (eq stage :fixed) (list (code 1 *families*) (number 2)))
                       :low (unless (eq stage :fixed) (list (code 3 *families*) (number 4)))
                       :floor-hz (number 6) :ceiling (number 7) :span (number 8)
                       :focus (code 9 '(:response :blend :decay :summation))) rise))))

(defun project-design (folder)
  (let ((file (concatenate 'string (string-right-trim "/\\" (namestring (pathname folder))) "/room.txt")))
    (when (probe-file file)
      (with-open-file (in file :direction :input)
        (when (equal (project-line in) "T80 ROOM 3")
          (parse-design (loop repeat 11 collect (project-line in))))))))

(defun filter-sheet (p)
  (let ((r (crossover-settings p)))
    (when r
      (if (eq (getf r :stage) :fixed)
          (list (format nil " MAIN   Locked     Verify HP >= ~D Hz on processor" (getf r :floor-hz))
                " XO     Keep current filters")
          (list (format nil " XO     ~A   Replace the indicated corners" (stage-name (getf r :stage)))
                (format nil " HP     ~A  ->  ~A   ~A" (filter-label (getf r :measured-hp))
                        (filter-label (getf r :high)) (if (eq (getf r :mains) :lock) "Locked" "XO only"))
                (format nil " LP     ~A  ->  ~A" (filter-label (getf r :measured-lp)) (filter-label (getf r :low)))
                (format nil " MAIN   ~D Hz and up    ~,3F dB   ~,2F deg max change" (getf r :ceiling)
                        (getf r :main-db) (getf r :main-deg)))))))

(in-package :cl-user)
