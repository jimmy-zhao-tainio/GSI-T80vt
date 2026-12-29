;; Coordinates in mm. Each panel can be moved or removed independently.
(let* ((faces (list
                (mist:face :floor   '((0 0 0) (3000 0 0) (3000 3000 0) (0 3000 0)))
                (mist:face :ceiling '((0 0 3000) (3000 0 3000) (3000 3000 3000) (0 3000 3000)))
                (mist:face :front   '((0 0 0) (3000 0 0) (3000 0 3000) (0 0 3000)))
                (mist:face :back    '((0 3000 0) (3000 3000 0) (3000 3000 3000) (0 3000 3000)))
                (mist:face :left    '((0 0 0) (0 3000 0) (0 3000 3000) (0 0 3000)))
                (mist:face :right   '((3000 0 0) (3000 3000 0) (3000 3000 3000) (3000 0 3000)))))
       (scene (mist:scene '(3000 3000 3000)
                          (mist:microphone '(1690 2200 1410) :spacing 180)
                          (list (mist:source '(830 710 1180)))
                          :faces faces :horizon-ms 16))
       ;; Two cycles under a Hann window. The argument is time in seconds.
       (hz 800d0)
       (wave (lambda (seconds)
               (let ((window (sin (* pi 400d0 seconds))))
                 (* window window (sin (* 2 pi hz seconds)))))))
  (mist:preview scene :wave wave :intervals 120))
