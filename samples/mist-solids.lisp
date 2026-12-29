;; Coordinates in mm. The centre of VIEW is the experimental origin.
;; The source looks along +X at an edge midpoint (tetrahedron,
;; dodecahedron and icosahedron), a face centre (cube) or a vertex
;; (octahedron). The receiver is on the other side of the origin.
(let* ((extent '(480 320 320))
       (origin '(240 160 160))
       (radius 65d0)
       (sources (list (mist:source '(70 160 160))))
       (receiver (mist:microphone '(410 160 160) :spacing 0))
       (phi (/ (+ 1d0 (sqrt 5d0)) 2d0))
       (corners '((-1 -1 -1) (-1 -1 1) (-1 1 -1) (-1 1 1)
                  ( 1 -1 -1) ( 1 -1 1) ( 1 1 -1) ( 1 1 1))))
  (labels ((cyclic (a)
             ;; Cyclic permutations of (0, +/-a, +/-phi).
             (loop for y in (list (- a) a) append
               (loop for z in (list (- phi) phi) append
                 (list (list 0 y z) (list z 0 y) (list y z 0)))))
           (place (p)
             (let* ((squared (reduce #'+ (mapcar #'* p p)))
                    (scale (/ radius (sqrt (float squared 1d0)))))
               (mapcar (lambda (c x) (+ c (* scale x))) origin p)))
           (experiment (name points loops)
             ;; Reuse the same vertex coordinates on every incident face.
             (let* ((vertices (mapcar #'place points))
                    (faces (loop for rim in loops collect
                             (mist:face :panel (mapcar (lambda (i) (nth i vertices)) rim))))
                    (scene (mist:scene extent receiver sources :horizon-ms 3
                                       :faces faces :diffraction-order 2)))
               ;; Wavelength / circumsphere diameter = 2:1, 1:1, 1:2.
               (mist:preview scene :name name :planes 24 :volume 36 :detail 3 :intervals 24
                 :tones (list (/ 343000d0 (* 4 radius))
                              (/ 343000d0 (* 2 radius))
                              (/ 343000d0 radius))))))
    (mist:experiments 2
      (experiment "Empty space" nil nil)
      (experiment "Tetrahedron" '((-1 -1 1) (-1 1 -1) (1 -1 -1) (1 1 1))
                  '((0 1 2) (0 3 1) (0 2 3) (1 3 2)))
      (experiment "Cube" corners
                  '((0 1 3 2) (0 4 5 1) (0 2 6 4) (1 5 7 3) (2 3 7 6) (4 6 7 5)))
      (experiment "Octahedron" '((1 0 0) (0 1 0) (0 0 1) (-1 0 0) (0 -1 0) (0 0 -1))
                  '((0 1 2) (0 5 1) (0 2 4) (0 4 5) (1 3 2) (1 5 3) (2 3 4) (3 5 4)))
      (experiment "Dodecahedron" (append corners (cyclic (/ 1d0 phi)))
                  '((0 10 1 15 9) (0 9 2 14 8) (0 8 4 16 10) (1 11 17 3 15)
                    (1 10 16 5 11) (2 9 15 3 13) (2 13 19 6 14) (3 17 7 19 13)
                    (4 12 18 5 16) (4 8 14 6 12) (5 18 7 17 11) (6 19 7 18 12)))
      (experiment "Icosahedron" (cyclic 1d0)
                  '((0 2 1) (0 1 6) (0 8 2) (0 6 4) (0 4 8)
                    (1 2 7) (1 5 6) (1 7 5) (2 3 7) (2 8 3)
                    (3 9 7) (3 8 10) (3 10 9) (4 6 11) (4 10 8)
                    (4 11 10) (5 11 6) (5 7 9) (5 9 11) (9 10 11))))))
