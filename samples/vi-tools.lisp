;; Align the first = on each assignment. Keep blank lines, comments without
;; an =, and final newlines. The right side can itself contain = signs.
(defun vi-align (source)
  (let ((width 0)
        (blanks '(#\Space #\Tab)))
    (with-input-from-string (stream source)
      (loop for line = (read-line stream nil nil)
            while line
            for at = (position #\= line)
            when at do
              (setf width (max width (length (string-right-trim blanks (subseq line 0 at)))))))
    (with-output-to-string (out)
      (with-input-from-string (stream source)
        (loop
          (multiple-value-bind (line partial) (read-line stream nil nil)
            (unless line (return))
            (let ((at (position #\= line)))
              (if at
                  (let ((name (string-right-trim blanks (subseq line 0 at))))
                    (write-string name out)
                    (write-string (make-string (1+ (- width (length name)))
                                               :initial-element #\Space) out)
                    (write-string "= " out)
                    (write-string (string-left-trim blanks (subseq line (1+ at))) out))
                  (write-string line out)))
            (unless partial (terpri out))))))))

(vi-command "align" (lambda (s) (vi-align s)))
(vi-bind "ga" (vi-command "align"))
(vi-bind "gU" #'string-upcase)
(vi-bind "gu" #'string-downcase)
