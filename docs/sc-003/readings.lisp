;; SC-003. Four literal TSV fields. Never pass specimen text to READ or EVAL.
(defun pair-cells (line)
  (loop for i = 0 then (1+ j) for j = (position #\Tab line :start i)
        collect (subseq line i j) while j))

(defun pair-read (path)
  (with-open-file (f path :direction :input)
    (unless (equal (pair-cells (string-right-trim '(#\Return) (read-line f)))
                   '("family" "input" "A" "B"))
      (error "Expected family, input, A, B columns in ~A" path))
    (loop for line = (read-line f nil) while line for n from 2
          for fields = (pair-cells (string-right-trim '(#\Return) line))
          unless (= 4 (length fields)) do (error "Expected four fields at ~A:~D" path n)
          collect (append fields (list n)))))
