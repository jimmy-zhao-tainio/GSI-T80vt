;; The chart library is part of the T80 image. This file supplies the
;; demonstration data, browser and Vi command.
(in-package :cl-user)

;; Example fixtures. All geometry above is independent of these inputs.
(defun bi-example-series ()
  (loop for label in '("Join" "Exists" "Filter" "Lookup" "Merge" "Group" "Sort" "Bind")
        for values in '((4 6 8 6 10 14 18 12 16 22 21 24 20 18 25 31 33 32)
                        (2 3 2 4 5 7 11 14 9 10  7  8 11 16 17 20 15 13)
                        (3 4 6 7 8 5  4  6 9 14 19 21 26 25 22 15 12 19)
                        (2 2 3 3 2 4  9  9 8 11 11 12 13 10  8  7 12 13)
                        (1 2 2 3 4 8  6  5 7 13  9 10 16 17 12 14 19 20)
                        (3 2 4 4 5 6  5  8 7  4  8  7  9 11 14 16 18 15)
                        (1 1 1 2 3 3  6  4 3  5  3  6  5  7 10 11  9  8)
                        (2 1 1 3 2 1  3  8 9  6 12 14 15  9  6 11 12 14))
        collect (list :label label :id label :values values)))

(defun bi-example-paths ()
  '((:path ("Mixed" "No match" "Error") :weight 16)
    (:path ("Same type" "No match" "No match") :weight 14)
    (:path ("Same type" "Match" "Match") :weight 6)
    (:path ("Has null" "No match" "No match") :weight 13)))

(defun bi-example-pairs ()
  (let ((vals '(-1 0 1 "1" 2 "2" nil)))
    (loop for a in vals append
      (loop for b in vals collect
        (let* ((x (if a (prin1-to-string a) "NULL")) (y (if b (prin1-to-string b) "NULL"))
               (match (if (and a (equal a b)) "Match" "No match"))
               (fail (and a b (not (eq (numberp a) (numberp b))))))
          (list :label (format nil "~A / ~A" x y) :x x :y y :a match
                :b (if fail "ValueKindMismatch" match)))))))

(defun bi-example (kind)
  (case kind
    ((:ribbon :stream :stacked-column :braid :line :small-multiples :parallel-coordinates :area :heatmap)
     (bi-example-series))
    (:strata
     (loop for k below 22 collect
       (list :label (format nil "Revision ~D" (1+ k)) :values
             (loop for j below 36 collect
               (round (* 100 (+ (exp (- (expt (/ (- j 9 (* .36d0 k)) 3d0) 2)))
                                (* .6d0 (exp (- (expt (/ (- j 24 (* .1d0 k)) 2.4d0) 2)))))))))))
    (:sankey (bi-example-paths))
    (:decomposition-tree
     '((:path ("Cases" "Stable" "Match") :weight 6)
       (:path ("Cases" "Stable" "No match") :weight 27)
       (:path ("Cases" "Different" "Integer-text") :weight 8)
       (:path ("Cases" "Different" "Text-integer") :weight 8)))
    ((:fork :pair) (bi-example-pairs))
    ((:bubble :scatter)
     (loop for i from 1 to 25 collect
       (list :label (format nil "Method ~D" i) :x (+ 3 (mod (* i 13) 37))
             :y (+ 1 (mod (+ (* i i) (* 7 i)) 27)) :weight (+ 1 (mod (* 11 i) 29)))))
    ((:treemap :marimekko)
     (loop for g in '("Core" "SQL" "CLI" "Model" "Runtime") for n from 0 append
        (loop for name in '("Add" "Edit" "Read" "Drop") for i from 1
              collect (list :label name :group g :weight (+ 5 (mod (* (+ 5 n) i i) 26))))))
    ((:beeswarm :histogram) (loop for n below 4 append
       (loop for i below 26 collect
         (list :label (format nil "Case ~D" (+ 1 i (* n 26))) :group (nth n '("Join" "Lookup" "Exists" "Filter"))
               :value (+ 3 (* 12 n) (mod (* i 13) 18) (mod (* i i) 12))))))
    (:dumbbell
     (loop for v in (bi-example-series) for j from 0 collect
        (list :label (getf v :label) :values (list (nth (+ 3 j) (getf v :values)) (nth 14 (getf v :values))))))
    ((:grouped-column :box-plot :radar)
     (loop for row in (subseq (bi-example-series) 0 4)
           collect (list :label (getf row :label) :values (subseq (getf row :values) 0 7))))
    ((:pie :donut :bullet)
     (loop for name in '("Join" "Exists" "Filter" "Lookup" "Merge" "Group")
           for value in '(41 25 15 11 8 6) for target in '(36 27 20 8 14 9)
           collect (list :label name :value value :target target)))
    (:candlestick
     (loop for price = 100 then close for i below 30
           for close = (+ price (- (mod (+ 5 (* i i)) 13) 4))
           collect (list :label (1+ i) :open price :high (+ (max price close) 3)
                         :low (- (min price close) 2) :close close)))
    ((:bar :column :waterfall) (loop for name in '("Base" "Added" "Removed" "Reused" "Excluded" "New" "Retired")
                     for n in '(28 13 -9 16 -11 8 -4) collect (list :label name :value n)))
    (:delta (loop for i below 80 collect (list :value (round (* 25 (sin (/ i 5d0)) (sin (* i 1.75d0)))))))
    (:carry
     (loop for name in '("builder" "parser" "request" "source" "checkpoint" "existing" "sqlText" "script"
                        "name" "batch" "result" "tree" "model" "error" "token" "path" "ordinal" "message")
       for a in '(64 79 2 5 14 18 9 24 21 28 51 38 41 66 3 7 54 74)
       for b in '(152 164 95 79 95 94 39 83 55 68 87 65 59 97 24 42 88 95)
       collect (list :label name :from (/ a 100d0) :to (/ b 100d0))))
    (:repeat (loop for a in '(2 13 23 38 58) for b in '(42 65 76 89 92) append
       (loop for j below 15 collect (list :from (+ (/ a 100d0) (* j .004d0))
                                        :to (+ (/ b 100d0) (* j .004d0))))))
    (:slice (loop for side in '(:in :out) append
      (loop for j below (if (eq side :in) 48 32)
            collect (list :side side :path (list (floor j 12) (floor j 4) (floor j 2) j)))))
    (:stack (loop for k below 5 append
      (loop for j below (expt 2 k) for size = (/ 320 (expt 2 k))
        collect (list :label (format nil "Call ~D" (1+ j)) :depth k :from (* j size)
                      :to (* (1+ j) size) :weight size))))))

(defun bi-demo (kind)
  (let ((k (bi-kind kind)))
    (bi k (bi-example k)
        :columns (when (member k '(:sankey :decomposition-tree)) '("Input" "Stage" "Result"))
        :initial (case k ((:fork :pair) 10) (:stream 2) (:strata 13) (:stack 5) (:delta 39) (t 0)))))

(defun bi-index (focus)
  (scope :width 1200 :height 600 :name "bi-index"
    (loop for kind in (bi-charts) for i from 0
          for x = (+ 32 (* (mod i 3) 400)) for y = (+ 25 (* (floor i 3) 50)) do
      (when (= i focus) (scope-line x y (+ x 26) y))
      (scope-label (+ x 42) y (symbol-name kind) :align :left :ink (if (= i focus) 255 155)))))

(defun bi-gallery (&optional (start :stream))
  "Browse the examples. Page keys cycle, Space opens the picker."
  (let* ((n (length *bi-kinds*)) (which (position (bi-kind start) *bi-kinds*))
         (views (make-array n :initial-element nil)) (menu nil))
    (labels
      ((change (i) (setf which (mod i n) menu nil))
       (current () (or (aref views which)
                       (setf (aref views which) (bi-demo (nth which *bi-kinds*)))))
       (paint ()
         (if menu
             (stack (bi-index menu)
                    (inverse (format nil " BI   ~D/~D   ~A" (1+ menu) n (nth menu *bi-kinds*))))
             (current)))
       (receive (key x y part)
         (case key
           (:space (if menu (change menu) (setf menu which)))
           (:pageup (change (1- (or menu which))))
           (:pagedown (change (1+ (or menu which))))
           (otherwise
            (if menu
                (case key
                  (:home (setf menu 0)) (:end (setf menu (1- n)))
                  (:click (when (and (equal part "bi-index") (<= 0 x 1199) (<= 0 y 599))
                            (let ((i (+ (floor x 400) (* 3 (floor y 50)))))
                              (when (< i n) (change i)))))
                  (otherwise (setf menu (mod (+ menu (case key
                               ((:down :wheel-down) 3) ((:up :wheel-up) -3)
                               (:left -1) (:right 1) (t 0))) n))))
                (operate (current) key x y part))))))
      (live #'paint #'receive))))

(defun bi-command ()
  (let ((arg (string-trim " " (or (vi-argument) ""))))
    (bi-gallery (if (zerop (length arg)) :stream arg))))

;; Leave an existing user command alone. BI-AUTOSTART can be set to NIL
;; in advance if only the definitions and Vi command are wanted.
(defvar *bi-autostart* t)
(when (and (fboundp 'vi-command) (null (vi-command "bi")))
  (vi-command "bi" (vi-interactive #'bi-command)))
(when (and *bi-autostart* (fboundp 'live))
  (bi-gallery (or (and (boundp '*arguments*) (first *arguments*)) :stream)))
