;; Input order is A1 B1 A2 B2 ... for the same seats in each run.
(in-package :cl-user)

(defun audition-demo ()
  ;; Three seats. B delays the second source by 4 ms and cuts one peak.
  (let ((ir (pulse:model)))
    (flet ((mix (a b lag)
             (let ((sum (copy-seq a)))
               (loop for i from lag below (length sum) do
                 (incf (aref sum i) (* .65d0 (aref b (- i lag)))))
               sum)))
      (loop for (name hz gain lag) in '(("SIM  LEFT" 39 5 0) ("SIM  CENTRE" 47 -4 96)
                                         ("SIM  RIGHT" 54 7 192))
            for sub = (biquad ir (pulse:bell 48000 hz gain 6))
            for a = (mix ir sub lag)
            for b = (biquad (mix ir sub (+ lag 192)) (pulse:bell 48000 42 -8 6))
            collect (list name a b 0 0)))))

(let ((files (and (boundp '*arguments*) *arguments*)))
  (when (oddp (length files)) (error "Supply a pair of impulse WAVs per seat"))
  (compare-room (if files
                    (loop for (a b) on files by #'cddr for i from 1
                          collect (list (format nil "SEAT ~D" i) a b))
                    (audition-demo))
                :rate 48000 :target 0 :probe 42))
