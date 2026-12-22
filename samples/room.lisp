;; T80-LISP --run samples/room.lisp -- FOLDER
;; The headless run prints parameters, prediction error and one shared
;; coefficient bank. With no arguments this runs the interactive model.
(in-package :cl-user)

(defun room-report (data &optional (sections 3) (design (room:crossover)))
  (let ((p (room:fit data :sections sections :design design)))
    (format t "20..~D Hz   REF ~,5F dB   RISE ~,2F dB~%"
            (getf data :upper) (getf data :reference-db) (getf data :rise))
    (format t "                     RES    REP    MIC    ADD   PLAN   LOSS   dB~%")
    (dolist (r (room:report data p))
      (format t "~18A ~6,1F ~6A ~6,2F ~6,2F ~6,2F ~6A~%"
              (getf r :name) (getf r :closure-db)
              (if (getf r :repeat-db) (format nil "~,1F" (getf r :repeat-db)) "--")
              (getf r :raw-rms) (getf r :model-rms) (getf r :trial-rms)
              (let ((loss (getf (getf r :cancellation) :mean-db)))
                (if loss (format nil "~,2F" loss) "--"))))
    (let ((out (room:settings p)))
      (dolist (line (room::filter-sheet p)) (write-line line))
      (format t "MAIN   ~,2F ms added~%" (getf out :main-ms))
      (loop for key in '(:sub1 :sub2)
            for (ms db sign) = (getf out key) do
              (format t "~A   ~,2F ms   ~D dB   ~A~%" key ms db
                      (if (= sign 1) "same" "invert")))
      (loop for (hz db q) in (getf out :shared-cuts) do
        (format t "BOTH   ~D Hz   ~D dB   Q ~D~%" hz db q)))
    (write-string (room:flex-text p))
    (values)))

(if *arguments*
    (let* ((path (first *arguments*)) (saved (room:project-design path))
           (d (or (first saved) (room:crossover))))
      (room-report (room:prepare (room:read-sites path) :rise (or (second saved) 3)
                                :upper (getf d :ceiling)) 3 d))
    (bass-room))
