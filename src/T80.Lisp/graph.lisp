;; Common X coordinates, one sample cursor. Rows run from back to front.
(defun graph-vector (sequence)
  (unless (and (typep sequence 'sequence) (plusp (length sequence)))
    (error "Expected a non-empty sequence"))
  (map 'vector #'identity sequence))

(defun graph-rows (data)
  (let ((v (graph-vector data)))
    (if (realp (aref v 0)) (vector v) (map 'vector #'graph-vector v))))

(defun graph-range (rows n)
  (let (low high)
    (loop for r across rows do
      (unless (and (= n (length r)) (every #'realp r))
        (error "Expected equally long rows of real values"))
      (let ((a (reduce #'min r)) (b (reduce #'max r)))
        (setf low (if low (min low a) a) high (if high (max high b) b))))
    (values low high)))

(defun graph-fraction (v low high)
  (if (= low high) .5d0 (/ (- v low) (- high low))))

(defun graph-ticks (low high count draw)
  ;; Decimal multiples keep the origin exact, also on a negative scale.
  (if (= low high) (funcall draw low t)
      (let* ((ideal (/ (- high low) count))
             (order (expt 10 (floor (log ideal 10))))
             (step (* order (find-if (lambda (k) (>= (* order k) ideal)) '(1 2 5/2 5 10 20))))
             (minor (/ step 5)))
        (loop for j from (ceiling low minor) to (floor high minor) do
          (funcall draw (* j minor) (zerop (mod j 5)))))))

(defun graph-number (value)
  (flet ((decimal (v)
           (string-right-trim "." (string-right-trim "0" (format nil "~,5F" (float v 1d0))))))
    (cond ((zerop value) "0")
          ((or (< (abs value) .001) (>= (abs value) 1000000))
           (let ((power (floor (log (abs value) 10))))
             (format nil "~Ae~D" (decimal (/ value (expt 10 power))) power)))
          ((integerp value) (princ-to-string value))
          (t (decimal value)))))

(defun graph-nearest (values x)
  (let ((best 0) (distance nil))
    (loop for v across values for i from 0 for d = (abs (- x v)) do
      (when (or (null distance) (< d distance))
        (setf distance d best i)))
    best))

(defun graph-path (xs ys ink dots)
  (let ((points (map 'vector #'complex xs ys)))
    (if dots (point-cloud points ink) (polyline points ink))))

(defun graph-surface (xs heights)
  ;; Sweep from the nearest trace towards the rear, clipping each
  ;; segment to the silhouette already in front of it.
  (let ((horizon (make-array (length xs) :initial-element 1000d0))
        (m (length heights)))
    (geometry
      (loop for i downfrom (1- m) to 0 for ys = (aref heights i)
            for ink = (+ 76 (* 120 (/ i (max 1 (1- m))))) do
        (loop for j from 1 below (length xs)
              for x0 = (aref xs (1- j)) for x1 = (aref xs j)
              for y0 = (aref ys (1- j)) for y1 = (aref ys j)
              for a = (- (aref horizon (1- j)) y0) for b = (- (aref horizon j) y1) do
          (cond ((and (plusp a) (plusp b)) (scope-line x0 y0 x1 y1 ink))
                ((or (plusp a) (plusp b))
                 (let* ((f (/ a (- a b))) (x (+ x0 (* f (- x1 x0)))) (y (+ y0 (* f (- y1 y0)))))
                   (if (plusp a) (scope-line x0 y0 x y ink) (scope-line x y x1 y1 ink)))))
          (when (plusp a) (setf (aref horizon (1- j)) (- y0 1.4d0))))
        (let ((k (1- (length xs))))
          (setf (aref horizon k) (min (aref horizon k) (- (aref ys k) 1.4d0))))))))

(defun graph (data &key x names (x-unit "") (y-unit "") (name "graph")
                        (selected 0) sample view on-select)
  "Inspect a sequence of values or a family of equally long sequences."
  (let* ((rows (graph-rows data)) (m (length rows)) (n (length (aref rows 0)))
         (domain (if x (graph-rows x) (vector (coerce (loop for j below n collect j) 'vector))))
         (labels (when names (graph-vector names)))
         (at (or sample (floor n 2)))
         (style (or view (if (> m 5) :waterfall :overlay)))
         (xy (member style '(:scatter :path))) (dots (eq style :scatter))
         (xs (make-array m)) (ys (make-array m))
         (left 88) xmin xmax lo hi back line isolated pin)
    (unless (and (or (null labels) (= m (length labels)))
                 (typep selected '(integer 0)) (< selected m) (typep at '(integer 0)) (< at n)
                 (or xy (member style '(:overlay :waterfall))))
      (error "Invalid graph labels, selection or view"))
    (when (and (= m 1) (eq style :waterfall)) (setf style :overlay))
    (unless (or dots (> n 1)) (error "A trace needs at least two samples"))
    (multiple-value-setq (xmin xmax) (graph-range domain n))
    (multiple-value-setq (lo hi) (graph-range rows n))
    ;; Allow for the width of VGA figures at a half-size display.
    (graph-ticks lo hi 5
      (lambda (v major)
        (when major (setf left (max left (min 240 (+ 24 (* 15 (length (graph-number v))))))))))
    (unless (or (= (length domain) 1) (and xy (= (length domain) m)))
      (error "Use a shared X sequence or one per path or scatter series"))
    (unless (or xy (loop for j from 1 below n
                         always (< (aref (aref domain 0) (1- j)) (aref (aref domain 0) j))))
      (error "Expected strictly increasing X coordinates"))
    (labels
        ((depth-p () (and (> m 1) (eq style :waterfall)))
         (abscissa (i) (aref domain (if (= 1 (length domain)) 0 i)))
         (xpos (v) (+ left (* (- 1148d0 left) (graph-fraction v xmin xmax))))
         (ypos (v i)
           (let ((depth (if (depth-p) 334d0 0d0)))
             (+ 22d0 (* depth (/ i (max 1 (1- m))))
                (* (- 518d0 depth) (- 1 (graph-fraction v lo hi))))))
         (focus ()
           (setf line (geometry (graph-path (aref xs selected) (aref ys selected) 255 dots))))
         (prepare ()
           (dotimes (i m)
             (setf (aref ys i) (map 'vector (lambda (v) (ypos v i)) (aref rows i))))
           (setf back
             (if (depth-p) (graph-surface (aref xs 0) ys)
                 (geometry
                   (dotimes (i m)
                     (graph-path (aref xs i) (aref ys i)
                                 (cond (dots 146) ((> m 8) 78) (t 145)) dots)))))
           (focus))
         (axes ()
           (graph-ticks xmin xmax 9
             (lambda (v major)
               (let ((u (xpos v)))
                 (scope-line u 552 u (if major 561 555) 135)
                 (when major (scope-label u 580 (graph-number v))))))
           (if (depth-p)
               (loop for i below m for y = (ypos lo i) do
                 (scope-line (- left 18) y (- left 10) y (if (= i selected) 255 92)))
               (graph-ticks lo hi 5
                 (lambda (v major)
                   (let ((y (ypos v 0)))
                     (when major (scope-label (- left 19) y (graph-number v) :align :right))
                     (scope-line (- left (if major 13 9)) y (- left 6) y 146))))))
         (readout ()
           (let ((x (aref (abscissa selected) at)) (y (aref (aref rows selected) at)))
             (format nil " ~A   ~D/~D   ~A   X ~A~A   Y ~A~A   ~A"
                     style (1+ selected) m (if labels (aref labels selected) name)
                     (graph-number x) x-unit (graph-number y) y-unit
                     (if pin
                         (format nil "dX ~A~A   dY ~A~A"
                                 (graph-number (- x (aref (abscissa (car pin)) (cdr pin)))) x-unit
                                 (graph-number (- y (aref (aref rows (car pin)) (cdr pin)))) y-unit)
                         (format nil "~D/~D" (1+ at) n)))))
         (paint ()
           (let ((cx (aref (aref xs selected) at)) (cy (aref (aref ys selected) at)))
             (stack
               (scope :width 1200 :height 600 :name name
                 (unless (or isolated (= m 1))
                   (layer :geometry back :width (if dots 1.45 1.05)))
                 (axes)
                 (unless xy (scope-line cx 22 cx 552 57))
                 (layer :geometry line :width (if dots 2.45 1.7))
                 (when (and (not xy) (<= n 32))
                   (layer :width 4 (graph-path (aref xs selected) (aref ys selected) 255 t)))
                 (when pin
                   (crosshair (complex (aref (aref xs (car pin)) (cdr pin))
                                       (aref (aref ys (car pin)) (cdr pin))) 9 228))
                 (layer :width 1.2 (circle (complex cx cy) (if xy 8 6)))
                 (layer :width 3.2
                   (scope-dot cx 555)
                   (unless (depth-p) (scope-dot (- left 10) cy))))
               (inverse (readout)))))
         (pick (u v)
           (cond
             (xy
              (let (best)
                (dotimes (i m)
                  (when (or (not isolated) (= i selected))
                    (let ((xx (aref xs i)) (yy (aref ys i)))
                      (dotimes (j n)
                        (let* ((dx (- u (aref xx j))) (dy (- v (aref yy j)))
                               (d (+ (* dx dx) (* dy dy))))
                          (when (or (null best) (< d best))
                            (setf best d selected i at j)))))))))
             ((and (depth-p) (< u (- left 4)))
              (let ((ticks (loop for i below m collect (ypos lo i))))
                (setf selected (graph-nearest (coerce ticks 'vector) v))))
             (t (setf at (graph-nearest (aref xs 0) u))
                (when (< v 550)
                  (setf selected (graph-nearest (map 'vector (lambda (r) (aref r at)) ys) v))))))
         (receive (key u v part)
           (let ((old selected) (previous at))
             (case key
               ((:up :wheel-up) (setf selected (mod (1- selected) m)))
               ((:down :wheel-down) (setf selected (mod (1+ selected) m)))
               (:left (setf at (max 0 (1- at))))
               (:right (setf at (min (1- n) (1+ at))))
               (:home (setf at 0)) (:end (setf at (1- n)))
               (:p (setf pin (unless pin (cons selected at))))
               (:space (when (> m 1)
                         (if xy (setf isolated (not isolated))
                             (progn (setf style (if (depth-p) :overlay :waterfall)) (prepare)))))
               (:click (when (equal name part) (pick u v))))
             (unless (= selected old) (focus))
             (when (and on-select (or (/= selected old) (/= at previous)))
               (funcall on-select selected at (aref (abscissa selected) at)
                        (aref (aref rows selected) at))))))
      (dotimes (i m)
        (setf (aref xs i) (if (and (plusp i) (= 1 (length domain))) (aref xs 0)
                              (map 'vector #'xpos (abscissa i)))))
      (prepare)
      (live #'paint #'receive))))
