;; MIST / Hall. All distances in mm. The listener faces the stage at low Y.
;; mist -Scene Hall shows the first 85 ms of a pulse from the stage.
;; The offline take includes the first 750 ms of specular arrivals.
;; Offline from out, with a mono WAV (or the first channel of a stereo WAV)
;; .\lisp\t80-lisp.exe --run .\samples\mist-hall.lisp -- dry.wav hall.wav close.wav hall-ir.wav
;; Only dry.wav and hall.wav are required. Use new paths for all outputs.
;; Both positions share the same source level. Files contain unscaled pressure.
(let* ((width 15500) (depth 24000) (height 9200)
       (room (list width depth height))
       (front (list '(0 0 0) (list width 0 0) (list width 0 height) (list 0 0 height)))
       (rear (mapcar (lambda (p) (list (first p) depth (third p))) front))
       (sides (loop for i below 4 for j = (mod (1+ i) 4)
                    for name in '(:floor :east :roof :west)
                    collect (mist:face name (list (nth i front) (nth j front)
                                                  (nth j rear) (nth i rear)))))
       (faces (list* (mist:face :front front) (mist:face :back rear) sides))
       (stage '(5350 3100 1650))
       (back '(9600 15200 1230))
       (close-seat '(5720 4150 1230))
       (spacing 180)
       ;; Uniform loss along each ray. No audience, scattering or wall filters.
       (t60 2.2d0))
  (flet ((hall (seat duration)
           (mist:scene room
             (mist:microphone seat :axis '(1 0 0) :spacing spacing)
             (list (mist:source stage))
             :faces faces :t60 t60 :horizon-ms duration)))
    (if *arguments*
        (destructuring-bind (dry output &optional close-output impulse cache) *arguments*
          (let ((files (remove nil (list output close-output impulse))))
            (when (or (some #'probe-file files)
                      (/= (length files) (length (remove-duplicates files :test #'equalp))))
              (error "Supply distinct new WAV paths")))
          (let ((rate (mist:wave-rate dry)))
            (flet ((capture (seat file ir)
                     (let ((bank (mist:compile-scene (hall seat 750) :rate rate :cache cache)))
                       (format t "~S~%" (mist:info bank))
                       (format t "~S~%" (mist:record bank dry file))
                       (when ir (format t "~S~%" (mist:record bank :impulse ir))))))
              (capture back output impulse)
              (when close-output (capture close-seat close-output nil)))))
        (mist:preview (hall back 85) :intervals 216))))
