;;; Common-reference in-room transfer functions, 20..160 Hz in one-Hz bins.
;;; The main path is the time datum. An output delay rotates a complex pressure
;;; before summation. A fitted plan never adds delay to a main.
(defpackage :t80-room
  (:nicknames :room)
  (:use :cl)
  (:import-from :cl-user :read-wave :fft :scope :layer :scope-label :scope-line
                :scope-dot :scope-fill :polyline :live :stack :inverse :text :dim)
  (:export :site :site-set :target :read-sites :prepare :model :plan :predict :fit :report
           :cancellation :settings :flex-text :display :crossover :retune :crossover-settings :settling :design-view :project-design))
(in-package :t80-room)

(defun bins (fn)
  (let ((v (make-array 141)))
    (dotimes (i 141 v) (setf (aref v i) (funcall fn (+ 20 i))))))

(defun db (v) (* 20d0 (log (max 1d-12 (abs v)) 10d0)))
(defun linear (gain) (expt 10d0 (/ gain 20d0)))
(defun phase-at (f ms) (cis (* -.002d0 pi f ms)))
(defun power (v) (let ((m (abs v))) (* m m)))

(defun resolve-ir (ir)
  ;; Integer seconds put every test frequency on a DFT bin. No independent
  ;; time alignment, normalization, windowing or smoothing of the individual paths.
  (let* ((seconds (ceiling (length ir) 48000))
         (n (* seconds 48000)))
    (unless (<= 1 seconds 21) (error "Expected 1..1008000 impulse samples"))
    (let ((spectrum (fft (if (= n (length ir)) ir
                             (adjust-array (copy-seq ir) n :initial-element 0d0)))))
      (bins (lambda (f) (aref spectrum (* f seconds)))))))

(defun residual-db (estimate sum)
  (db (sqrt (/ (reduce #'+ (map 'vector #'- estimate sum) :key #'power)
               (reduce #'+ sum :key #'power)))))

(defun measured (name role main subs total &optional repeat)
  (unless (and (stringp name) (plusp (length name)) (member role '(:fit :check)))
    (error "Expected a site name and :fit or :check"))
  (unless subs (error "At least one isolated subwoofer is required"))
  (dolist (v (list* main total subs))
    (unless (some (lambda (x) (plusp (abs x))) v)
      (error "Silent path at ~A" name)))
  (let ((base (apply #'map 'vector #'+ main subs)))
    (list :name name :role role :main main :subs subs :a (first subs) :b (second subs)
          :sum total :base base :closure-db (residual-db base total)
          :repeat-db (when repeat (residual-db repeat total)))))

(defun site-set (name role main subs sum &optional repeat)
  "One main, an ordered list of isolated subs and their independently measured sum.
All paths are equal-length, common-clock 48 kHz mono IR vectors or WAV paths."
  (let (length)
    (flet ((read-path (source)
             (multiple-value-bind (ir rate)
                 (if (or (stringp source) (pathnamep source))
                     (read-wave source) (values source 48000))
               (unless (and (= rate 48000) (vectorp ir)
                            (or (null length) (= length (length ir))))
                 (error "~A needs equal-length 48 kHz impulses" name))
               (setf length (length ir))
               (resolve-ir ir))))
      (measured name role (read-path main) (mapcar #'read-path subs)
                (read-path sum) (when repeat (read-path repeat))))))

(defun site (name role main sub1 sub2 sum &optional repeat)
  "Two-subwoofer shorthand for SITE-SET."
  (site-set name role main (list sub1 sub2) sum repeat))

(defun project-line (in)
  ;; DotCL retains CR on files with Windows line endings.
  (string-right-trim '(#\Return) (read-line in)))

(defun project-sub-count (folder)
  ;; A saved layout distinguishes a missing last sweep from a smaller system.
  ;; Plain impulse directories have no such declaration.
  (let ((file (merge-pathnames "room.txt" folder)))
    (when (probe-file file)
      (with-open-file (in file :direction :input)
        (let* ((version (project-line in))
               (fields (cond ((equal version "T80 ROOM 1") 6)
                             ((equal version "T80 ROOM 2") 4)
                             ((equal version "T80 ROOM 3") 15)
                             (t (error "Unknown room.txt format")))))
          (loop repeat fields do (project-line in))
          (parse-integer (project-line in)))))))

(defun sub-files (dir expected)
  (let* ((files (directory (merge-pathnames "sub*.wav" dir)))
         (n (length files)))
    (unless (and (plusp n) (or (null expected) (= n expected)))
      (error "~A needs ~A isolated subwoofer responses, found ~D" dir (or expected "one or more") n))
    ;; Count first, then resolve in numeric order. A hole must never shift
    ;; the physical routing of every subsequent correction.
    (loop for i from 1 to n for name = (format nil "sub~D.wav" i)
          collect (or (find name files :test #'string-equal :key #'file-namestring)
                      (error "Missing ~A in ~A" name dir)))))

(defun read-sites (folder)
  "Load fit-* and check-* subdirectories in reproducible order. Never eval files."
  (let* ((root (concatenate 'string (string-right-trim "/\\" (namestring (pathname folder))) "/"))
         (expected (project-sub-count root))
         (path (concatenate 'string root "*/")))
    (loop for dir in (sort (directory path) #'string< :key #'namestring)
          for name = (car (last (pathname-directory dir)))
          for role = (cond ((eql 0 (search "fit-" name :test #'char-equal)) :fit)
                           ((eql 0 (search "check-" name :test #'char-equal)) :check))
          when role collect
            (let ((files (sub-files dir expected)))
              (setf expected (length files))
              (site-set name role (merge-pathnames "main.wav" dir) files
                        (merge-pathnames "sum.wav" dir) (probe-file (merge-pathnames "repeat.wav" dir)))))))

(defun target (rise)
  "Relative dB at F Hz, linear per octave, anchored at 160 Hz."
  (lambda (f) (* rise (/ (log (/ 160d0 f)) (log 8d0)))))

(defun prepare (sites &key reference-db (rise 3d0) simulated curve (upper 160))
  "Fix one reference from the training sums. RISE is the target at 20 vs 160 Hz."
  (let ((train (remove-if-not (lambda (s) (eq :fit (getf s :role))) sites)))
    (unless train (error "At least one fit-* position is required"))
    (unless (every (lambda (s) (= (length (getf s :subs)) (length (getf (first train) :subs)))) sites)
      (error "All measurements must use the same subwoofer outputs"))
    (unless (= (length sites) (length (remove-duplicates sites :key (lambda (s) (getf s :name))
                                                        :test #'string-equal)))
      (error "Duplicate measurement name"))
    (unless (and (integerp upper) (<= 40 upper 160)) (error "Expected a 40..160 Hz fit limit"))
    (let* ((slope (or curve (target rise)))
           (anchor (or reference-db
                       (/ (loop for site in train sum
                            (loop for f from (round (* upper 11/16)) to upper sum
                              (- (db (aref (getf site :sum) (- f 20))) (funcall slope f))))
                          (* (1+ (- upper (round (* upper 11/16)))) (length train))))))
      (list :sites sites :train train :sub-count (length (getf (first train) :subs)) :reference-db anchor :sim simulated :rise rise :curve curve :upper upper :fixed-ref reference-db
            :target (bins (lambda (f) (+ anchor (funcall slope f))))))))

(defun legs (p) (getf p :subs))

(defun with-legs (p triples)
  ;; :A and :B remain readable on plans returned to existing two-output programs.
  (let ((q (copy-list p)))
    (setf (getf q :subs) triples (getf q :a) (first triples) (getf q :b) (second triples))
    q))

(defun with-leg (p i triple)
  (let ((all (copy-list (legs p))))
    (setf (nth i all) triple)
    (with-legs p all)))

(defun plan (&key (a '(0 0 1) a-p) (b '(0 0 1) b-p) (subs nil subs-p) cuts filters)
  "SUBS contains one (relative-ms dB polarity) per sub. A and B are the pair shorthand."
  (when (and subs-p (or a-p b-p)) (error "Use either :subs or :a and :b"))
  (unless subs-p (setf subs (list a b)))
  (unless (and (listp subs) subs) (error "Specify at least one subwoofer"))
  (let ((early 0) (late 0))
    (dolist (leg subs)
      (destructuring-bind (ms gain sign) leg
        (unless (and (<= -30 ms 30) (<= -12 gain 0) (member sign '(1 -1))
                     (< (abs (- ms (/ (round (* ms 50)) 50))) 1d-5))
          (error "Use 0.02 ms delay steps, -12..0 dB and polarity +1 or -1"))
        (setf early (min early ms) late (max late ms))))
    (when (> (- late early) 30) (error "Delay span exceeds 30 ms")))
  (unless (<= (length cuts) 10) (error "Maximum ten shared sections"))
  (loop for (hz gain q) in cuts do
    (unless (and (<= 20 hz 160) (<= -12 gain 0) (<= 1 q 24))
      (error "Expected a 20..160 Hz cut of up to 12 dB and Q 1..24")))
  (when filters
    (unless (= (length filters) (length subs)) (error "Supply one filter bank per subwoofer"))
    (dolist (bank filters)
      (when (> (+ (length cuts) (length bank)) 10) (error "Maximum ten sections per output"))
      (dolist (section bank)
        (destructuring-bind (type hz &rest args) section
          (unless (and (integerp hz) (<= 20 hz 160)
                       (case type
                         (:ap (= 1 (length args)))
                         (:peak (and (= 2 (length args)) (<= -12 (first args) 0))))
                       (<= 1/2 (car (last args)) 10))
            (error "Use (:ap Hz Q) or (:peak Hz dB Q), 20..160 Hz, -12..0 dB and Q 0.5..10"))))))
  (with-legs (list :cuts cuts :filters filters) subs))

(defun flat-plan (n)
  (plan :subs (loop repeat n collect (list 0 0 1))))

(defun frequency-response (section z)
  (flet ((c (i) (aref section i)))
    (/ (+ (c 0) (* z (+ (c 1) (* z (c 2)))))
       (- 1 (* z (+ (c 3) (* z (c 4))))))))

(defun coefficients (section)
  (ecase (first section)
    (:peak (apply #'pulse:bell 48000 (rest section)))
    (:ap
     ;; Reversing the denominator preserves magnitude on the unit circle.
     (destructuring-bind (type hz q) section
       (declare (ignore type))
       (let* ((w (* 2d0 pi (/ hz 48000d0))) (c (* -2d0 (cos w))) (a (/ (sin w) (* 2 q))))
         (pulse::section (- 1 a) c (+ 1 a) (+ 1 a) c (- 1 a)))))))

(defun cascade (base sections)
  (if (null sections) base
      (bins (lambda (f)
              (let ((v (if base (aref base (- f 20)) 1d0)) (z (phase-at f (/ 1000d0 48000))))
                (dolist (s sections v) (setf v (* v (frequency-response s z)))))))))

(defun shared-sections (p)
  (loop for cut in (getf p :cuts) collect (apply #'pulse:bell 48000 cut)))

(defun shared-filter (p)
  (cascade (getf p :low-factor) (shared-sections p)))

(defun output-filter (p i shared)
  (cascade shared (mapcar #'coefficients (nth i (getf p :filters)))))

(defun leg-filter (leg shared)
  (let ((gain (* (third leg) (linear (second leg)))) (delay (first leg)))
    (bins (lambda (f)
            (let ((v (* gain (phase-at f delay))))
              (if shared (* v (aref shared (- f 20))) v))))))

(defun transfer (p)
  ;; First element is the optional main filter, followed by S1 through Sn.
  (let ((shared (shared-filter p)))
    (cons (getf p :high-factor) (loop for leg in (legs p) for i from 0
                                      collect (leg-filter leg (output-filter p i shared))))))

(defun check-paths (site factors)
  (unless (= (length (getf site :subs)) (length (rest factors)))
    (error "Measurement and plan have different subwoofer counts")))

(defun combine (s factors &optional omit)
  (check-paths s factors)
  (let* ((main (getf s :main)) (hp (first factors))
         (result (if hp (map 'vector #'* main hp) (copy-seq main))))
    (loop for sub in (getf s :subs) for factor in (rest factors) for j from 0
          unless (member j omit) do
            (dotimes (i 141) (incf (aref result i) (* (aref sub i) (aref factor i)))))
    result))

(defun predict (site plan)
  "Complex pressure at 20..160 Hz, with the original main path as time reference."
  (combine site (transfer plan)))

(defun squared-error (values target &optional (upper 160) weights addend)
  (loop for v across values for aim across target for f from 20
        for i from 0 for e = (- (db (if addend (+ v (aref addend i)) v)) aim)
        while (<= f upper) sum (* (if weights (aref weights i) 1) (/ (* e e) f))))

(defun rms-db (values target &optional (upper 160))
  (sqrt (/ (squared-error values target upper) (loop for f from 20 to upper sum (/ 1d0 f)))))

;;; Pressure cancellation at the listening position. Group sources in a
;;; fixed order so that the three nonnegative dB terms add to the total.
;;; Inputs must share a clock, level and acoustic reference.
(defun group-cancellation (m sources upper &optional right)
  (unless (and (integerp upper) (<= 40 upper 160)) (error "Expected a 40..160 Hz fit limit"))
  (let ((subs (make-array 141)) (mains (make-array 141)) (cross (make-array 141))
        (total (make-array 141)) (sum 0d0) (weight 0d0))
    (dotimes (i 141)
      (let* ((l (aref m i)) (r (if right (aref right i) 0))
             (pair (+ l r)) (s 0) (limit (+ (abs l) (abs r))))
        (dolist (v sources)
          (incf s (aref v i))
          (incf limit (abs (aref v i))))
        ;; Floor cumulative pressure at -120 dB relative to the available
        ;; magnitudes. Fully silent bins have no defined ratio or vote.
        (flet ((loss-at (x)
                 (if (zerop limit) 0d0
                     (max 0d0 (- (db (max 1d-6 (/ x limit))))))))
          (let* ((ss (loss-at (+ (abs l) (abs r) (abs s))))
                 (both (if right (max ss (loss-at (+ (abs pair) (abs s)))) ss))
                 (all (max both (loss-at (abs (+ pair s))))))
            (setf (aref subs i) ss (aref mains i) (- both ss)
                  (aref cross i) (- all both) (aref total i) all)
            (when (and (plusp limit) (<= (+ 20 i) upper))
              (incf weight (/ 1d0 (+ 20 i))) (incf sum (/ all (+ 20 i))))))))
    (list :subs subs :mains mains :cross cross :total total
          :mean-db (when (plusp weight) (/ sum weight)) :upper upper)))

(defun cancellation-curves (m a b upper &optional right)
  (group-cancellation m (list a b) upper right))

(defun cancellation-at (site factors upper)
  (check-paths site factors)
  (let ((m (getf site :main)) (hp (first factors)))
    (group-cancellation (if hp (map 'vector #'* m hp) m)
                        (loop for sub in (getf site :subs) for xf in (rest factors)
                              collect (map 'vector #'* sub xf)) upper)))

(defun cancellation (site plan &key (upper 160))
  "One programme input. dB lost between subs, then against its main, in 20..160 Hz bins."
  (cancellation-at site (transfer plan) upper))

(defun report (room p)
  "One row per position. Baseline is the independent all-on measurement."
  (let ((target (getf room :target)) (factors (transfer p)) (upper (getf room :upper)))
    (loop for s in (getf room :sites) for prediction = (combine s factors)
      collect (list :name (getf s :name) :role (getf s :role)
                    :closure-db (getf s :closure-db) :repeat-db (getf s :repeat-db)
                    :raw-rms (rms-db (getf s :sum) target upper)
                    :model-rms (rms-db (getf s :base) target upper)
                    :trial-rms (rms-db prediction target upper)
                    :cancellation (cancellation-at s factors upper) :prediction prediction))))

(defun model (&key (rise 3d0) (upper 160))
  "Synthetic crossover, path lengths, two resonances and wall returns."
  (labels ((path (index offset level modes echo)
             (let ((sections (loop for cut in modes collect (apply #'pulse:bell 48000 cut))))
               (bins (lambda (f)
                       (let* ((z (phase-at f (/ 1000d0 48000)))
                              (r (* (electrical :lr24 80 f (= index 0))
                                    (linear level) (phase-at f offset)
                                    (+ 1 (* .29d0 (phase-at f echo))))))
                         (dolist (section sections r)
                           (setf r (* r (frequency-response section z)))))))))
           (one (name role x)
             (let* ((main (path 0 (+ 9 (* .4 x)) (* -.6 x) '((129 -5 5)) (+ 4 x)))
                    (a (path 1 (+ 5.3 (* 1.6 x)) (+ -3 (* 1.2 x))
                             (list (list 42 (+ 10 (* 2 x)) 5) '(68 5 7)) (+ 16 (* x 2))))
                    (b (path 2 (- 12.5 (* 1.4 x)) (- -4 x)
                             (list '(42 7 6) (list 68 (- 6 (* 3 x)) 4)) (- 11 x))))
               (measured name role main (list a b) (map 'vector #'+ main a b)))))
    (prepare (list (one "CENTRE" :fit 0) (one "LEFT" :fit -.7d0)
                   (one "RIGHT" :fit .7d0) (one "FRONT" :check .35d0)
                   (one "REAR" :check -1d0))
             :rise rise :reference-db 0d0 :simulated t :upper upper)))

(defun loss (room p)
  (let ((factors (transfer p)) (target (getf room :target)))
    (loop for s in (getf room :train) sum (squared-error (combine s factors) target (getf room :upper) (getf room :weights)))))

(defun remaining-pressures (room p omit)
  ;; For a block of trial outputs keep the mains and every other sub at
  ;; their current complex response. Only training positions vote.
  (let ((xf (transfer p)))
    (loop for site in (getf room :train) collect (combine site xf omit))))

(defun trial-cost (room fixed additions limit)
  (let ((score 0d0))
    (loop for u in fixed for v in additions while (< score limit) do
      (incf score (squared-error u (getf room :target) (getf room :upper) (getf room :weights) v)))
    score))

(defun trial-pressures (room index factor)
  (loop for site in (getf room :train)
        collect (map 'vector #'* (nth index (getf site :subs)) factor)))

(defun align-subs (room initial &optional (steps '(100 20 2)))
  ;; Fine moves on one output never re-evaluate the other filters.
  (let ((best initial) (shared (shared-filter initial)) (d (getf initial :design)))
    (dolist (step steps best)
      (dotimes (index (length (legs best)))
        (let* ((fixed (remaining-pressures room best (list index)))
               (old (nth index (legs best))) (leg old)
               (bank (output-filter initial index shared)))
          (flet ((cost (v limit)
                   (trial-cost room fixed (trial-pressures room index (leg-filter v bank)) limit)))
            (let ((score (cost old most-positive-double-float)))
              (flet ((try-leg (trial)
                       (let ((value (cost trial score)))
                         (when (< value score) (setf score value leg trial)))))
                (destructuring-bind (centre gain polarity) old
                  (dolist (sign (if (= step 100) '(1 -1) (list polarity)))
                    (loop for i from -10 to 10 for ms = (+ centre (/ (* i step) 100))
                          when (and (<= -12 ms 12) (delay-valid d index ms))
                            do (try-leg (list ms gain sign)))))
                (loop for trim from 0 downto -6 do (try-leg (list (first leg) trim (third leg)))))))
          (unless (eq old leg) (setf best (with-leg best index leg))))))))

(defun joint-start (room initial)
  ;; At measured corners precompute the coarse choices for every output.
  ;; Sweep adjacent pairs, closing the ring once. Each comparison includes
  ;; the other speakers, but the number of grids grows linearly with N.
  (let* ((n (length (legs initial))) (d (getf initial :design))
         (best initial) (cost (loss room initial))
         (bank
           (loop for j below n collect
             (loop for ms from -12 to 12 by 2 when (delay-valid d j ms) append
               (loop for trim in '(0 -3 -6) append
                 (loop for sign in '(1 -1) for leg = (list ms trim sign)
                       collect (cons leg (trial-pressures room j (leg-filter leg nil)))))))))
    (if (= n 1)
        (let ((fixed (remaining-pressures room initial '(0))))
          (dolist (a (first bank))
            (let ((v (trial-cost room fixed (cdr a) cost)))
              (when (< v cost) (setf cost v best (with-leg initial 0 (car a)))))))
        (dotimes (i (if (= n 2) 1 n))
          (let* ((j (mod (1+ i) n)) (fixed (remaining-pressures room best (list i j))))
            (dolist (a (nth i bank))
              (let ((base (loop for u in fixed for v in (cdr a) collect (map 'vector #'+ u v))))
                (dolist (b (nth j bank))
                  (let ((score (trial-cost room base (cdr b) cost)))
                    (when (< score cost)
                      (setf cost score best (with-leg (with-leg best i (car a)) j (car b)))))))))))
    best))

(defun peak-bins (room p)
  ;; Rank local excess above target on training rows only. A hole cannot
  ;; nominate a filter centre, even when it dominates squared error.
  (let* ((factors (transfer p)) (train (getf room :train))
         (traces (loop for s in train collect (combine s factors)))
         (excess (bins (lambda (f)
                         (let ((i (- f 20)))
                           (- (/ (loop for v in traces sum (db (aref v i))) (length train))
                              (aref (getf room :target) i)))))))
    (sort (loop for v across excess for i from 0 while (<= (+ i 20) (getf room :upper))
                  when (and (plusp v) (or (= i 0) (> v (aref excess (1- i))))
                            (or (= i (- (getf room :upper) 20)) (>= v (aref excess (1+ i)))))
                  collect (+ i 20))
          #'> :key (lambda (f) (aref excess (- f 20))))))

(defun equalize-subs (room p sections)
  "Fit the shared sub cuts without using :check rows."
  (unless (and (integerp sections) (<= 0 sections 10)) (error "Expected 0..10 sections"))
  (let ((cost (loss room p)))
    (dotimes (round sections p)
      (let ((best p))
        (loop for f in (peak-bins room p) repeat 4 do
          (dolist (gain '(-2 -4 -6))
            (dolist (q '(2 5 9))
              (let ((trial (copy-list p)))
                (setf (getf trial :cuts) (append (getf p :cuts) (list (list f gain q))))
                (let ((value (loss room trial)))
                  (when (< value cost) (setf cost value best trial)))))))
        (when (eq p best) (return p))
        (setf p best)))))

(defun better-plan (room p q)
  (if (< (loss room q) (loss room p)) q p))

(defun refine-plan (room p move-corners)
  ;; A cut also rotates phase. Re-align, then give each section one chance
  ;; per pass to move or disappear. Accept only strictly lower training loss.
  (dotimes (pass 3 p)
    (let ((q (align-subs room p '(20 2))))
      (when move-corners (setf q (design-step room q)))
      (dolist (cut (getf q :cuts))
        (let ((without (copy-list q)))
          (setf (getf without :cuts) (remove cut (getf q :cuts) :count 1))
          (setf q (better-plan room q (equalize-subs room without 1)))))
      (when (eq p q) (return p))
      (setf p q))))

(defun fit (room &key (sections 3) (align t) (design (crossover :ceiling (getf room :upper)
                                                              :floor-hz (min 80 (getf room :upper)))))
  "Joint crossover and sub alignment. Optimized plans never move the main delay."
  (unless (= (getf room :upper) (getf design :ceiling)) (error "Match ROOM upper and crossover ceiling"))
  (let* ((work (copy-list room)) (p (retune (flat-plan (getf room :sub-count)) design))
         (corner (or (getf p :hp) (getf design :floor-hz))))
    (when (eq (getf design :focus) :blend)
      (setf (getf work :weights)
            (bins (lambda (f) (if (<= (/ corner (sqrt 2d0)) f (* corner (sqrt 2d0))) 2 1)))))
    (let* ((single (if align (align-subs work p) p))
           (joint (if align (joint-start work p) p))
           (best (equalize-subs work single sections)))
      ;; Solve the fixed case first. Allowing a different corner must never
      ;; displace a better fixed solution under the same loss function.
      (when align
        (setf best (better-plan work best (equalize-subs work joint sections))
              best (refine-plan work best nil)))
      (when (and (getf p :hp) (plusp (getf design :span)))
        (let ((shifted (design-step work single)))
          (unless (eq shifted single)
            (when align (setf shifted (align-subs work shifted '(20 2))))
            (setf best (better-plan work best (equalize-subs work (design-step work shifted) sections)))))
        (when align
          (let ((shifted (design-step work joint)))
            (unless (eq shifted joint)
              (setf best (better-plan work best (equalize-subs work shifted sections)))))
          (setf best (refine-plan work best t))))
      (cond ((and align (eq (getf design :focus) :decay)) (settle-step room best))
            ((and align (eq (getf design :focus) :summation)) (summation-step room best (plusp sections)))
            (t best)))))

(defun settings (p)
  "Relative delay, trim and polarity for each output in measurement order."
  ;; Only a bare plan needs a common offset. A design already checked each
  ;; change against the output's existing delay.
  (let* ((t0 (if (getf p :design) 0 (- (reduce #'min (legs p) :key #'first :initial-value 0))))
         (outputs (loop for (ms gain sign) in (legs p) collect (list (+ t0 ms) gain sign))))
    (list :main-ms t0 :subs outputs :sub1 (first outputs) :sub2 (second outputs)
          :shared-cuts (getf p :cuts) :filters (getf p :filters) :crossover (crossover-settings p))))

(defun flex-text (p &key sub)
  "Shared sections followed by this output's filters. SUB is one-based."
  (when (and (or sub (some #'identity (getf p :filters)))
             (not (and (integerp sub) (<= 1 sub (length (legs p))))))
    (error "Specify the output with :sub 1, :sub 2, etc."))
  (let ((local (when sub (nth (1- sub) (getf p :filters)))))
    (with-output-to-string (out)
      (loop for section in (append (shared-sections p) (mapcar #'coefficients local)) for n from 1
            do (when (> n 1) (format out ",~%"))
               (format out "biquad~D,~%" n)
               (apply #'format out "b0=~,16F,~%b1=~,16F,~%b2=~,16F,~%a1=~,16F,~%a2=~,16F"
                      (coerce section 'list))))))

(defun position-x (f) (+ 62d0 (* 718d0 (log (/ f 20d0) 8d0))))

(defun sum-label (main n)
  (format nil "~A + ~A" main (case n (1 "S1") (2 "S1+S2") (t (format nil "S1..S~D" n)))))

(defun phasors (s i p closure)
  ;; Display the complex sum in a frame where the main is real and positive.
  (let* ((m (aref (getf s :main) i)) (subs (getf s :subs))
         (rot (if (zerop m) 1 (/ (conjugate m) (abs m))))
         (factors (transfer p))
         (raw (list* 0 m (loop with z = m for v in subs collect (incf z (aref v i)))))
         (main (if (first factors) (* m (aref (first factors) i)) m))
         (trial (if closure (list 0 (aref (getf s :sum) i))
                    (list* 0 main
                           (loop with z = main for v in subs for xf in (rest factors)
                                 collect (incf z (* (aref v i) (aref xf i)))))))
         (scale (/ 105d0 (max 1d-12 (reduce #'max raw :key #'abs) (reduce #'max trial :key #'abs)))))
    (flet ((point (z)
             (let ((value (* z rot scale)))
               (list (+ 971d0 (realpart value)) (- 153d0 (imagpart value))))))
      (scope-line 845 153 1097 153 38)
      (scope-line 971 38 971 268 38)
      (cl-user::circle '(971 153) 105 53)
      (polyline (mapcar #'point raw) 133)
      (layer :width 1.65 (polyline (mapcar #'point trial) 255))
      (layer :width 4
        (loop for z in raw do (scope-dot (first (point z)) (second (point z)) 156))
        (loop for z in trial do (scope-dot (first (point z)) (second (point z)) 255)))
      (cl-user::circle (point (car (last trial))) 5 255)
      (scope-label 971 292 (if closure "SUM / MEASURED" (sum-label "M" (length subs)))))))

(defun chart (s row target hz ref p closure)
  (let* ((i (- hz 20)) (x (position-x hz)) (total (getf s :sum))
         (a (if closure (getf s :base) total))
         (b (if closure total (getf row :prediction)))
         (extent (max 15 (* 5 (ceiling (min 45
                      (max (loop for v across a maximize (abs (- (db v) ref)))
                           (loop for v across b maximize (abs (- (db v) ref))))) 5)))))
    (labels ((y (v) (- 153d0 (* 110d0 (min 1 (max -1 (/ (- v ref) extent))))))
             (line (values ink)
               (polyline (loop for z across values for f from 20 collect (list (position-x f) (y (db z)))) ink)))
      (scope-label 62 14 (format nil "~D Hz   ~A ~,1F   ~A ~,1F dB" hz
                                 (if closure "ADD" "SUM") (- (db (aref a i)) ref)
                                 (if closure "MIC" "PLAN") (- (db (aref b i)) ref))
                   :align :left :ink 255)
      (scope-label 780 14 (format nil "AIM ~,1F" (- (aref target i) ref)) :align :right)
      (scope-label 971 14
                   (if (getf s :repeat-db)
                       (format nil "RES ~A  REP ~,1F" (residual s) (getf s :repeat-db))
                       (format nil "RES ~A dB" (residual s))))
      (loop for d from (- extent) to extent by (if (> extent 25) 10 5) do
        (let ((h (y (+ d ref))))
          (scope-line 62 h 780 h 31)
          (scope-label 50 h d :align :right)))
      (dolist (tick '(20 25 32 40 50 63 80 100 125 160))
        (scope-line (position-x tick) 268 (position-x tick) 274 154)
        (scope-label (position-x tick) 292 tick))
      (scope-label 50 292 "Hz" :align :right)
      (scope-line 62 (y (aref target 0)) 780 (y (aref target 140)) 86)
      (scope-line x 38 x 266 91)
      (line a 142)
      (layer :width 1.6 (line b 255))
      (layer :width 5
        (scope-dot x (y (db (aref a i))) 149)
        (scope-dot x (y (db (aref b i))) 255))
      (phasors s i p closure))))

(defun residual (s)
  (let ((value (getf s :closure-db)))
    (if (<= value -120) "<-120" (format nil "~,1F" value))))

(defun short-name (name)
  (let* ((dash (cond ((eql 0 (search "fit-" name :test #'char-equal)) 4)
                     ((eql 0 (search "check-" name :test #'char-equal)) 6)
                     (t 0)))
         (tag (subseq name dash)) (n (length tag)))
    (if (> n 11) (concatenate 'string (subseq tag 0 7) "~" (subseq tag (- n 3))) tag)))

(defun strips (sites rows at target hz closure)
  ;; Fixed +/-12 dB about the target for each small trace.
  (let* ((first (* 6 (floor at 6))) (count (min 6 (- (length sites) first)))
         (step (floor 192 count)) (scale (/ (- step 8) 24d0)))
    (loop for row in (nthcdr first rows) for site in (nthcdr first sites)
          for j from first for y from (+ 315 (floor step 2)) by step repeat 6
          for ink = (if (= at j) 255 155)
          for left = (if closure (getf site :base) (getf site :sum))
          for right = (if closure (getf site :sum) (getf row :prediction)) do
      (flet ((trace-line (values color)
               (polyline (loop for v across values for goal across target for f from 20
                               collect (list (position-x f) (- y (* scale (min 12 (max -12 (- (db v) goal))))))) color)))
        (scope-label 50 y (1+ j) :align :right :ink ink)
        (scope-line 62 y 780 y 46)
        (trace-line left 88)
        (trace-line right ink)
        (scope-label 798 y (format nil "~A ~A" (if (eq (getf row :role) :check) "TEST" "FIT ")
                                  (short-name (getf row :name)))
                     :ink ink :align :left)
        (scope-label 1126 y (if closure (format nil "~A dB" (residual row))
                                (format nil "~,1F -> ~,1F" (getf row :raw-rms) (getf row :trial-rms)))
                     :align :right :ink ink)))
    (scope-line (position-x hz) 315 (position-x hz)
                (+ 312 (* step count)) 110)))

(defun leg-text (name leg)
  (destructuring-bind (ms gain sign) leg
    (format nil "~A ~,2F ms ~A dB ~A" name (float ms 1d0) (cl-user::graph-number gain)
            (if (= sign 1) "+" "-"))))

(defun leg-summary (p active)
  (let* ((all (legs p)) (n (length all)))
    (case n
      (1 (leg-text "S1" (first all)))
      (2 (format nil "~A   ~A" (leg-text "S1" (first all)) (leg-text "S2" (second all))))
      (t (leg-text (format nil "S~D/~D" active n) (nth (1- active) all))))))

(defun sheet (p)
  (let ((r (settings p)))
    (apply #'text
      (append (filter-sheet p)
              (list (format nil " MAIN   ~,2F ms added" (float (getf r :main-ms) 1d0)))
              (loop for leg in (getf r :subs) for j from 1
                    collect (leg-text (format nil " SUB ~D " j) leg))
              (loop for bank in (getf r :filters) for i from 1 append
                (loop for (kind hz . args) in bank collect
                  (format nil " SUB ~D  ~A  ~D Hz   ~AQ ~A" i kind hz
                          (if (eq kind :ap) "" (format nil "~A dB   " (first args)))
                          (cl-user::graph-number (car (last args))))))
              (list "" " SHARED PEQ      Hz       dB        Q")
              (loop for (f gain q) in (getf r :shared-cuts) for i from 1
                    collect (format nil "    ~2D       ~6D    ~5D    ~5D" i f gain q))))))

(defun cancellation-view (loss hz left right top bottom)
  ;; The height of each layer is one source of cancellation, in dB.
  (let* ((total (getf loss :total)) (sub (getf loss :subs)) (mm (getf loss :mains))
         (i (- hz 20)) (mean (getf loss :mean-db))
         (step (max 1 (ceiling (reduce #'max total) 3))))
    (labels ((x (f) (+ left (* (- right left) (/ (log (/ f 20d0)) (log 8d0)))))
             (y (v) (- bottom (* (- bottom top) (/ v (* step 3d0)))))
             (draw (values ink line)
               (let ((points (loop for v across values for f from 20 collect (list (x f) (y v)))))
                 (scope-fill (append (list (list left bottom)) points (list (list right bottom))) ink)
                 (polyline points line))))
      (dotimes (j 4)
        (let ((v (* j step)))
          (scope-label (- left 13) (y v) v :align :right)
          (scope-line left (y v) right (y v) 41)))
      (draw total 66 255)
      (when (some #'plusp mm) (draw (map 'vector #'+ sub mm) 39 166))
      (draw sub 21 128)
      (scope-line (x hz) top (x hz) bottom 148)
      (cl-user::circle (list (x hz) (y (aref total i))) 4 255)
      (scope-label left (+ bottom 24)
                   (format nil "CANCELLATION   ~D Hz   ~,2F dB" hz (aref total i))
                   :align :left :ink 218)
      (when mean (scope-label right (+ bottom 24) (format nil "20-~D Hz   AVG ~,2F dB" (getf loss :upper) mean)
                              :align :right :ink 255)))))

(defun cancellation-table (before after hz top &optional stereo)
  (let ((i (- hz 20)))
    (flet ((line (y label a b ink)
             (scope-label 794 y label :align :left :ink ink)
             (scope-label 1058 y a :align :right :ink ink)
             (scope-label 1130 y b :align :right :ink ink)))
      (line top (format nil "~D Hz    LOSS dB" hz) "BEFORE" "PLAN" 207)
      (loop for (key label ink) in '((:subs "Between subs" 150) (:mains "Between mains" 183)
                                     (:cross "Mains / subs" 224) (:total "Total" 255))
            for y from (+ top 31) by 31 when (or stereo (not (eq key :mains))) do
        (line y label (format nil "~,2F" (aref (getf before key) i))
                      (format nil "~,2F" (aref (getf after key) i)) ink)))))

(defun display (room &key initial (sections 3) design)
  (let* ((sites (getf room :sites)) (nsubs (getf room :sub-count)) (at 0) (hz 68) (show nil) (active 1)
         (options (or design (getf initial :design) (crossover :ceiling (getf room :upper)
                            :floor-hz (min 80 (getf room :upper)))))
         (paths nil) (focus nil) (series nil) (source-row nil)
         (menu nil) (time nil) (vectors (eq (getf options :focus) :summation))
         (closure (not initial)) (p (or initial (retune (flat-plan nsubs) options))) (rows (report room p))
         (ref (getf room :reference-db)) (target (getf room :target)))
    (labels ((accept (new) (setf p new rows (report room p) closure nil))
             (configure ()
               (setf menu
                 (design-view options (getf room :rise)
                   (lambda (d rise)
                     (let* ((data (prepare sites :rise rise :upper (getf d :ceiling)
                                     :curve (getf room :curve) :reference-db (getf room :fixed-ref)
                                     :simulated (getf room :sim)))
                            (new (fit data :sections sections :design d)))
                       (setf room data options d target (getf room :target) ref (getf room :reference-db)
                             vectors (eq (getf d :focus) :summation) time nil show nil menu nil)
                       (accept new)))
                   (lambda () (setf menu nil)) :proposed p)))
             (nudge (key)
               (let* ((id (1- active)) (leg (copy-list (nth id (legs p)))))
                 (case key
                   (:pageup (incf (car leg) 1/10)) (:pagedown (decf (car leg) 1/10))
                   (:g (setf (second leg) (min 0 (1+ (second leg)))))
                   (:h (setf (second leg) (max -12 (1- (second leg)))))
                   (:i (setf (third leg) (- (third leg)))))
                 (when (and (<= -15 (car leg) 15) (delay-valid options id (car leg)))
                   (accept (with-leg p id leg)))))
             (responses (s)
               (let ((row (nth at rows)))
                 (unless (eq row source-row)
                   (setf series (path-series room s p (getf s :sum) (getf row :prediction))
                         source-row row))
                 (path-view series hz
                            (sum-label (first (find s (seat-mains sites s) :key #'second)) nsubs) focus)))
             (panel ()
               (let ((s (nth at sites)))
                 (stack
                   (if show (stack (sheet p)
                                   (scope :width 1152 :height 40 :name "room-back"
                                     (scope-label 576 20 "Back" :ink 225)))
                       (scope :width 1152 :height 552 :name "room"
                         (cond (paths (responses s))
                               (time (time-view s p (getf room :upper)))
                               (t (chart s (nth at rows) target hz ref p closure)
                                  (if (and vectors (not closure))
                                      (let ((loss (getf (nth at rows) :cancellation)))
                                        (cancellation-view loss hz 62 780 328 474)
                                        (cancellation-table (cancellation s (flat-plan nsubs) :upper (getf room :upper))
                                                            loss hz 336))
                                      (strips sites rows at target hz closure))))
                         (loop for label in '("Crossover" "Optimize" "Sum / Plan" "F Paths" "Cancellation" "Settling" "Settings")
                               for n from 0 do (scope-label (* (+ n 1/2) 1152/7) 535 label
                                                           :ink (if (and paths (= n 3)) 255 185)))))
                   (dim (format nil " ~A   ~D PEQ~A    ~A" (leg-summary p active)
                                (length (getf p :cuts))
                                (with-output-to-string (out)
                                  (loop for bank in (getf p :filters) for i from 1 when bank do
                                    (format out "   S~D~{ ~A~}" i (mapcar #'first bank))))
                                (if (getf p :hp) (format nil "HP ~D  LP ~D Hz" (getf p :hp) (getf p :lp))
                                    "HP / LP fixed")))
                   (inverse (format nil " ROOM  ~A  ~A  ~D/~D ~A  ~A  ~D Hz   S~D   REF ~,1F dB"
                                    (if (getf room :sim) "SIM" "IR")
                                    (cond (show "FLEX") (paths "PATHS") (time "TAIL") (closure "SUM") (vectors "CANCEL") (t "PLAN"))
                                    (1+ at) (length sites) (getf s :name)
                                    (if (eq (getf s :role) :fit) "FIT" "TEST")
                                    hz active ref)))))
             (paint () (or menu (panel)))
             (event (key x y part)
               (case key
                 ((:left :wheel-down) (setf hz (max 20 (1- hz))))
                 ((:right :wheel-up) (setf hz (min 160 (1+ hz))))
                 (:up (setf at (mod (1- at) (length sites))))
                 (:down (setf at (mod (1+ at) (length sites))))
                 (:click (when (equal part "room")
                           (when (<= 62 x 780)
                             (setf hz (round (* 20 (expt 8d0 (/ (- x 62) 718d0))))))
                           (when (and paths (>= x 794))
                             (setf focus (path-pick series focus y x)
                                   active (or (focused-sub focus) active)))
                           (when (and (not paths) (or closure (not vectors)) (<= 315 y 506))
                             (let* ((start (* 6 (floor at 6))) (n (min 6 (- (length sites) start))))
                               (setf at (+ start (min (1- n) (floor (- y 315) (floor 192 n)))))))))
                 (:x (configure))
                 (:f (setf paths (not paths) focus nil show nil))
                 (:v (setf vectors (or paths time closure (not vectors)) paths nil time nil closure nil show nil))
                 (:d (setf time (or paths (not time)) paths nil show nil))
                 (:a (accept (fit room :sections sections :design options)) (setf show nil time nil))
                 (:c (setf closure (or paths (not closure)) paths nil show nil time nil))
                 (:p (setf show (not show)))
                 (:r (accept (retune (flat-plan nsubs) options)))
                 ((:d1 :d2 :d3 :d4 :d5 :d6 :d7 :d8 :d9 :1 :2 :3 :4 :5 :6 :7 :8 :9)
                  (let* ((name (symbol-name key)) (i (digit-char-p (char name (1- (length name))))))
                    (when (<= i nsubs)
                      (setf active i)
                      (when paths (setf focus (format nil "Sub ~D" i))))))
                 ((:pageup :pagedown :g :h :i) (nudge key))))
             (receive (key x y part)
               (cond (menu (cl-user::operate menu key x y part))
                     ((and show (eq key :click) (equal part "room-back")) (setf show nil))
                     ((and (eq key :click) (equal part "room") (>= y 518))
                      (event (nth (min 6 (floor x 1152/7)) '(:x :a :c :f :v :d :p)) x y part))
                     ((and time (not paths) (eq key :click)) nil)
                     (t (event key x y part)))))
      (live #'paint #'receive))))

(in-package :cl-user)

(defun bass-room (&key directory rise reference-db (sections 3) design)
  (let* ((saved (when directory (room:project-design directory)))
         (d (or design (first saved)
                (if directory (room:crossover)
                    (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)))))
         (lift (or rise (second saved) 3d0))
         (room (if directory
                   (room:prepare (room:read-sites directory) :rise lift :reference-db reference-db
                                 :upper (getf d :ceiling))
                   (room:model :rise lift :upper (getf d :ceiling)))))
    (room:display room :initial (unless directory (room:fit room :sections sections :design d))
                  :design d :sections sections)))
