;; Load with :runtime vi-correlator in Vi. All paths are relative to the
;; buffer's directory. The running image keeps these definitions editable.
(defun vi-correlation-root ()
  (if (zerop (length (vi-argument))) "." (vi-argument)))

;; Bright spots mean similar surroundings with a different expression.
;; Two identical lines go black, including the usual self-diagonal.
(defun context-disagreement (tokens shape context names)
  (declare (ignore names))
  (* context context (- 1.0d0 (* tokens shape))))

(vi-command "divergence"
  (vi-interactive
    (lambda ()
      (correlate (source-tree (vi-correlation-root))
                 :compare #'context-disagreement :gain 12))))

;; Leave the operator alone until a repeated step has at least eight
;; witnesses. :corr recalls the scan at the first qualifying omission.
(vi-command "omissions"
  (vi-interactive
    (lambda ()
      (correlate (source-tree (vi-correlation-root))
                 :support 8 :background t))))

;; :departures [path] starts a frozen search in the background.
;; :finding [rank] reports one family and its concrete representative.
;; :corrvisit S0123456789.F1.M1 opens that exact occurrence.
(defvar *departures* nil)

(vi-command "departures"
  (vi-interactive
    (lambda ()
      (setf *departures*
            (corr-search (source-tree (vi-correlation-root))
                         :compare #'context-disagreement :minimum 0.7d0 :count 20))
      (vi-message "~A" *departures*))))

(vi-command "finding"
  (vi-interactive
    (lambda ()
      (let* ((arg (vi-argument))
             (rank (if (zerop (length arg)) 1 (parse-integer arg)))
             (page (corr-page *departures* :offset (1- rank) :count 1))
             (family (first (getf page :families))))
        (if family
            (vi-message "~A  ~,3F  ~D pairs  ~A"
                        (getf family :representative) (getf family :score)
                        (getf family :members) (getf page :coverage))
            (vi-message "~A  ~A  ~D/~D" *departures* (getf page :state)
                        (or (getf page :visited) 0) (or (getf page :total) 0)))))))
