;; Invoked from src/T80.Lisp. Give the debugger stable source names and
;; keep checkout paths out of both the generated IL and Lisp metadata.
(in-package :cl-user)
(destructuring-bind (directory &rest sources)
    (cdr (member "--" (dotcl:command-line-arguments) :test #'string=))
  (unless (equal (first sources) "instrument.lisp")
    (error "The instrument macros must be compiled first."))
  (let ((dotcl:*source-path-map*
          (list (cons (namestring *default-pathname-defaults*) "/src/T80.Lisp/"))))
    (dolist (source sources)
      ;; Host primitives and calls across library boundaries are supplied
      ;; at load time. Other warnings and compilation failures remain visible.
      (handler-bind ((style-warning #'muffle-warning))
        (multiple-value-bind (output warnings failure)
            (compile-file source :output-file
                          (format nil "~A/~A.fasl" directory (pathname-name source)))
          (declare (ignore warnings))
          (when (or failure (null output))
            (error "Failed to compile ~A" source))
          ;; SCOPE expands through helpers defined alongside the macro.
          (when (member source '("instrument.lisp" "weather-api.lisp" "pulse.lisp" "room.lisp") :test #'string=)
            (load output)))))
    ;; The window can open the same weather program without starting a worker.
    (let ((plan nil))
      (with-open-file (source "weather.lisp")
        (loop for form = (read source nil source) until (eq form source)
              do (setf plan (eval form))))
      (unless (stringp plan) (error "Expected a weather program"))
      (with-open-file (out (format nil "~A/weather.plan" directory)
                           :direction :output :if-exists :supersede :if-does-not-exist :create)
        (write-string plan out)))))
