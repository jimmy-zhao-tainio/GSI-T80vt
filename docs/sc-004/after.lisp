;; Compare public outcomes twice. Leave object ownership out of both readings.
(load (beside-source "../sc-003/readings.lisp"))

(defun export-at-return (s)
  ;; For a failed import retain the diagnostic. For success retain module names.
  (if (eql 0 (search "ok " s))
      (subseq s 0 (position #\Space s :start 3))
      (subseq s 0 (search " -> " s))))

(defun export-after-rename (s)
  (subseq s (+ 4 (or (search " -> " s) (error "Missing second export")))))

(let ((file (or (first *arguments*) (beside-source "../sc-003/Import.tsv")))
      (n 0) (early 0) (late 0) (witnesses nil))
  (dolist (row (pair-read file))
    (destructuring-bind (family input a b line) row
      (when (equal family "deferred")
        (incf n)
        (cond ((not (equal (export-at-return a) (export-at-return b)))
               (incf early))
              ((not (equal (export-after-rename a) (export-after-rename b)))
               (incf late)
               (push (format nil "~A:~D  ~A  ~A -> ~A / ~A"
                             (file-namestring file) line input (export-at-return a)
                             (export-after-rename a) (export-after-rename b))
                     witnesses))))))
  (unless (plusp n) (error "No deferred trials"))
  (text (format nil "~D PAIRS   ~D AT RETURN   ~D LATER   ~D UNCHANGED" n early late (- n early late))
        (format nil "~{~A~^~%~}" (nreverse witnesses))))
