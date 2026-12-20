;; Infer a short conjunction from labelled cases, then test it out of sample.
(load (beside-source "readings.lisp"))

(defun sc-matches (rule item)
  (every (lambda (literal) (member literal (cdr item))) rule))

(defun sc-errors (rule cases)
  (count-if (lambda (item) (not (eq (car item) (sc-matches rule item)))) cases))

(defun sc-minimum (cases)
  ;; A necessary literal must hold in every positive case. Search only their intersection.
  (let ((positive (remove-if-not #'car cases)))
    (unless (and positive (some #'null (mapcar #'car cases))) (error "Need both outcomes"))
    (let ((common (reduce #'intersection (mapcar #'cdr positive))))
      (when (> (length common) 12) (error "At most 12 common features"))
      (loop with best = nil for mask from 1 below (ash 1 (length common))
            for rule = (loop for f in common for i from 0 when (logbitp i mask) collect f)
            when (and (or (null best) (< (length rule) (length best)))
                      (zerop (sc-errors rule cases)))
              do (setf best rule)
            finally (return (or best (error "No exact conjunction")))))))

;; Domain vocabulary for the literal-only specimen. No expression is evaluated.
(defun sc-kind (s)
  (cond ((equal s "NULL") :null) ((char= (char s 0) #\') :string) (t :integer)))

(defun sc-example (r)
  (let* ((name (second r)) (cut (search " / " name))
         (a (subseq name 0 cut)) (b (subseq name (+ cut 3)))
         (x (sc-kind a)) (y (sc-kind b)) (train '("NULL" "1" "'1'" "'a'")))
    (values
     (list (not (equal (third r) (fourth r)))
           (if (eq x :null) :left-null :left-present)
           (if (eq y :null) :right-null :right-present)
           (if (eq x y) :same-kind :different-kind)
           (if (eq x :integer) :left-int :left-other)
           (if (eq y :integer) :right-int :right-other)
           (if (equal a b) :same-spelling :different-spelling))
     (and (member a train :test #'equal) (member b train :test #'equal)))))

(let (training unseen transfer controls)
  (dolist (r (pair-read (beside-source "Weave.tsv")))
    (unless (member (first r) '("sets" "direction") :test #'equal)
      (multiple-value-bind (item seen) (sc-example r)
        (cond ((equal (first r) "inner")
               (if seen (push item training) (push item unseen)))
              ((member (first r) '("exists" "control") :test #'equal) (push item controls))
              (t (push item transfer))))))
  (let ((rule (sc-minimum training)))
    (flet ((line (name cases)
             (format nil "~A  ~D cases  ~D errors" name (length cases) (sc-errors rule cases))))
      (text (format nil "~{~A~^ AND ~}" rule)
            (line "FIT" training) (line "NEW INPUTS" unseen)
            (line "NEW FORMS" transfer) (line "OUTSIDE RELATION" controls)))))
