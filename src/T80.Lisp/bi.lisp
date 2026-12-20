;; Each drawing has its own row selection, hit map and shared scale.
(defparameter *bi-kinds*
  '(:stream :ribbon :sankey :bubble :treemap :decomposition-tree
    :parallel-coordinates :marimekko :dumbbell :beeswarm :waterfall
    :small-multiples :fork :carry :strata :slice :pair :braid
    :delta :repeat :stack :bar :line :stacked-column
    :column :grouped-column :area :heatmap :histogram :box-plot
    :pie :donut :scatter :radar :bullet :candlestick))

(defun bi-charts () (copy-list *bi-kinds*))
(defun bi-kind (name)
  (or (find (string-trim " " (string name)) *bi-kinds* :test #'string-equal :key #'symbol-name)
      (error "Unknown chart ~A. Use (bi-charts)." name)))

;; Compile chart families on demand. Ordinary Lisp work leaves these
;; modules dormant. All source comes from the worker's embedded resources.
(defvar *bi-loaded* nil)
(defun bi-require (module)
  (unless (member module *bi-loaded* :test #'equal)
    (let ((*package* (find-package :cl-user)) (*readtable* (copy-readtable nil))
          (*read-base* 10) (end (gensym)))
      (with-input-from-string (input (%bi-source module))
        (loop for form = (read input nil end) until (eq form end) do (eval form))))
    (push module *bi-loaded*)))

(defun bi (kind rows &rest options)
  "Make a live T80 chart. Selection callbacks receive the original plist."
  (let ((key (bi-kind kind)))
    (bi-require "bi-common")
    (bi-require
      (case key
        ((:stream :ribbon :stacked-column :sankey :decomposition-tree) "bi-bands")
        ((:line :parallel-coordinates :small-multiples :strata :braid :area :heatmap :grouped-column)
         "bi-profiles")
        ((:fork :pair :slice :repeat :carry :stack :treemap :marimekko) "bi-special")
        (otherwise "bi-measures")))
    (apply #'%bi-chart key rows options)))

(defun bi-dashboard (charts &key (columns 2))
  "One keyboard focus across named BI charts."
  (bi-require "bi-common")
  (%bi-dashboard charts :columns columns))
