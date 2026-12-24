;;; ROOM stereo results. All pressure comparisons keep the same reference.
(in-package :studio)

(defun stereo-x (f) (+ 52 (* 664 (/ (log (/ f 20d0)) (log 8d0)))))
(defun stereo-frequency (x)
  (round (* 20 (expt 8d0 (/ (- (bounded x 52 716) 52) 664d0)))))

(defun stereo-axis (bottom)
  (dolist (f '(20 25 30 40 50 60 70 80 90 100 120 140 160))
    (scope-line (stereo-x f) bottom (stereo-x f) (+ bottom 5) 141)
    (label (stereo-x f) (+ bottom 21) f 188 :center))
  (label 38 (+ bottom 21) "Hz" 170 :right))

(defun stereo-display-vector (lab plan side measured no-phase i)
  ;; For an individual main/sub plot the separate vectors are inferred.
  ;; The combined field can use two independent final microphone sweeps.
  (let* ((model (getf plan (if no-phase :peq :plan)))
         (traces (or measured model))
         (a (if (= side 2) (* .5d0 (aref (first traces) i))
                (aref (nth side (getf lab :mains)) i)))
         (b (if (= side 2) (* .5d0 (aref (second traces) i))
                (- (aref (nth side model) i) a)))
         (out (+ a b)) (rot (/ (conjugate a) (max 1d-12 (abs a))))
         (size (/ 106d0 (max 1d-12 (abs a) (abs b) (abs out))))
         (theta (* (/ 180d0 pi) (phase (* b rot)))))
    (flet ((u (z) (+ 883 (* size (realpart (* rot z)))))
           (v (z) (- 187 (* size (imagpart (* rot z))))))
      (label 883 54 (format nil "~A    ~,1F deg" (if (= side 2) "R vs L" "SUB vs MAIN") theta) 215 :center)
      (scope-line 760 187 1006 187 41)
      (scope-line 883 73 883 301 41)
      (circle '(883 187) 106 76)
      (layer :width 1.65
        (scope-line 883 187 (u a) (v a) 157)
        (scope-line (u a) (v a) (u out) (v out) 252))
      (layer :width 5 (scope-dot (u a) (v a) 168))
      (circle (list (u out) (v out)) 5 255)
      (label 883 319 (format nil "~A   ~,1F dB REL MAX"
                           (if (and measured (= side 2)) "MIC" "MODEL")
                           (room::db (/ (abs out) (max 1d-12 (+ (abs a) (abs b)))))) 193 :center))))

(defun stereo-response (lab plan side hz before predicted actual no-phase)
  (let* ((i (- hz 20)) (x (stereo-x hz)) (measured (nth side actual))
         (a (stereo-deviation lab before)) (b (stereo-deviation lab predicted))
         (c (when measured (stereo-deviation lab measured)))
         (lo (min -12 (* 6 (floor (max -36 (min (reduce #'min a) (reduce #'min b)
                                                (if c (reduce #'min c) 0))) 6))))
         (hi (max 6 (* 6 (ceiling (min 24 (max (reduce #'max a) (reduce #'max b)
                                              (if c (reduce #'max c) 0))) 6)))))
    (labels ((y (v) (- 384 (* 296 (/ (- (bounded v lo hi) lo) (- hi lo)))))
             (draw (values ink width)
               (layer :width width
                 (polyline (loop for z across values for f from 20 collect (list (stereo-x f) (y z))) ink)))
             (value (pos tag v ink)
               (label pos 55 (format nil "~A  ~,1F dB" tag (aref v i)) ink)))
      (value 52 "BEFORE" a 164)
      (value 275 (if no-phase "PEQ ONLY" "PLAN") b (if c 184 255))
      (when c (value 519 "MEASURED" c 255))
      (loop for k from lo to hi by 6 do
        (label 40 (y k) k 153 :right)
        (scope-line 52 (y k) 716 (y k) (if (zerop k) 115 38)))
      (stereo-axis 388)
      (scope-line x 88 x 384 122)
      (draw a 133 1.25)
      (draw b (if c 158 255) (if c 3.2 1.6))
      (when c (draw c 255 1.35))
      (circle (list x (y (aref a i))) 4 175)
      (layer :width 5 (scope-dot x (y (aref (or c b) i)) 255))
      (stereo-display-vector lab plan side actual no-phase i)
      (label 883 361 (format nil "RMS   ~,2F  >  ~,2F dB" (stereo-rms lab before)
                                   (stereo-rms lab (or measured predicted))) 255 :center)
      (label 883 394 (format nil "20 - 160 Hz   /   RISE ~D dB" (getf lab :rise)) 157 :center))))

(defun stereo-filters (p lab plan side hz)
  ;; The two EQ banks share the same scale. The table follows the selected leg.
  (let ((leg (if (= side 1) 1 0)))
    (loop for h in (getf plan :filters) for n in (subs p) for i from 0
          for mid in '(144 314) for out = (getf n :out) do
      (label 52 (- mid 84) (format nil "~A   OUT ~D" (if (zerop i) "LEFT" "RIGHT") out)
             (if (= i leg) 255 168))
      (label 716 (- mid 84) (format nil "~,1F dB" (room::db (aref h (- hz 20)))) 231 :right)
      (loop for k from -12 to 6 by 6 for y = (- mid (* k 5)) do
        (scope-line 52 y 716 y (if (zerop k) 95 36)) (label 40 y k 152 :right))
      (scope-line (stereo-x hz) (- mid 46) (stereo-x hz) (+ mid 72) 118)
      (layer :width 1.55
        (polyline (loop for z across h for f from 20 collect
                        (list (stereo-x f) (- mid (* 5 (bounded (room::db z) -15 8)))))
                  (if (= i leg) 255 180))))
    (stereo-axis 389)
    (label 759 59 (format nil "OUT ~D      Hz       dB       Q" (getf (nth leg (subs p)) :out)) 168)
    (loop for v across (aref (getf plan :banks) leg) for y from 98 by 28 do
      (label 759 y (aref v 0) 213)
      (label 862 y (aref v 1) 255 :right)
      (label 937 y (if (equal (aref v 0) "PK") (fixed (aref v 2)) "--") 211 :right)
      (label 1004 y (fixed (aref v 3)) 211 :right))
    (label 883 397 (format nil "BOOST LIMIT   ~D dB" (getf lab :boost)) 160 :center)))

(defun stereo-path-plot (lab side hz)
  (let* ((leg (if (= side 1) 1 0))
         (a (stereo-deviation lab (nth leg (getf lab :mains))))
         (b (stereo-deviation lab (nth leg (getf lab :subs))))
         (c (stereo-deviation lab (nth leg (getf lab :pairs)))))
    (flet ((y (v) (- 160 (* 5 (bounded v -44 18)))))
      (loop for k from -40 to 10 by 10 do
        (label 40 (y k) k 164 :right)
        (scope-line 52 (y k) 716 (y k) (if (zerop k) 116 40)))
      (scope-line (stereo-x hz) 70 (stereo-x hz) 380 139)
      (loop for tr in (list a b c) for ink in '(150 195 255)
            for name in '("MAIN MIC" "SUB DERIVED" "PAIR MIC") for yy from 138 by 64 do
        (layer :width (if (eq tr c) 1.7 1.15)
          (polyline (loop for z across tr for f from 20 collect (list (stereo-x f) (y z))) ink))
        (label 758 yy name ink)
        (label 1014 yy (format nil "~,1F dB" (aref tr (- hz 20))) ink :right))
      (label 758 80 (if (zerop leg) "LEFT   /   BYPASS" "RIGHT   /   BYPASS") 238)
      (label 758 356 (format nil "SUM RESIDUAL   ~,1F dB" (getf lab :closure)) 180)
      (stereo-axis 388))))

(in-package :cl-user)
