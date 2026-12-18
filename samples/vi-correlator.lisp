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
