(in-package :cl-user)

(defun linspace (start stop count)
  "COUNT evenly spaced double floats including both endpoints."
  (%linspace start stop count))

(defun interpolate (xs ys x &key (method :linear))
  "Sample strictly increasing knots using :LINEAR or :PCHIP. X may be a sequence."
  (%interpolate xs ys x (ecase method (:linear 0) (:pchip 1))))
