;; Rigid prism in free space. The back plane is x = 1 + y/4 in metres
;; relative to the centre. Set tilt to zero to make the faces parallel.
;; Optional arguments after -- are a cache directory and a new output WAV.
(let* ((tilt 250)
       (near (- 6000 tilt)) (far (+ 6000 tilt))
       (points (list '(4000 4000 4000) (list near 4000 4000)
                     (list far 6000 4000) '(4000 6000 4000)
                     '(4000 4000 6000) (list near 4000 6000)
                     (list far 6000 6000) '(4000 6000 6000)))
       (faces (mapcar (lambda (indices)
                        (mist:face :panel (mapcar (lambda (i) (nth i points)) indices)))
                      '((0 3 2 1) (4 5 6 7) (0 1 5 4) (1 2 6 5) (2 3 7 6) (3 0 4 7))))
       (mic (mist:microphone '(8000 5000 5000) :spacing 0))
       (sources (list (mist:source '(2000 5000 5000)))))
  (flet ((bank (order)
           (mist:compile-scene
            (mist:scene '(10000 10000 10000) mic sources
                        :faces faces :horizon-ms 40 :diffraction-order order)
            :rate 48000 :cache (first *arguments*))))
    (let* ((one (bank 1)) (two (bank 2))
           (h1 (mist:response one)) (h2 (mist:response two)))
      (when (second *arguments*)
        (mist:record two :impulse (second *arguments*) :capsule :left))
      (list :first-order-peak (reduce #'max h1 :key #'abs)
            :through-second-order-peak (reduce #'max h2 :key #'abs)
            :second-order-sum (- (reduce #'+ h2) (reduce #'+ h1))
            :reused (getf (mist:info two) :reused)))))
