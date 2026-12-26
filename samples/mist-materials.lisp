;; Six ordinary faces. Set TREATED to NIL and press F5 to leave the
;; ceiling bare. Coordinates in mm.
(let* ((treated t)
       (width 6000) (depth 4400) (height 2600)
       (base `((0 0 0) (,width 0 0) (,width ,depth 0) (0 ,depth 0)))
       (top (mapcar (lambda (p) (list (first p) (second p) height)) base))
       (bare '(0.80d0))
       ;; Illustrative pressure law, not a measured product. More specular
       ;; at grazing incidence. A short low-pass tail preserves bass.
       (lining
         (mist:material
           (lambda (mu rate)
             (let* ((a (exp (/ (* -2 pi 950) rate)))
                    (tail (loop for i below (round (* rate 0.0007d0))
                                collect (* mu 0.63d0 (- 1 a) (expt a i)))))
               (incf (first tail) (- 0.80d0 (* mu 0.70d0)))
               tail))))
       (walls (loop for i below 4 for j = (mod (1+ i) 4)
                    collect (mist:face :wall (list (nth i base) (nth j base)
                                                   (nth j top) (nth i top)) bare)))
       (room (mist:scene (list width depth height)
               (mist:microphone '(3343 2781 1173) :axis '(96 -28 0))
               (list (mist:source '(1363 1237 1523)))
               :horizon-ms (if *arguments* 360 24)
               :faces (list* (mist:face :floor base bare)
                             (mist:face :ceiling top bare) walls))))
  (if *arguments*
      ;; --run mist-materials.lisp -- dry.wav bare.wav lined.wav [cache-directory]
      (destructuring-bind (dry original lined &optional cache) *arguments*
        (when (or (probe-file original) (probe-file lined) (equal original lined))
          (error "Choose two new WAV paths"))
        (let ((rate (mist:wave-rate dry)))
          (flet ((capture (path)
                   (let ((bank (mist:compile-scene room :rate rate :cache cache)))
                     (format t "~S~%" (mist:info bank))
                     (format t "~S~%" (mist:record bank dry path)))))
            (capture original)
            (mist:set-material room :ceiling lining)
            (capture lined))))
      (progn
        (when treated (mist:set-material room :ceiling lining))
        (mist:preview room))))
