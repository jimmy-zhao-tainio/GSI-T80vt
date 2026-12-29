;; MIST / Gable. Run mist -Scene Gable for a pulse under two pitched faces.
;; All lengths in mm. The ridge runs down the centre from stage to rear.
;; The mean ceiling height, enclosure volume, stage and seats match Hall.
;; Set RISE to 0 for the flat Hall. Keep it below twice MEAN-HEIGHT.
;; The offline take includes the first 750 ms of specular arrivals.
;; From out, record the first WAV channel to new, unscaled stereo files.
;; .\lisp\t80-lisp.exe --run .\samples\mist-gable.lisp -- .\recordings\Hall\raw\Dry.wav gable.wav close.wav gable-ir.wav
;; Only the dry input and rear output are required.
(let* ((width 15500) (depth 24000)
       (mean-height 9200) (rise 6000)
       (eaves (- mean-height (/ rise 2))) (ridge (+ eaves rise))
       (stage '(5350 3100 1650))
       (back '(9600 15200 1230))
       (close-seat '(5720 4150 1230))
       (spacing 180)
       (t60 2.2d0)
       (front (append (list '(0 0 0) (list width 0 0) (list width 0 eaves))
                      (unless (zerop rise) (list (list (/ width 2) 0 ridge)))
                      (list (list 0 0 eaves))))
       (rear (mapcar (lambda (p) (list (first p) depth (third p))) front))
       (names (if (zerop rise) '(:floor :east :roof :west)
                   '(:floor :east :roof-east :roof-west :west)))
       (sides (loop for i below (length front) for j = (mod (1+ i) (length front))
                    for name in names
                    collect (mist:face name (list (nth i front) (nth j front)
                                                  (nth j rear) (nth i rear)))))
       (faces (list* (mist:face :front front) (mist:face :back rear) sides)))
  (flet ((hall (seat duration)
           (mist:scene (list width depth ridge)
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
