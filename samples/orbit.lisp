;; Planar Earth rendezvous. Distances are km, times s, impulses m/s.
;; Complex numbers hold Cartesian pairs, with +i pointing north.
(defparameter *orb-mu* 398600.4418d0)
(defparameter *orb-start* 6900d0)
(defparameter *orb-goal* 10100d0)
(defparameter *orb-lead* 0.95d0)
(defparameter *orb-step* 20d0)
(defparameter *orb-span* 5400d0)

(defun orb-rate (r)
  (sqrt (/ *orb-mu* (* r r r))))

(defun orb-inject (burn)
  (complex 0d0 (+ (* *orb-start* (orb-rate *orb-start*)) (/ burn 1000d0))))

(defun orb-gravity (r)
  (let ((d (abs r)))
    (* r (/ (- *orb-mu*) (* d d d)))))

;; Integrate dr/dt = v, dv/dt = -mu r / |r|^3 by classical RK4.
(defun orb-advance (r v dt)
  (let* ((h (* 0.5d0 dt))
         (a (orb-gravity r))
         (v2 (+ v (* h a)))
         (a2 (orb-gravity (+ r (* h v))))
         (v3 (+ v (* h a2)))
         (a3 (orb-gravity (+ r (* h v2))))
         (v4 (+ v (* dt a3)))
         (a4 (orb-gravity (+ r (* dt v3))))
         (k (/ dt 6d0)))
    (values (+ r (* k (+ v v4 (* 2 (+ v2 v3)))))
            (+ v (* k (+ a a4 (* 2 (+ a2 a3))))))))

;; The station remains circular. Local coordinates rotate with it.
(defstruct orb-point seconds ship velocity station local)

(defun orb-point-at (seconds delay ship velocity)
  (let* ((angle (+ *orb-lead* (* (orb-rate *orb-goal*) (+ delay seconds))))
         (unit (cis angle)))
    (make-orb-point :seconds seconds :ship ship :velocity velocity
                    :station (* *orb-goal* unit)
                    :local (- (* ship (conjugate unit)) *orb-goal*))))

(defun orb-miss (p)
  (abs (orb-point-local p)))

(defun orb-drift (p)
  (- (orb-point-velocity p)
     (* (complex 0d0 (orb-rate *orb-goal*)) (orb-point-station p))))

(defun orb-track (burn delay)
  (let* ((turn (cis (* delay (orb-rate *orb-start*))))
         (r (* turn *orb-start*))
         (v (* turn (orb-inject burn)))
         (points (make-array (1+ (round *orb-span* *orb-step*)))))
    (dotimes (i (length points) points)
      (setf (aref points i) (orb-point-at (* i *orb-step*) delay r v))
      (multiple-value-setq (r v) (orb-advance r v *orb-step*)))))

(defun orb-sample (points delay seconds)
  (let ((p (aref points (round seconds *orb-step*))))
    (multiple-value-bind (r v)
        (orb-advance (orb-point-ship p) (orb-point-velocity p)
                     (- seconds (orb-point-seconds p)))
      (orb-point-at seconds delay r v))))

;; Refine the smallest sampled range where relative motion is transverse.
(defun orb-closest (points delay)
  (let* ((best (reduce (lambda (a b) (if (< (orb-miss a) (orb-miss b)) a b)) points))
         (at (orb-point-seconds best))
         (lo (max 0d0 (- at *orb-step*)))
         (hi (min *orb-span* (+ at *orb-step*))))
    (dotimes (i 26)
      (let* ((mid (* 0.5d0 (+ lo hi)))
             (p (orb-sample points delay mid))
             (dr (- (orb-point-ship p) (orb-point-station p))))
        (if (minusp (realpart (* (conjugate dr) (orb-drift p))))
            (setf lo mid)
            (setf hi mid))))
    (orb-sample points delay (* 0.5d0 (+ lo hi)))))

;; Shoot for an arrival tangent to the station's circle. At apogee the
;; ship crosses the opposite ray. Refine the crossing inside the last step.
(defun orb-apogee (burn)
  (let ((r *orb-start*) (v (orb-inject burn)))
    (loop for seconds from 0d0 to *orb-span* by *orb-step* do
      (when (minusp (imagpart r))
        (let ((dt 0d0))
          (dotimes (i 3)
            (multiple-value-bind (x u) (orb-advance r v dt)
              (decf dt (/ (imagpart x) (imagpart u)))))
          (return (values (abs (orb-advance r v dt)) (+ seconds dt)))))
      (multiple-value-setq (r v) (orb-advance r v *orb-step*))
      finally (error "Apogee lies outside the propagation window."))))

;; The secant method varies injection until apogee reaches the station's
;; radius. Solve the phase equation for the waiting time on the inner orbit.
(defun orb-solve ()
  (let* ((a 350d0) (b 850d0) (fa (- (orb-apogee a) *orb-goal*)))
    (loop repeat 10 do
      (multiple-value-bind (radius seconds) (orb-apogee b)
        (let ((fb (- radius *orb-goal*)))
          (when (< (abs fb) 1d-7)
            (let ((n1 (orb-rate *orb-start*)) (n2 (orb-rate *orb-goal*)))
              (return (values b (/ (- (+ *orb-lead* (* n2 seconds)) pi) (- n1 n2))))))
          (psetf a b fa fb b (- b (* fb (/ (- b a) (- fb fa)))))))
      finally (error "No tangent transfer found."))))

;; The left plane is inertial. The upper right plane follows the station:
;; along-track to the right, radial outwards up. The strip spans 90 minutes.
(defun orb-stroke (p a b ink)
  (line p (realpart a) (imagpart a) (realpart b) (imagpart b) ink))

(defun orb-ring (p center radius ink &optional (segments 96))
  (let ((last (+ center radius)))
    (dotimes (i segments)
      (let ((next (+ center (* radius (cis (* 2 pi (/ (1+ i) segments)))))))
        (orb-stroke p last next ink)
        (setf last next)))))

(defun orb-earth (p center radius)
  (let ((axis (cis -0.39d0)))
    (loop for y from -84 to 84 by 2 do
      (let* ((x (sqrt (- (* radius radius) (* y y))))
             (c (+ center (* axis (complex 0 y)))))
        (orb-stroke p (- c (* x axis)) (+ c (* x axis)) 34)
        (orb-stroke p (+ c (* 0.38d0 x axis)) (+ c (* x axis)) 81)))
    (loop for lat from -75 to 75 by 15 do
      (let* ((angle (* pi (/ lat 180)))
             (half (* radius (cos angle) axis))
             (c (+ center (* axis (complex 0 (* radius (sin angle)))))))
        (orb-stroke p (- c half) (+ c half) 66)))
    (loop for meridian from -75 to 75 by 15 do
      (let ((last (- center (* axis (complex 0 radius))))
            (width (* radius (sin (* pi (/ meridian 180))))))
        (loop for lat from -80 to 90 by 10 do
          (let* ((a (* pi (/ lat 180)))
                 (next (+ center (* axis (complex (* width (cos a)) (* radius (sin a)))))))
            (orb-stroke p last next 71)
            (setf last next)))))
    (orb-ring p center radius 135)))

(defun orb-cross (p z size ink)
  (orb-stroke p (- z size) (+ z size) ink)
  (let ((dy (complex 0 size)))
    (orb-stroke p (- z dy) (+ z dy) ink)))

(defun orb-path (p points project cursor)
  (let ((last nil))
    (loop for state across points for i from 0 do
      (let* ((z (funcall project state))
             (ink (if (<= (orb-point-seconds state) cursor) 255 146)))
        (when (and z last) (orb-stroke p last z ink))
        (when (and z (zerop (mod i 15))) (orb-cross p z (if (zerop (mod i 45)) 2 1) 240))
        (setf last z)))))

(defun orb-world (r)
  (+ #C(164 162) (* 0.0134d0 (conjugate r))))

(defun orb-scope (near)
  (* 500 (ceiling (+ 750 (orb-miss near)) 500)))

(defun orb-local (state radius)
  (let* ((z (orb-point-local state))
         (q (* (/ 92d0 radius) (complex (imagpart z) (- (realpart z))))))
    (when (and (< (abs (realpart q)) 153) (< (abs (imagpart q)) 100))
      (+ #C(504 106) q))))

(defun orb-chart (points near cursor)
  (let* ((p (plot 672 324 "orbit"))
         (center (orb-world 0))
         (station #C(504 106))
         (radius (orb-scope near))
         (now (orb-point-seconds cursor))
         (ship (orb-world (orb-point-ship cursor)))
         (goal (orb-world (orb-point-station cursor)))
         (local (orb-local cursor radius))
         (far (loop for state across points maximize (orb-miss state))))
    (flet ((elapsed (s) (+ 350 (* 306 (/ (orb-point-seconds s) *orb-span*))))
           (height (s) (- 307 (* 74 (/ (orb-miss s) far)))))
      (orb-earth p center (* 6371 0.0134d0))
      (orb-ring p center (* 0.0134d0 *orb-start*) 92)
      (orb-ring p center (* 0.0134d0 *orb-goal*) 118 160)
      (dotimes (i 60)
        (let ((d (cis (* 2 pi (/ i 60)))))
          (orb-stroke p (+ center (* d 141)) (+ center (* d (if (zerop (mod i 5)) 146 142))) 96)))
      (orb-path p points (lambda (s) (orb-world (orb-point-ship s))) now)
      (orb-ring p (orb-world (orb-point-ship (aref points 0))) 4 246 16)
      (orb-stroke p ship goal 158)
      (orb-ring p ship 5 255 20)
      (orb-cross p goal 6 255)
      (orb-cross p ship 1 255)

      (line p 350 106 658 106 58)
      (line p 504 6 504 206 58)
      (orb-ring p station 46 76)
      (orb-ring p station 92 102)
      (dotimes (i 24)
        (let ((d (cis (* 2 pi (/ i 24)))))
          (orb-stroke p (+ station (* d 89)) (+ station (* d 95)) 154)))
      (orb-cross p station 6 255)
      (orb-path p points (lambda (s) (orb-local s radius)) now)
      (orb-stroke p station (orb-local near radius) 155)
      (when local
        (orb-ring p local 5 255 20)
        (orb-cross p local 1 255))

      (loop for i from 0 to 18 do
        (let ((x (+ 350 (* i 17))))
          (line p x (if (zerop (mod i 3)) 230 307) x 311 56)))
      (line p 350 307 656 307 94)
      (loop for i from 0 below (length points) by 3
            for state = (aref points i) do
              (line p (elapsed state) (height state) (elapsed state) 306 68))
      (orb-path p points (lambda (s) (complex (elapsed s) (height s))) now)
      (loop for y from 230 to 310 by 6 do
        (line p (elapsed near) y (elapsed near) (+ y 2) 153))
      (line p (elapsed cursor) 230 (elapsed cursor) 311 214)
      (orb-ring p (complex (elapsed cursor) (height cursor)) 4 255 16))
    p))

(defun orb-pick (points near x y)
  (let ((radius (orb-scope near)) (closest nil) (best 15))
    (loop for s across points do
      (let ((pos (if (< x 335) (orb-world (orb-point-ship s)) (orb-local s radius))))
        (when pos
          (let ((distance (abs (- pos (complex x y)))))
            (when (< distance best)
              (setf best distance closest s))))))
    closest))

(defun orb-budget (burn near)
  (let ((trim (* 1000 (abs (orb-drift near)))))
    (when (< (orb-miss near) 0.001d0)
      (format nil "  Capture ~7,2f m/s  Total ~7,2f m/s" trim (+ burn trim)))))

(defun orb-rounded (km)
  (if (< (abs km) 0.005d0) 0d0 km))

(defun orbit ()
  (let ((burn 640d0) (delay 630d0) points near cursor)
    (labels ((plan ()
               (setf points (orb-track burn delay)
                     near (orb-closest points delay)
                     cursor near))
             (seek (seconds)
               (setf cursor (orb-sample points delay (max 0 (min *orb-span* seconds)))))
             (draw ()
               (stack
                 (text (format nil " Burn ~7,2f m/s    Delay ~6,1f s    Closest ~6,1f s    Miss ~8,3f km"
                               burn delay (orb-point-seconds near) (orb-miss near)))
                 (orb-chart points near cursor)
                 (text (format nil " T+~6,1f s    Range ~8,3f km    Relative ~7,2f m/s    Ring ~4d km"
                               (orb-point-seconds cursor) (orb-miss cursor)
                               (* 1000 (abs (orb-drift cursor))) (orb-scope near)))
                 (dim (format nil " Along ~8,2f km    Radial ~8,2f km~a"
                              (orb-rounded (imagpart (orb-point-local cursor)))
                              (orb-rounded (realpart (orb-point-local cursor)))
                              (or (orb-budget burn near) "")))))
             (event (key x y part)
               (case key
                 (:space (multiple-value-setq (burn delay) (orb-solve)) (plan))
                 (:home (setf burn 640d0 delay 630d0) (plan))
                 (:end (setf cursor near))
                 ((:left :right)
                  (seek (+ (orb-point-seconds cursor) (if (eq key :left) -30 30))))
                 ((:up :down :wheel-up :wheel-down)
                  (incf burn (case key (:up 10) (:down -10) (:wheel-up 1) (:wheel-down -1)))
                  (setf burn (max 350d0 (min 850d0 burn)))
                  (plan))
                 ((:pageup :pagedown)
                  (incf delay (if (eq key :pageup) 30 -30))
                  (setf delay (max 0d0 (min 1800d0 delay)))
                  (plan))
                 (:click
                  (when (equal part "orbit")
                    (if (and (> x 335) (> y 218))
                        (seek (* *orb-span* (/ (- x 350) 306d0)))
                        (setf cursor (or (orb-pick points near x y) cursor))))))))
      (plan)
      (live #'draw #'event))))

(orbit)
