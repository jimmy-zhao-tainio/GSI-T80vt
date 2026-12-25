;; VIEW bounds the display in mm. Only faces reflect sound.
(let* ((width 7200) (depth 4400) (height 2600) (time-ms 24)
       (diffraction 0) ; 1 includes one edge per path
       (source '(1450 2560 1320)) (microphone '(5300 2640 1300))
       (divider 4400) (opening 1900) (span 1400) (lintel 2100)
       (corners `((900 0) (,width 0) (,width ,depth)
                  (1300 ,depth) (0 ,(- depth 1300)) (0 900))))
  (with-output-to-string (s)
    (labels ((vertex (xy z) (list (first xy) (second xy) z))
             (face (&rest points)
               (write-string "FACE" s)
               (dolist (p points)
                 (format s " ~,6F ~,6F ~,6F" (first p) (second p) (third p)))
               (terpri s))
             (wall (a b &optional (bottom 0) (top height))
               (face (vertex a bottom) (vertex b bottom)
                     (vertex b top) (vertex a top)))
             (split-wall (y0 y1 &optional (bottom 0))
               (wall (list divider y0) (list divider y1) bottom)))
      (format s "VIEW ~D ~D ~D ~D~%" width depth height time-ms)
      (format s "MIC ~{~D ~}1 0 0 180~%" microphone)
      (format s "DIFFRACTION ~D~%" diffraction)
      (format s "PULSE ~{~D ~}0 1 120~%" source)

      ;; Floor, ceiling and perimeter with two 45 degree cuts.
      (dolist (z (list 0 height))
        (apply #'face (mapcar (lambda (p) (vertex p z)) corners)))
      (loop for a in corners
            for b in (append (rest corners) (list (first corners)))
            do (wall a b))

      ;; Set span to zero to close the doorway.
      (unless (and (<= 0 opening (+ opening span) depth)
                   (<= 0 lintel height))
        (error "Opening exceeds the wall"))
      (if (zerop span)
          (split-wall 0 depth)
          (progn
            (when (plusp opening) (split-wall 0 opening))
            (when (< (+ opening span) depth) (split-wall (+ opening span) depth))
            (when (< lintel height) (split-wall opening (+ opening span) lintel))))

      ;; Freestanding screen and a shelf along the back wall.
      (wall '(1500 1120) '(3300 1120) 0 1820)
      (face '(1950 3500 1640) '(3650 3500 1640)
            (list 3650 depth 1640) (list 1950 depth 1640)))))
