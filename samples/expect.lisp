;; Synthetic receiver inventory. Two scans read the racks in opposite order.
;; Only every sixteenth channel is scheduled for a gain adjustment.
(in-package :cl-user)

(defun receiver-key (row)
  (list :rack (getf row :rack) :channel (getf row :channel)))

(defun scheduled-trim-p (id property)
  (and (eq property :trim) (zerop (mod (getf id :channel) 16))))

(defun receiver-scan (after)
  (loop for i below 4096
        for n = (if after (- 4095 i) i)
        for rack = (1+ (floor n 64))
        for channel = (1+ (mod n 64))
        collect (list :rack rack :channel channel
                      :serial (+ 380000 n)
                      :input (if (oddp channel) :east :west)
                      :frequency (+ 1420000000 (* 12500 (1- channel)))
                      :reference (if (and after (= rack 39) (= channel 32))
                                     :internal :external)
                      :trim (if (and after (zerop (mod channel 16))) 3 0)
                      :rate 48000)))

(defun receiver-reading (r)
  (format nil "Rack        ~2,'0D~%Channel     ~2,'0D~%Serial      ~D~%Input       ~A~%Frequency   ~D Hz~%Reference   ~A~%Trim        ~D dB~%Sample rate ~D Hz"
          (getf r :rack) (getf r :channel) (getf r :serial) (getf r :input)
          (getf r :frequency) (getf r :reference) (getf r :trim) (getf r :rate)))

;; Commissioning requires both the final trim and an external reference,
;; including receivers whose readings did not change between scans.
(defun receiver-requirements ()
  (loop for rack from 1 to 64 append
        (loop for channel from 16 to 64 by 16
              for id = (list :rack rack :channel channel)
              append (list (list :value id :trim 3)
                           (list :value id :reference :external)))))

(defparameter *receivers*
  (expect (receiver-scan nil) (receiver-scan t)
          :identity #'receiver-key :require (receiver-requirements)
          :properties #'identity :permit-property #'scheduled-trim-p
          :x (lambda (r) (getf r :channel))
          :y (lambda (r) (getf r :rack))))

(vi-expect *receivers* :display #'receiver-reading)
