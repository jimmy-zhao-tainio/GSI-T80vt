;; Kicked rotor. Standard map in turns, with initial momentum zero.

(let* ((k .94d0) (tau (* 2 pi)) (orbits 100) (steps 1024)
       (xs (make-array orbits)) (ys (make-array orbits)))
  (dotimes (i orbits)
    (let ((x (/ (+ i .5d0) (* 2 orbits))) (p 0d0)
          (angles (make-array steps)) (momenta (make-array steps)))
      (dotimes (j steps)
        (setf p (- (mod (+ .5d0 p (* (/ k tau) (sin (* x tau)))) 1d0) .5d0)
              x (mod (+ x p) 1d0)
              (aref angles j) x (aref momenta j) p))
      (setf (aref xs i) angles (aref ys i) momenta)))
  (graph ys :x xs :view :scatter :selected 46
         :names (loop for i below orbits collect
                  (format nil "K ~,2F   X0 ~,4F" k (/ (+ i .5d0) (* 2 orbits))))))
