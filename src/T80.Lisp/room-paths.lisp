;;; The same logarithmic frequency cursor follows three different quantities.
;;; Only the first and last panels use the acoustic reference level.
(in-package :t80-room)

(defparameter *main-ids*
  '(("L" "Left") ("R" "Right") ("C" "Centre") ("SL" "Side L") ("SR" "Side R")))

(defun seat-mains (sites selected)
  ;; Only group the exact directory IDs written by Setup. Arbitrary IR
  ;; imports and the separate positions in MODEL stand on their own.
  (let* ((name (getf selected :name))
         (prefix (if (eq :fit (getf selected :role)) "fit-M" "check-M"))
         (k (length prefix)))
    (if (and (> (length name) (+ k 2)) (string-equal prefix name :end2 k)
             (find (char name k) "123456789") (char= (char name (1+ k)) #\-)
             (assoc (subseq name (+ k 2)) *main-ids* :test #'string-equal))
        (loop for (id label) in *main-ids*
              for full = (concatenate 'string (subseq name 0 (+ k 2)) id)
              for site = (find full sites :test #'string-equal :key (lambda (s) (getf s :name)))
              when (and site (eq (getf site :role) (getf selected :role)))
                collect (list label site))
        (list (list "Main" selected)))))

(defun sub-ink (j)
  (nth (mod (1- j) 6) '(248 142 201 107 228 174)))

(defun focused-sub (name)
  (when (and name (eql 0 (search "Sub " name))) (parse-integer name :start 4)))

(defun path-series (room selected p before prediction &optional replay)
  ;; Solo levels are for the unattenuated input. Paired mains share this
  ;; magnitude display only. Each prediction has its own timing reference.
  (let* ((ref (getf room :reference-db)) (mains (seat-mains (getf room :sites) selected))
         (factors (transfer p)))
    (check-paths selected factors)
    (flet ((relative (v) (map 'vector (lambda (z) (- (db z) ref)) v))
           (change (name v ink)
             (list name (map 'vector #'db v) ink :line v)))
      (list
        (append (loop for (name site) in mains for ink in '(255 145 206 174 114)
                      for kind in '(:line :line :dots :line :dots)
                      collect (list name (relative (getf site :main)) ink kind))
                (loop for v in (getf selected :subs) for j from 1
                      collect (list (format nil "Sub ~D" j) (relative v)
                                    (sub-ink j) :marked)))
        (cons (change (if (cdr mains) "Mains" "Main")
                      (or (first factors) (make-array 141 :initial-element 1d0)) 169)
              (loop for v in (rest factors) for j from 1
                    collect (change (format nil "Sub ~D" j) v (sub-ink j))))
        (append (list (list "Before" (relative before) 125 :line)
                      (list "Projected" (relative prediction) 255 :strong))
                (when replay (list (list "Replay" (relative replay) 235 :rings)))
                (list (list "Target" (map 'vector (lambda (v) (- v ref)) (getf room :target)) 168 :dots)))))))

(defun path-range (panel curves)
  ;; Start with stable scales for comparing presets. Expand for deep nulls
  ;; or high peaks. Round outward and include the zero reference throughout.
  (destructuring-bind (lo hi increment) (nth panel '((-40 10 10) (-12 3 3) (-12 12 6)))
    (dolist (curve curves)
      (setf lo (min lo (reduce #'min (second curve)))
            hi (max hi (reduce #'max (second curve)))))
    (let ((step (loop for d in '(1 2 3 4 5 6 10 12 15 20 24 30 40 60 80 100 120)
                      when (and (>= d increment) (<= (- (ceiling hi d) (floor lo d)) 6))
                        return d finally (return (ceiling (- hi lo) 4)))))
      (list (* step (floor lo step)) (* step (ceiling hi step)) step))))

(defun path-bands (series)
  ;; Reserve a full VGA line per correction even on the six-sub layout.
  (case (length (second series))
    ((2 3 4) '((17 171) (200 311) (343 475)))
    (5 '((17 171) (200 326) (355 475)))
    (6 '((17 150) (178 330) (357 475)))
    (t '((17 141) (167 344) (370 475)))))

(defun path-columns (panel count)
  (if (and (zerop panel) (> count 6)) 2 1))

(defun path-legend-y (band columns count n)
  (+ (first band) (* (1+ (floor n columns)) (/ (- (second band) (first band)) (ceiling count columns)))))

(defun path-pick (series focus y &optional (x 810))
  (loop for curves in series for panel from 0 for band in (path-bands series)
        for cols = (path-columns panel (length curves)) do
    (loop for (name) in curves for n from 0
          when (and (or (= cols 1) (= (mod n 2) (if (< x 965) 0 1)))
                    (< (abs (- y (path-legend-y band cols (length curves) n))) 11)) do
            (return-from path-pick (unless (equal name focus) name)))))

(defun compact-source (name)
  (or (first (find name *main-ids* :key #'second :test #'equal))
      (let ((n (focused-sub name))) (if n (format nil "S~D" n) name))))

(defun path-focus (name focus)
  ;; A single electrical correction serves all of the mains.
  (flet ((main-p (label) (find label *main-ids* :key #'second :test #'equal)))
    (or (equal name focus)
        (and (equal name "Mains") (main-p focus))
        (and (equal focus "Mains") (main-p name)))))

(defun path-panel (panel curves hz title detail focus band)
  (let* ((top (first band)) (bottom (second band)) (cols (path-columns panel (length curves)))
         (i (- hz 20)) (x (position-x hz)) (marked (remove-if-not (lambda (c) (path-focus (first c) focus)) curves)))
    (destructuring-bind (lo hi step) (path-range panel curves)
      (labels ((y (v) (- bottom (* (- bottom top) (/ (- v lo) (- hi lo)))))
               (draw (points kind ink)
                 (case kind
                   (:rings (dolist (pt points) (cl-user::circle pt 3.2 ink)))
                   (:dots (layer :width 2 (cl-user::point-cloud points ink)))
                   (:strong (layer :width 1.7 (polyline points ink)))
                   (:marked
                    (polyline points ink)
                    (layer :width 3.4
                      (loop with last-x = -100 for (u v) in points
                            when (>= (- u last-x) 34) do (scope-dot (setf last-x u) v ink))))
                   (t (polyline points ink))))
               (spacing (kind) (case kind (:dots 6) (:rings 22) (t 0)))
               (trace-one (curve)
                 (destructuring-bind (name values ink kind &optional phases) curve
                   (declare (ignore name phases))
                   (let ((stride (spacing kind)) (last-x -100))
                     (draw (loop for f from 20 for v across values for u = (position-x f)
                                 when (>= (- u last-x) stride) collect (list (setf last-x u) (y v)))
                           (if (and (member curve marked) (member kind '(:line :dots))) :strong kind)
                           (cond ((null marked) ink) ((member curve marked) 255) (t 60)))
                     (when (or (member curve marked) (and (null marked) (not (member kind '(:dots :rings)))))
                       (layer :width 5 (scope-dot x (y (aref values i)) (if marked 255 ink))))))))
        (loop for d from lo to hi by step do
          (scope-label 49 (y d) d :align :right)
          (scope-line 62 (y d) 780 (y d) (if (zerop d) 78 31)))
        (scope-line x top x bottom 121)
        (scope-label 809 top title :align :left :ink 246)
        (scope-label 1040 top detail :align :right :ink 189)
        (scope-label 1130 top "dB" :align :right :ink 189)
        (loop for curve in curves for (name values ink kind phases) = curve
              for n from 0 for cy = (path-legend-y band cols (length curves) n)
              for left = (+ 810 (* 169 (mod n cols)))
              for right = (if (= cols 1) 1130 (+ left 151))
              for tone = (cond ((member curve marked) 255) (marked 114) (t (max ink 156))) do
          (unless (member curve marked) (trace-one curve))
          (draw (case kind
                  (:rings (list (list 814 cy) (list 829 cy) (list 844 cy)))
                  (:dots (loop for u from left to (+ left (if (= cols 1) 36 23)) by 6 collect (list u cy)))
                  (t (list (list left cy) (list (+ left (if (= cols 1) 36 23)) cy))))
                kind (if (member curve marked) 255 ink))
          (when (member curve marked) (scope-line (- left 9) (- cy 7) (- left 9) (+ cy 7) 255))
          (if (= cols 1)
              (scope-label 862 cy name :align :left :ink tone)
              (scope-label (+ left 33) cy (compact-source name) :align :left :ink tone))
          (when phases
            (scope-label 1040 cy (round (* (/ 180d0 pi) (phase (aref phases i))))
                         :align :right :ink tone))
          (let ((v (aref values i)))
            (scope-label right cy (format nil "~,2F" (if (< (abs v) .005d0) 0d0 v))
                         :align :right :ink tone)))
        (mapc #'trace-one marked)))))

(defun path-view (series hz route focus)
  (let ((bands (path-bands series)))
    (path-panel 0 (first series) hz "ISOLATED" (format nil "~D Hz" hz) focus (first bands))
    (path-panel 1 (second series) hz "CORRECTION" "Phase deg" focus (second bands))
    (path-panel 2 (third series) hz "SUM" route focus (third bands)))
  (scope-label 31 498 "Hz" :align :right)
  (dolist (f '(20 25 32 40 50 63 80 100 125 160))
    (scope-line (position-x f) 475 (position-x f) 481 133)
    (scope-label (position-x f) 498 f)))

(in-package :cl-user)
