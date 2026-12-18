;; F2 puts the current expression under a measuring instrument.
;; F3 lifts it into a live view. Both edits are reversible.

(defun time-form (source)
  (format nil "(time ~a)" source))

(defun show-form (source)
  (format nil "(live (lambda ()~%        (text ~a)))" source))

(bind-editor :f2 (lambda (s) (time-form s)))
(bind-editor :f3 (lambda (s) (show-form s)))

(loop for n from 1 to 100 sum (* n n))
