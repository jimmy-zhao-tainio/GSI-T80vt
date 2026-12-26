;; One specular reflection. -- output.wav [short mono pulse.wav]
;; A 40 m square surrounds the specular point. The first possible
;; edge arrival would be later than 116 ms. We retain only 40 ms.
(let* ((output (or (first *arguments*) (error "Supply a new output WAV path")))
       (input (second *arguments*))
       (rate (if input (mist:wave-rate input) 44100))
       (pulse (if input (read-wave input) #(1d0)))
       (step (/ rate 100))  ; 3.43 m at 343 m/s
       (plane (mist:face :wall '((0 0 0) (0 40000 0) (0 40000 40000) (0 0 40000))))
       (room (mist:scene '(7000 40000 40000)
                         (mist:microphone '(5145 20000 20000) :spacing 0)
                         (list (mist:source '(1715 20000 20000)))
                         :faces (list plane) :horizon-ms 40)))
  ;; This particular comparison uses integer offsets without resampling.
  (unless (and (integerp step) (<= (length pulse) step))
    (error "Use a pulse of at most 10 ms and a sample rate divisible by 100"))
  (let ((peak (reduce #'max pulse :key #'abs)))
    (when (zerop peak) (error "Silent reference pulse"))
    (mist:record (mist:compile-scene room :rate rate) (or input :impulse)
                 output :capsule :left)
    (multiple-value-bind (take clock) (read-wave output)
      (assert (= rate clock))
      (assert (= (length take) (1- (+ (* 4 step) (length pulse)))))
      (let ((direct 0d0) (echo 0d0) (outside 0d0))
        ;; MIST's fractional-delay filter has two samples of common latency.
        (loop for y across take for i from -2 for d = (- i step) for r = (- i (* 2 step))
              do (cond ((<= 0 d (1- (length pulse)))
                        (setf direct (max direct (abs (- (* 3.43d0 y) (aref pulse d))))))
                       ((<= 0 r (1- (length pulse)))
                        (setf echo (max echo (abs (- (* 6.86d0 y) (aref pulse r))))))
                       (t (setf outside (max outside (abs y))))))
        (list :hz rate :direct-samples step :echo-samples (* 2 step)
              :direct-peak-error (/ direct peak) :echo-peak-error (/ echo peak)
              :outside-peak (/ outside peak))))))
