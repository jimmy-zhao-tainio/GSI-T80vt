;; Binary gravitational lens. Equal masses, distances in Einstein radii of the total mass.
;; Left/Right moves the reference source along the rotating mass axis.
;; Click to move the binary across the fixed sky.
;; Home centers the binary and source. Space switches between the lensed and original sky.
;; Up/Down shows/hides the critical curve. Crosses mark the two masses.
;; Circles mark images of the same source. MAG is their summed magnification.
(defparameter *lens-half-d* 0.62d0)
(defparameter *lens-center* #C(600d0 200d0))
(defparameter *lens-scale* (* 134d0 (cis -0.13d0)))

(defun lens-focal (z) (+ *lens-center* (* *lens-scale* z)))

(defun lens-emitter (z)
  (- z (conjugate (/ z (- (* z z) (* *lens-half-d* *lens-half-d*))))))

;; Record one undistorted sky. All rays sample this same field.
(defun lens-plate ()
  (let ((seed 2139))
    (flet ((noise ()
             (/ (setf seed (mod (* 48271 seed) 2147483647)) 2147483647d0)))
      (geometry
        (dotimes (i 330000)
          (let* ((x (* 1200 (noise))) (y (* 400 (noise)))
                 (w (/ (- (complex x y) *lens-center*) *lens-scale*))
                 (u (realpart w)) (v (+ (imagpart w) (* 0.08d0 u) 0.035d0))
                 (ripple (+ (* 0.017d0 (sin (* 11 u))) (* 0.007d0 (sin (* 39 u)))))
                 (h (abs (- v ripple)))
                 (haze (/ 0.155d0 (+ 1 (* 10 v v))))
                 (bulge (/ 1d0 (+ 1 (* 42 u u) (* 520 v v))))
                 (arm (/ 0.68d0 (+ 1 (* 2800 h h))))
                 (cloud (+ 0.62d0 (* 0.18d0 (sin (+ (* 9 u) (* 20 v))))
                            (* 0.16d0 (sin (- (* 21 u) (* 36 v))))
                            (* 0.16d0 (sin (+ (* 47 u) (* 84 v))))))
                 (disk (/ 0.86d0 (+ 1 (* 160 h h))))
                 (dust (/ 0.74d0 (+ 1 (* 4200 (- h 0.021d0) (- h 0.021d0)))))
                 (density (+ 0.009d0 haze (* cloud (+ disk arm) (- 1 dust)) bulge))
                 (p (noise)) (m (noise)))
            (when (< p density)
              (let ((ink (min 255 (+ 15 (* 215 m m m m m m m m) (* 38 disk) (* 48 arm) (* 125 bulge)))))
                (scope-dot x y ink)
                (when (> m 0.9988d0)
                  (let ((s (+ 1 (* 3 p))))
                    (scope-line (- x s) y (+ x s) y 95)
                    (scope-line x (- y s) x (+ y s) 95)))))))))))

;; On the line of centres, three images straddle the two poles.
(defun lens-axial (u lo hi)
  (dotimes (i 52)
    (let ((x (* 0.5d0 (+ lo hi))))
      (if (< (realpart (lens-emitter x)) u) (setf lo x) (setf hi x))))
  (* 0.5d0 (+ lo hi)))

(defun lens-images (u)
  (let* ((a *lens-half-d*) (left (- a))
         (result (list (lens-axial u -6d0 left) (lens-axial u left a) (lens-axial u a 6d0))))
    ;; Off the axis, 1/r1^2 + 1/r2^2 = 2 gives the remaining pair.
    (when (< (abs u) a)
      (let* ((x (/ u (* 2 (- (* a a) (* u u)))))
             (yy (- (/ a (+ a u)) (* (- x a) (- x a)))))
        (when (> yy 1d-12)
          (let ((z (complex x (sqrt yy)))) (push z result) (push (conjugate z) result)))))
    result))

;; Absolute inverse determinant of the Jacobian for each image.
(defun lens-flux (z)
  (let* ((a2 (* *lens-half-d* *lens-half-d*))
         (delta (- (* z z) a2))
         (shear (abs (/ (+ (* z z) a2) (* delta delta)))))
    (/ 1d0 (abs (- 1d0 (* shear shear))))))

;; Set the modulus of the complex shear to unity. The two square
;; roots exchange branches, so only join adjacent samples.
(defun lens-critical ()
  (let ((a2 (* *lens-half-d* *lens-half-d*)))
    (geometry
     (dolist (sign '(-1 1))
       (let ((prev nil))
         (dotimes (i 1441)
           (let* ((w (cis (* 2 pi (/ i 1440))))
                  (z (sqrt (+ a2 (/ (+ 1 (* sign (sqrt (+ 1 (* 8 a2 w))))) (* 2 w))))))
             (when (and prev (< (abs (- prev z)) 0.09d0))
               (segment (lens-focal prev) (lens-focal z) 100)
               (segment (lens-focal (- prev)) (lens-focal (- z)) 100))
             (setf prev z))))))))

(defun lens ()
  (let ((sky (lens-plate)) (curve (lens-critical))
        (center *lens-center*) (spin (/ pi 8))
        (bent t) (draw-curve t) (offset 46))
    (live
     (lambda ()
       (let* ((u (* 0.01d0 offset))
              (stars (if bent (lens-images u) (list u)))
              (mu (if bent (reduce #'+ stars :key #'lens-flux) 1d0))
              (delta (- center *lens-center*))
              (shift (list 1 0 0 1 (realpart delta) (imagpart delta)))
              (masses (list *lens-half-d* (- *lens-half-d*)))
              (strength (* 0.5d0 (expt (abs *lens-scale*) 2))))
         (stack
          (scope :width 1200 :height 400
            (layer :geometry sky :width 1.15
                   :deflect (when bent
                              (loop for m in masses
                                    collect (list (+ delta (lens-focal m)) strength spin center))))
            (when bent
              (when draw-curve
                (layer :geometry curve :transform shift :spin spin :pivot center :width 0.88))
              (layer :transform shift :spin spin :pivot center
                (dolist (m masses) (crosshair (lens-focal m) 6 196))))
            (layer :transform shift :spin spin :pivot center
              (dolist (z stars) (circle (lens-focal z) 8 207)))
            (layer :transform shift :spin spin :pivot center :width 3.5
              (dolist (z stars) (point (lens-focal z)))))
          (dim (format nil "  D  ~,2F     Q  1.00     X  ~5,2F     IMAGES  ~D     MAG  ~,2Fx"
                       (* 2 *lens-half-d*) u (length stars) mu)))))
     (lambda (key x y part)
       (case key
         (:space (setf bent (not bent)))
         (:up (setf draw-curve t)) (:down (setf draw-curve nil))
         (:right (incf offset)) (:left (decf offset))
         (:home (setf offset 0 center *lens-center*))
         (:click (when (equal part "scope") (setf center (complex x y)))))
       (setf offset (max -210 (min 210 offset)))))))

(lens)
