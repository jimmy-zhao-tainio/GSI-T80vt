;; SC-001. Select the input file explicitly. Keep the vocabulary in Lisp.
(defparameter *publication-steps*
  '(("Stage sources"      "^WriteSourcesAsync[(]stagePath,")
    ("Verify staged"      "^(ValidateStagedAsync|ReadVerifiedSnapshotAsync)[(]stagePath,")
    ("Publish sources"    "^MoveExactSources[(]stagePath,")
    ("Publish descriptor" "^File[.](Move|Replace)[(] *stagedDescriptorPath,")
    ("Verify published"   "^(EnsureEquivalent[(]expected, *publishedState[)]|ReadVerifiedSnapshotAsync[(][Rr]ootPath,)")
    ("Release lock"       "^writeLock[?][.]Dispose[(][)]$")))

(defun publication (file)
  (asymmetry file "CreateAsync" "PublishAsync" :steps *publication-steps*))

(defun publication-effects (file method)
  (failure-paths file method :steps *publication-steps*))

;; The first two scopes are selected by the operator. Rules remain editable.
(defparameter *boundary-rules*
  '(("Write files"   "call:(^|[.])File[.](Write|Move|Replace|Delete|Append)")
    ("Create files"  "new:(^|[.])(FileStream|StreamWriter)$")
    ("Transactions"  "call:(^|[.])(BeginTransaction|Commit|Rollback)(Async)?$")
    ("Console I/O"   "call:(^|[.])Console[.](Read|Write)")
    ("Branches"      "control:^(if|switch|when|[?])$")))

(defun observation-args (input)
  (loop for start = 0 then (1+ end) for end = (position #\| input :start start)
        collect (string-trim '(#\Space #\Tab) (subseq input start end))
        while end))

(defun observe-source (name args)
  (cond ((equal name "publication") (publication (first args)))
        ((equal name "coupling")
         (destructuring-bind (repo anchor scope &optional (revision "HEAD")) args
           (coupling repo anchor scope :revision revision
                     :exclude-directories '("Build/" "Demos/" "vendor/")
                     :exclude-suffixes '(".meta.cs" ".bindings.cs" ".g.cs" ".Generated.cs"))))
        ((equal name "steps")
         (destructuring-bind (path method other &optional (against path)) args
           (asymmetry path method other :against against)))
        ((equal name "failures")
         (destructuring-bind (path method) args (failure-paths path method)))
        ((equal name "decisions") (duplicate-decisions (first args) :minimum 5 :limit 200))
        ((equal name "mentions") (contract-mentions (subseq args 0 2) (cddr args)))
        ((equal name "boundaries") (boundaries args *boundary-rules*))
        ((equal name "companions") (change-propagation (first args) :changed (rest args)))
        (t (error "Unknown instrument ~A" name))))

(defvar *observations* nil)
(defparameter *observation-graph* t)

(defun boundary-view (args)
  (destructuring-bind (repository selection &optional (revision "HEAD") (depth "12")) args
    (%observe "boundary-view" *source-directory* (parse-integer depth)
              repository selection revision)))

(vi-command "boundary"
  (vi-interactive (lambda ()
    (boundary-view (observation-args (vi-argument)))
    (vi-findings))))

(defun show-observations (name args)
  (if (equal name "boundary")
      (text (boundary-view args))
      (observation-table (setf *observations* (observe-source name args)))))

(vi-command "table"
  (vi-interactive (lambda ()
    (when *observations* (observation-table *observations*)))))

(defun install-observation (name)
  (vi-command name
    (vi-interactive
      (lambda ()
        (let ((args (unless (zerop (length (vi-argument))) (observation-args (vi-argument)))))
          (setf *observations* (observe-source name
            (cond ((member name '("steps" "failures") :test #'equal) (cons (vi-file-name) args))
                  ((and (null args) (equal name "publication")) (list (vi-file-name)))
                  (t (or args '("."))))))
          (if (and *observation-graph* (not (equal name "coupling")) (getf *observations* :rows))
              (vi-findings)
              (observation-table *observations*)))))))

(dolist (name '("publication" "steps" "failures" "decisions" "mentions" "boundaries" "companions" "coupling"))
  (install-observation name))

(when *arguments*
  (if (= (length *arguments*) 1)
      (show-observations "publication" *arguments*)
      (show-observations (first *arguments*) (rest *arguments*))))
