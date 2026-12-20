;; Source locations for comparative experiments. A selected row is a question.
(defun sc-flow (kind path &optional (minimum "1") (depth "0"))
  (flow-cuts path :at (cond ((equal kind "fork") :fork)
                            ((equal kind "carry") :carry)
                            (t (error "Expected fork or carry")))
             :minimum (parse-integer minimum) :depth (parse-integer depth) :limit 200))

(defun sc-flow-input (input)
  (if (zerop (length input)) (list ".")
      (loop for start = 0 then (1+ end) for end = (position #\| input :start start)
            collect (string-trim '(#\Space #\Tab) (subseq input start end))
            while end)))

;; Same rows for the BI library and the Vi plot. IDs are local to the
;; frozen finding. A line repeated in the data contributes its full weight.
(defun sc-flow-series (item instrument)
  (let* ((inputs (getf item :inputs))
         (site (first (getf (first (getf item :cells)) :sites)))
         (gate (getf site :line)))
    (if (equal instrument "fork")
        (let ((rows nil) (id 0))
          (loop for v in inputs for i from 0 for name = (getf v :name) do
            (loop for key in '(:guard :uses) for route from 0
                  for lines = (getf v key) do
              (dolist (line (remove-duplicates lines))
                (push (list :id (incf id) :input i :label name :route route :line line
                            :path (list name (if (zerop route) "Guard" "Continuation")
                                        (princ-to-string line))
                            :weight (count line lines))
                      rows))))
          (values :sankey (nreverse rows) '("Input" "Route" "Line")))
        (let* ((lines (list gate))
               (columns (progn
                          (dolist (v inputs)
                            (push (getf v :origin) lines)
                            (dolist (line (getf v :uses)) (push line lines)))
                          (sort (remove-duplicates lines) #'<))))
          (when (null (rest columns)) (push gate columns))
          (values :ribbon
            (loop for v in inputs for i from 0 collect
              (list :id i :input i :label (getf v :name)
                    :values (loop for line in columns collect
                              (if (< line (getf v :origin)) 0
                                  (count-if (lambda (use) (>= use line)) (getf v :uses))))))
            columns)))))

(defun sc-flow-field (report)
  (vi-findings)
  (loop for item in (getf report :rows) for index from 0 do
    (multiple-value-bind (kind rows columns) (sc-flow-series item (getf report :instrument))
      (dolist (row rows)
        (if (eq kind :sankey)
            (%vi-editor "flow-series" index (getf row :input) (getf row :route)
                        (getf row :line) (getf row :weight))
            (apply #'%vi-editor "flow-series" index (getf row :input) 2
                   (append columns (getf row :values))))))))

(defun sc-flow-chart (report number)
  (unless (<= 1 number (length (getf report :rows))) (error "No such finding"))
  (multiple-value-bind (kind rows columns)
      (sc-flow-series (nth (1- number) (getf report :rows)) (getf report :instrument))
    (bi kind rows :columns (mapcar #'princ-to-string columns))))

(defvar *flow* nil)
(defun sc-flow-command (kind)
  (vi-command kind
    (vi-interactive
      (lambda ()
        (setf *flow* (apply #'sc-flow kind (sc-flow-input (vi-argument))))
        (if (getf *flow* :rows) (sc-flow-field *flow*)
            (vi-message (first (getf *flow* :notes))))))))

(sc-flow-command "fork")
(sc-flow-command "carry")
(vi-command "pair"
  (vi-interactive (lambda () (%vi-editor "pair" *source-directory* (vi-argument)))))
(when *arguments*
  (if (equal (first *arguments*) "chart")
      (progn
        (defvar *bi-autostart* t)
        (let ((*bi-autostart* nil))
          (declare (special *bi-autostart*))
          (load (beside-source "vi-bi.lisp")))
        (sc-flow-chart (apply #'sc-flow (cddr *arguments*)) (parse-integer (second *arguments*))))
      (observation-table (apply #'sc-flow *arguments*))))
