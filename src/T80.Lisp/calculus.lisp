(in-package :cl-user)

(defun integrate (fn a b &key (tolerance 1d-9) (max-depth 20))
  "Adaptive Simpson integral of FN from A to B. TOLERANCE is absolute."
  (%integrate (coerce fn 'function) a b tolerance max-depth))

(defun rk4 (fn initial start end steps)
  "Classical Runge-Kutta for Y'=FN(X,Y). Return samples and times including both endpoints."
  (let ((pair (%rk4 (coerce fn 'function) initial start end steps)))
    (values (aref pair 0) (aref pair 1))))
