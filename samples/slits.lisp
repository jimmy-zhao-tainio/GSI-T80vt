;; Fraunhofer diffraction. u = slit width * sin(theta) / wavelength.

(let* ((u (loop for i from -300 to 300 collect (/ i 200d0)))
       (spacing (loop for i from 0 to 47 collect (+ 1d0 (/ i 8d0)))))
  (flet ((intensity (x d)
           (let* ((p (* pi x)) (envelope (if (zerop p) 1d0 (/ (sin p) p)))
                  (field (* envelope (cos (* d p)))))
             (* field field))))
    (graph (loop for d in spacing collect (loop for x in u collect (intensity x d)))
           :x u :names (loop for d in spacing collect (format nil "d/a ~,3F" d))
           :selected 32 :sample 340)))
