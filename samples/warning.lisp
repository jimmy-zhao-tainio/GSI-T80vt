;; How much warning did we really have? All times are observed ordinal steps.
;; The two readers share a subject, a decision interval and a sample cursor.

(defun lead-class (notice onset interval)
  (cond ((null notice) :absent)
        ((>= (- onset notice) interval) :early)
        (t :late)))

(defun lead-field (classes)
  (let ((p (plot 455 154 "cases")))
    (labels ((cross (x y r ink)
               (line p (- x r) y (+ x r) y ink)
               (line p x (- y r) x (+ y r) ink)))
      (loop for i below (length classes)
            for x = (+ 3 (* 7 (mod i 65)))
            for y = (+ 3 (* 7 (floor i 65))) do
              (case (aref classes i)
                (:absent (dot p x y 125))
                (:late   (cross x y 2 170))
                (:early  (loop for d from -1 to 1 do
                           (line p (- x 1) (+ y d) (+ x 1) (+ y d) 247)))))
      p)))

(defun lead-mark (field selected)
  (let ((p (snapshot field))
        (x (+ 3 (* 7 (mod selected 65))))
        (y (+ 3 (* 7 (floor selected 65)))))
    (loop for d in '(-1 1) do
      (line p (+ x (* d 4)) y (+ x (* d 17)) y 255)
      (line p x (+ y (* d 4)) x (+ y (* d 17)) 255))
    (loop for d in '(-3 3) do
      (line p (- x 3) (+ y d) (+ x 3) (+ y d))
      (line p (+ x d) (- y 3) (+ x d) (+ y 3)))
    p))

(defun lead-scope (duration reference rule warning onset at)
  (let ((p (plot 480 156 "steps")))
    (flet ((xx (i) (+ 2 (* 4 i)))
           (yy (ms) (- 146 (* 0.7d0 (- ms 60))))
           (limit (ref) (+ (* ref (fourth rule)) (fifth rule))))
      (loop for ms from 80 to 240 by 40 do
        (line p 0 (yy ms) 479 (yy ms) 51))
      (loop for i from 0 below 120 by 10 do
        (line p (xx i) 4 (xx i) 151 47))
      (loop for i below 120 for ms = (aref duration i)
            for ref = (aref reference i) do
        (when (and ref ms)
          (line p (xx i) (yy ms) (xx i) 146
                (if (> ms (limit ref)) 160 60)))
        (when (and ms (plusp i) (aref duration (1- i)))
          (line p (xx (1- i)) (yy (aref duration (1- i))) (xx i) (yy ms)))
        (when ref
          (line p (- (xx i) 1) (yy (limit ref)) (1+ (xx i)) (yy (limit ref)) 185)))
      (line p (xx onset) 4 (xx onset) 151 181)
      (when warning
        (loop for y from 3 to 151 by 6 do
          (line p (xx warning) y (xx warning) (+ y 2))))
      (let ((x (xx at)))
        (line p x 0 x 155)
        (line p (- x 3) 2 (+ x 3) 2))
      p)))

;; A policy owns its readings and cache. No event handler has to know
;; how to load a recording or how many panels share its cursor.
(defun lead-panel (record cases names starts selected interval at)
  (let ((warnings (confirmations record "slow"))
        (test (rule record "slow"))
        subject duration reference classes budget field)
    (lambda ()
      (let* ((position (cursor-value selected))
             (i (aref cases position))
             (name (aref names i))
             (step (cursor-value at))
             (onset (aref starts i))
             (notice (aref warnings i)))
        (unless (eql budget (cursor-value interval))
          (setf budget (cursor-value interval)
                classes (map 'vector
                             (lambda (k) (lead-class (aref warnings k) (aref starts k) budget))
                             cases)
                field (lead-field classes)))
        (unless (equal subject name)
          (setf duration (readings record name "duration")
                reference (readings record name "reference")
                subject name))
        (stack
          (text (format nil "~a ~4d early ~3d late ~4d absent"
                        (pin record) (count :early classes)
                        (count :late classes) (count :absent classes)))
          (lead-mark field position)
          (dim (format nil "~a/slow/~a   ~a" (pin record) name (aref classes position)))
          (text (format nil "Warning ~3a   onset ~3d   lead ~a steps"
                        (or notice "-") onset (if notice (- onset notice) "-")))
          (lead-scope duration reference test notice onset step)
          (dim (format nil "t ~3d    measured ~3a ms   limit ~5a ms"
                       step (if (aref duration step) (round (aref duration step)) "?")
                       (if (aref reference step)
                           (format nil "~,1f" (+ (* (fourth test) (aref reference step))
                                                 (fifth test)))
                           "?"))))))))

(defun warning-desk (file)
  (let* ((a (study file "main@2"))
         (b (study file "tight@2"))
         (names (subjects a))
         (starts (onsets a "backlog"))
         (cases (coerce (loop for i below (length starts)
                              when (aref starts i) collect i) 'vector))
         (changes (let ((first (confirmations a "slow"))
                        (second (confirmations b "slow")))
                    (map 'vector (lambda (i) (not (eql (aref first i) (aref second i)))) cases)))
         (home (position (position "q00056" names :test #'equal) cases))
         (selected (cursor home))
         (interval (cursor 5))
         (at (cursor 15))
         (left (lead-panel a cases names starts selected interval at))
         (right (lead-panel b cases names starts selected interval at)))
    (unless (and home (equalp names (subjects b)) (equalp starts (onsets b "backlog"))
                 (<= (length cases) (* 65 22)))
      (error "Expected the qualification cohort at revision 2"))
    (labels ((pick (n)
               (when (< -1 n (length cases))
                 (setf (cursor-value selected) n
                       (cursor-value at) (aref starts (aref cases n)))))
             (advance (dir)
               (loop for k from 1 to (length cases)
                     for n = (mod (+ (cursor-value selected) (* k dir)) (length cases))
                     when (aref changes n) return (pick n)))
             (draw ()
               (stack
                 (text (format nil "~d subjects    ~d backlogs    response ~2d steps    ~a"
                               (length names) (length cases) (cursor-value interval)
                               (aref names (aref cases (cursor-value selected)))))
                 (dim "")
                 (row (funcall left) (funcall right))))
             (event (key x y part)
               (case key
                 (:home (setf (cursor-value interval) 5)
                        (pick home) (setf (cursor-value at) 15))
                 (:left (advance -1))
                 (:right (advance 1))
                 ((:up :wheel-up) (when (< (cursor-value interval) 120) (incf (cursor-value interval))))
                 ((:down :wheel-down) (when (plusp (cursor-value interval)) (decf (cursor-value interval))))
                 (:pageup (when (plusp (cursor-value at)) (decf (cursor-value at))))
                 (:pagedown (when (< (cursor-value at) 119) (incf (cursor-value at))))
                 (:click (cond ((equal part "cases") (pick (+ (floor x 7) (* 65 (floor y 7)))))
                               ((equal part "steps") (setf (cursor-value at) (floor x 4))))))))
      (live #'draw #'event))))

(warning-desk (or (first *arguments*)
                  (find-if #'probe-file
                           (list (beside-source "../qualification.gsi")
                                 "out/qualification.gsi" "qualification.gsi"))
                  (error "Missing qualification.gsi")))
