;;; ROOM stereo survey. Both USB inputs share one acoustic time origin.
;;; Load after room-setup.lisp. Loading this file never opens a device.
(in-package :studio)

(defparameter *stereo-slots*
  '(:old-l :old-r :old-both :main-l :main-r :pair-l :pair-r :pair-both
    :repeat-l :repeat-r :repeat-both :verify-l :verify-r :verify-both))

(defun stereo-file (slot)
  (unless (member slot *stereo-slots*) (error "Unknown stereo take"))
  (cat "stereo/" (string-downcase (symbol-name slot)) ".wav"))

(defun stereo-streams (slot signal)
  ;; The native bridge sends :marker to the reference channel and :probe
  ;; to the other channel. Keep the chirps on physical L for every take.
  ;; The two markers sit outside the probe. For BOTH, total drive stays
  ;; at the single-channel level. Deconvolve against the original probe.
  (let ((drive (getf signal :probe)) (clock (getf signal :marker)))
    (ecase slot
      ((:old-l :main-l :pair-l :repeat-l :verify-l)
       (list :probe (make-array (length drive) :initial-element 0d0)
             :marker (map 'vector #'+ clock drive)))
      ((:old-r :main-r :pair-r :repeat-r :verify-r)
       (list :probe drive :marker clock))
      ((:old-both :pair-both :repeat-both :verify-both)
       (let ((half (map 'vector (lambda (x) (* .5d0 x)) drive)))
         (list :probe half :marker (map 'vector #'+ clock half)))))))

(defun stereo-preflight (p take devices)
  (unless (and (= 2 (getf p :mains) (getf p :subs))
               (= 1 (getf p :count)) (zerop (getf p :purpose)))
    (error "Use two mains, two subs and one listening position"))
  (preflight p take devices)
  (unless (= 2 (aref (device p devices :render) 4))
    (error "Choose stereo playback at 48 kHz"))
  (when (and (not (probe-file (base p "session.txt")))
             (some (lambda (slot) (probe-file (base p (stereo-file slot)))) *stereo-slots*))
    (error "Missing stereo session. Use a new directory")))

(defun stereo-clock (p)
  ;; Compare only saved stereo takes. Use the fixed decimal field from
  ;; READING, never evaluate a log as Lisp. Pilots do not enter this log.
  (let ((file (base p "takes.log")))
    (when (probe-file file)
      (let* ((values
               (loop for line in (lines file)
                     for end = (search " ppm " line)
                     for start = (and end (position #\Space line :from-end t :end end))
                     for ppm = (and start (search "  stereo/" line)
                                    (ignore-errors
                                      (room-cal::decimal-value (subseq line (1+ start) end) 0)))
                     when (and ppm (<= -500 ppm 500)) collect ppm))
             (n (length values)))
        (when (plusp n)
          (setf values (sort values #'<))
          (* .5d0 (+ (nth (floor n 2) values) (nth (floor (1- n) 2) values))))))))

(defun stereo-check-clock (ppm previous)
  ;; A stable offset is corrected by resampling. A change of 25 ppm
  ;; across the two 6.1 s markers amounts to almost 9 degrees at 160 Hz.
  (when (and previous (> (abs (- ppm previous)) 25d0))
    (error "Clock changed from ~,1F to ~,1F ppm. Repeat the take." previous ppm)))

(defun stereo-measure (p slot &key check reference-ppm
                              (devices #'cl-user::%survey-devices) (record #'take-samples))
  "Check or record one stereo slot. A check never returns an IR or writes a file."
  (let* ((file (stereo-file slot))
         (channels (mains p))
         (take (list :ref (first channels) :main (second channels) :file file :slot slot)))
    (stereo-preflight p take (funcall devices))
    (let* ((original (evidence p))
           (cal (room-cal:read-calibration (base p (getf p :cal))))
           (previous (stereo-clock p))
           (signal (room-signal:stimulus :level (getf p :level) :check check))
           (mic (funcall record p take (stereo-streams slot signal)
                         (cat (if check "TEST  " "ROOM  ") (symbol-name slot))))
           (result (if check
                       (room-signal::analyze signal mic room-signal::+check-sweep+)
                       (room-signal:recover signal mic))))
      (stereo-check-clock (getf result :ppm) reference-ppm)
      (stereo-check-clock (getf result :ppm) previous)
      (stereo-preflight p take (funcall devices))
      (unless (equal original (evidence p)) (error "Calibration changed"))
      (if check
          (list :snr-db (getf result :snr-db) :ppm (getf result :ppm)
                :peak (getf result :peak) :match (getf result :match))
          (let ((ir (room-cal:correct cal (getf result :ir))))
            (setf (getf result :ir) ir)
            (list* :file file :warning (commit-ir p take result ir original) result))))))

(in-package :cl-user)
