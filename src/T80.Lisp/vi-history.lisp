(in-package :cl-user)

;; Each query gets fresh strings in chronological order. History entries
;; are data, even if they look like reader macros or Lisp programs.
(defun vi-history (&optional (kind :command) &key (prefix "") (limit 100))
  "Return the most recent matching entries, oldest first."
  (let ((matches
          (remove-if-not
           (lambda (entry)
             (and (<= (length prefix) (length entry))
                  (string= prefix entry :end2 (length prefix))))
           (%vi-history (ecase kind (:command "command") (:search "search"))))))
    (last matches (max 0 (min 100 limit)))))

(defun vi-history-window (kind prefix)
  "Return the editable rows of the history window. Last row gets the cursor."
  (vi-history kind :prefix prefix))

(defun %vi-history-window (key prefix)
  (let* ((kind (if (string= key ":") :command :search))
         (lines (vi-history-window kind prefix)))
    (unless (and (listp lines) (<= (length lines) 100)
                 (every (lambda (line)
                          (and (stringp line) (<= (length line) 4096)
                               (not (find #\Newline line))
                               (not (find #\Return line))
                               (not (find (code-char 0) line))))
                        lines))
      (error "Expected up to 100 single-line history entries."))
    (format nil "~{~A~^~%~}" lines)))
