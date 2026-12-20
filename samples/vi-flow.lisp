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

(defvar *flow* nil)
(defun sc-flow-command (kind)
  (vi-command kind
    (vi-interactive
      (lambda ()
        (setf *flow* (apply #'sc-flow kind (sc-flow-input (vi-argument))))
        (if (getf *flow* :rows) (vi-findings)
            (vi-message (first (getf *flow* :notes))))))))

(sc-flow-command "fork")
(sc-flow-command "carry")
(when *arguments*
  (observation-table (apply #'sc-flow *arguments*)))
