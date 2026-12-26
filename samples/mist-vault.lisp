;; A smooth first return. Use DOME for a cap or GALLERY for a barrel
;; with a floor and two walls. The gallery is open at both ends.
(let* ((dome nil)
       (gallery nil)
       (centre '(3000 2400 1000))
       (radius 2100)
       (span 5100)
       ;; In the gallery keep both endpoints below the roof joint.
       (height (if gallery 850 1000))
       (roof (if dome
                 (mist:cap :roof centre radius :half-angle 77)
                 (mist:vault :roof centre radius span :axis '(1 0 0))))
       (faces
         (if gallery
             (destructuring-bind (x y z) centre
               (when dome (error "Use the barrel roof for the gallery"))
               (let ((a (- x (/ span 2))) (b (+ x (/ span 2)))
                     (l (- y radius)) (r (+ y radius)))
                 (flet ((wall (side)
                          (mist:face :wall
                            `((,a ,side 0) (,b ,side 0) (,b ,side ,z) (,a ,side ,z)))))
                   (list roof (wall l) (wall r)
                         (mist:face :floor `((,a ,l 0) (,b ,l 0) (,b ,r 0) (,a ,r 0)))))))
             (list roof)))
       (room (mist:scene '(6000 4800 3500)
               (mist:microphone (list 4500 2460 height) :axis '(0 1 0))
               (list (mist:source (list 1500 2400 height)))
               :faces faces :horizon-ms 26)))
  (if *arguments*
      (destructuring-bind (dry output &optional cache) *arguments*
        (let ((bank (mist:compile-scene room :rate (mist:wave-rate dry) :cache cache)))
          (format t "~S~%" (mist:info bank))
          (mist:record bank dry output)))
      (mist:preview room :intervals 144)))
