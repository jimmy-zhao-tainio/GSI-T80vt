;; SC-005. Retain the full comparison, return the changes at phase boundaries.
(load (beside-source "../sc-003/readings.lisp"))

(defparameter *phases* '("before" "enumerator" "first" "current" "last" "dispose" "after"))
(defparameter *actions* '("construct" "empty" "isolated"))

(defun sc5-read (path)
  (with-open-file (stream path :direction :input)
    (flet ((cells (line) (pair-cells (string-right-trim '(#\Return) line))))
      (assert (equal (cells (read-line stream))
                     '("phase" "action" "outer" "scripts" "emptyCalls" "message")))
      (loop for line = (read-line stream nil) while line for n from 2
            collect (destructuring-bind (phase action outcome scripts calls message) (cells line)
                      (list (list phase action) :outer outcome :scripts (parse-integer scripts)
                            :calls (parse-integer calls) :line n :message message))))))

(defun sc5-check (path)
  (let ((baseline
         (loop for phase in *phases* append
               (loop for action in *actions*
                     collect (list (list phase action) :outer "same" :scripts 1
                                   :calls (if (equal action "construct") 0 1))))))
    (expect baseline (sc5-read path) :identity #'first
            :properties (lambda (r) (subseq r 1 7)))))

(defun sc5-edges (report)
  ;; Compare consecutive phases of the same action. Keep both line numbers.
  (loop for action in *actions* append
        (loop with previous = nil for phase in *phases*
              for row = (find (list phase action) (getf report :rows)
                              :key (lambda (r) (getf r :id)) :test #'equal)
              for current = (rest (getf row :after))
              when (and previous (not (equal (getf previous :outer) (getf current :outer))))
                collect (list action (getf previous :line) (getf current :line)
                              (getf previous :outer) (getf current :outer))
              do (setf previous current))))

(defparameter *sc5*
  (mapcar #'sc5-check (or *arguments* (mapcar #'beside-source '("Original.tsv" "Repair.tsv")))))

(loop for r in *sc5* collect
      (list :schedules (getf r :total) :departures (getf r :unexpected)
            :changes-between-lines (sc5-edges r)))
