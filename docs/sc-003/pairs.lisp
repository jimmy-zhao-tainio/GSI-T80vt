;; Left and right share a scale of distinct results. The middle is trial order.
(load (beside-source "readings.lisp"))

(defun pair-y (i n) (+ 9 (* 382 (/ (+ i 0.5) n))))
(defun pair-stroke (left center right ink)
  (cubic (complex 13 left) (complex 246 left) (complex 257 center) (complex 500 center) ink)
  (cubic (complex 500 center) (complex 743 center) (complex 754 right) (complex 987 right) ink))

(defun pair-display (files &key (project #'identity))
  ;; PROJECT defines what is observable. Preserve the raw A and B in the readout.
  (let* ((pages (loop for file in files for rows = (pair-read file)
                      append (loop for family in (remove-duplicates (mapcar #'first rows)
                                                                    :test #'equal :from-end t)
                                   collect (list file family
                                                 (remove-if-not (lambda (r) (equal family (first r))) rows)))))
         (page 0) (at 0) series codes selected wires marks count)
    (unless pages (error "No observations"))
    (labels
        ((pick (i) (setf at (mod i count)))
         (load-page (i)
           (setf page (mod i (length pages))
                 series (third (nth page pages))
                 count (length series))
           (when (> count 512) (error "Use at most 512 cases per family"))
           (let* ((pairs (loop for r in series collect
                           (list (funcall project (third r)) (funcall project (fourth r)))))
                  (values (remove-duplicates (loop for p in pairs append (copy-list p))
                                             :test #'equal :from-end t)))
             (flet ((code (v) (pair-y (position v values :test #'equal) (length values))))
               (setf codes (loop for (a b) in pairs for j from 0
                                 collect (list (code a) (pair-y j count) (code b)))
                     selected (loop for (a b) in pairs for j from 0 unless (equal a b) collect j)
                     at (or (first selected) 0)
                     wires (geometry
                             (loop for (a y b) in codes do
                               (pair-stroke a y b (if (= a b) 52 163))))
                     marks (geometry
                             (loop for (a y b) in codes do
                               (scope-dot 13 a 182) (scope-dot 987 b 182)
                               (if (= a b) (scope-dot 500 y 95) (scope-line 497 y 503 y 255))))))))
         (advance ()
           (when selected (pick (or (find-if (lambda (i) (> i at)) selected) (first selected)))))
         (move (key x y part)
           (declare (ignore x))
           (case key
             (:left (load-page (1- page))) (:right (load-page (1+ page)))
             ((:up :wheel-up) (pick (1- at))) ((:down :wheel-down) (pick (1+ at)))
             (:home (pick 0)) (:end (pick (1- count))) (:space (advance))
             (:click (when (equal part "pairs")
                       (pick (max 0 (min (1- count) (floor (* count (/ (- y 9) 382))))))))))
         (paint ()
           (destructuring-bind (a y b) (nth at codes)
             (let* ((entry (nth page pages)) (r (nth at series))
                    (name (file-namestring (first entry))))
               (stack
                (scope :width 1000 :height 400 :name "pairs"
                  (layer :geometry wires :width 1)
                  (layer :geometry marks :width 2)
                  (layer :width 1.6
                    (pair-stroke a y b 255)
                    (circle (complex 13 a) 5)
                    (circle (complex 987 b) 5)
                    (crosshair (complex 500 y) 6)))
                (text (format nil "~A:~D   ~A   ~D/~D   ~D DIFFER   ~A"
                              name (fifth r) (second entry) (1+ at) count (length selected) (second r)))
                (dim (concatenate 'string "A  " (third r)))
                (text (concatenate 'string "B  " (fourth r))))))))
      (load-page 0)
      (live #'paint #'move))))

(pair-display (or *arguments* (mapcar #'beside-source '("Weave.tsv" "Import.tsv" "Index.tsv"))))
