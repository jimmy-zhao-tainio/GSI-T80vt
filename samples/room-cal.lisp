;;; UMIK frequency response. A positive dB reading is extra microphone
;;; output, so subtract it. Leave sensitivity, absolute SPL and phase alone.
;;; https://www.roomeqwizard.com/help/help_en-GB/html/calfiles.html
(defpackage :room-cal
  (:use :cl)
  (:import-from :cl-user :linspace :interpolate :ifft :convolve)
  (:export :read-calibration :correct :summary))
(in-package :room-cal)

(defun decimal-value (s line)
  ;; Never pass calibration data through the Lisp reader.
  (let ((negative (char= (char s 0) #\-))
        (start (if (find (char s 0) "+-") 1 0))
        (value 0d0) (digits 0) (places nil))
    (loop for i from start below (length s) for c = (char s i)
          do (cond ((digit-char-p c)
                    (incf digits)
                    (setf value (+ (* 10d0 value) (digit-char-p c)))
                    (when places (incf places)))
                   ((and (char= c #\.) (null places)) (setf places 0))
                   (t (error "Calibration line ~D needs decimal numbers" line))))
    (unless (<= 1 digits 32) (error "Invalid number on calibration line ~D" line))
    (/ (if negative (- value) value) (expt 10d0 (or places 0)))))

(defun fields (s line)
  (flet ((spacep (c) (member c '(#\Space #\Tab #\Return))))
    ;; Require whitespace after ',' so a decimal comma cannot turn into
    ;; another column.
    (loop for i below (length s)
          when (char= (char s i) #\,)
          do (unless (and (plusp i) (not (spacep (char s (1- i))))
                          (< (1+ i) (length s)) (spacep (char s (1+ i))))
               (error "Expected comma and space on calibration line ~D" line))
             (setf (char s i) #\Space))
    (loop for start = (position-if-not #'spacep s)
            then (position-if-not #'spacep s :start end)
          for end = (and start (or (position-if #'spacep s :start start) (length s)))
          while start collect (decimal-value (subseq s start end) line))))

(defun read-rows (input)
  (let ((last-hz 0d0) hz db)
    (loop for line from 1
          for row = (read-line input nil nil)
          for s = (and row (string-trim '(#\Space #\Tab #\Return) row))
          while s
          unless (or (zerop (length s)) (find (char s 0) "\";*#")
                     (and (null hz) (eql 0 (search "Sens Factor" s :test #'char-equal))))
          do (let* ((values (fields s line)) (f (first values)) (gain (second values)))
               (unless (and (<= 2 (length values) 3) (< last-hz f) (<= -60 gain 60))
                 (error "Check calibration line ~D for rising Hz and mic gain in dB" line))
               (setf last-hz f)
               (push f hz) (push gain db)))
    (unless (and (cdr hz) (>= last-hz 160) (<= (car (last hz)) 20))
      (error "Mic calibration must span 20 through 160 Hz"))
    (values (nreverse hz) (nreverse db))))

(defun inverse-filter (hz db)
  ;; The 250 ms pre-roll fits both sides of a centred, half-second FIR.
  ;; Interpolate dB over log Hz on its 2 Hz grid and hold the outer values.
  (let* ((lo (first hz)) (hi (car (last hz)))
         (grid (map 'vector (lambda (x) (log (max lo (min hi x)))) (linspace 0 24000 12001)))
         (curve (interpolate (map 'vector #'log hz) db grid))
         (gain (map 'vector (lambda (d) (expt 10d0 (/ d -20d0))) curve))
         (wave (ifft (concatenate 'vector gain (reverse (subseq gain 1 12000)))))
         (half (map 'vector #'realpart (subseq wave 1 12001))))
    ;; Shift to the middle for linear convolution. Split the tap at +/-0.25 s.
    (setf (aref half 11999) (* .5d0 (aref half 11999)))
    (concatenate 'vector (reverse half) (vector (realpart (aref wave 0))) half)))

(defun read-calibration (path)
  "Load frequency and dB columns from a UMIK text file. Ignore optional phase."
  (with-open-file (in path :direction :input)
    (multiple-value-bind (hz db) (read-rows in)
      (list :points (length hz) :filter (inverse-filter hz db)))))

(defun correct (calibration ir)
  "Compensate a 48 kHz impulse, keeping its time origin and record length."
  (let* ((kernel (getf calibration :filter)) (offset (floor (length kernel) 2)))
    (subseq (convolve ir kernel) offset (+ offset (length ir)))))

(defun summary (calibration)
  (format nil "~D points  REL dB" (getf calibration :points)))

(in-package :cl-user)
