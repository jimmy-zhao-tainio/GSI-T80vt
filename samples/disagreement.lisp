;; Full SC-001 field search. Supply one source, or a source for each axis.
(defun disagreement (tokens shape context names)
  (declare (ignore names))
  (* context context (- 1.0d0 (* tokens shape))))

(unless (<= 1 (length *arguments*) 2) (error "Expected one or two sources"))
(let* ((x (first *arguments*))
       (y (or (second *arguments*) x))
       (ref (corr-search x :against y :compare #'disagreement
                           :minimum 0.7d0 :count 20 :exhaustive t)))
  (corr-wait ref)
  (corr-page ref))
