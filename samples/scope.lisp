;; An elapsed-time chronograph. The first displayed frame starts all three
;; registers. Left to right: minutes, seconds, hundredths of a second.
;; The faces and the hands are built once. No Lisp timer advances the hands.
(defun chrono-scale (center radius divisions major)
  (circle center (+ radius 5) 100)
  (circle center radius 155)
  (circle center (- radius 18) 49)
  (dotimes (i divisions)
    (let* ((d (* #C(0 -1) (cis (* 2 pi (/ i divisions)))))
           (index (zerop (mod i major)))
           (middle (and (= divisions 300) (zerop (mod i 5))))
           (size (cond (index 15) (middle 9) (t 4))))
      (segment (+ center (* d (- radius size))) (+ center (* d radius))
               (cond (index 255) (middle 190) (t 111)))
      (when index (circle (+ center (* d (- radius 24))) 1.65 215))))
  ;; The double index marks zero. Quarter marks extend beyond the bezel.
  (dotimes (i 4)
    (let ((d (* #C(0 -1) (cis (* i 0.5d0 pi)))))
      (segment (+ center (* d (+ radius 5))) (+ center (* d (+ radius 12))) 188)))
  (let ((zero (- center (complex 0 (- radius 8)))))
    (segment (+ zero 3) (+ zero #C(3 -8)) 255))
  (circle center 5 184)
  (circle center 1.2 255))

(defun chrono-hand (center radius)
  (let ((tip (- center (complex 0 (- radius 2))))
        (tail (+ center (complex 0 (* radius 0.2d0)))))
    (segment (- center #C(0 5)) tip)
    (trajectory (list (+ tip #C(-3 11)) tip (+ tip #C(3 11))))
    (segment (+ center #C(0 5)) tail 170)
    (circle (+ tail #C(0 3)) 3 202)))

(defun chronograph ()
  (let ((minutes #C(108 176)) (seconds #C(372 176)) (fraction #C(636 176))
        (turn (* 2 pi)))
    (scope :width 744 :height 352 :name "chronograph"
      (layer :width 1.1
        (chrono-scale minutes 86 60 5)
        (chrono-scale seconds 150 300 25)
        (chrono-scale fraction 86 100 10))
      (layer :pivot minutes :spin (/ turn 3600) :width 1.8
        (chrono-hand minutes 86))
      (layer :pivot seconds :spin (/ turn 60) :width 1.8
        (chrono-hand seconds 150))
      (layer :pivot fraction :spin turn :width 1.55
        (chrono-hand fraction 86)
        ;; A short decaying trace follows the fast register.
        (dotimes (i 20)
          (arc fraction 74 (- (* -0.25d0 turn) (* (1+ i) 0.04d0))
               0.04d0 (- 200 (* 10 i))))))))

(chronograph)
