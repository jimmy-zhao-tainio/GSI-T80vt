(in-package :cl-user)

(defun vi-findings ()
  "Open the latest observation made in this Vi invocation."
  (%vi-editor "field"))

(defun vi-boundary-reading ()
  "Borrow the selected comparison, with the original site numbers, from Vi."
  (%vi-editor "search" "boundary-reading"))

(defun vi-boundary-cursor ()
  "Return the current cursor and selection without transferring the report."
  (%vi-editor "search" "boundary-cursor"))

(defun vi-boundary-visit (reading x y &key (x-side :after) (y-side :before))
  "Visit two site numbers from READING. Each side is :before or :after."
  (flet ((old (side) (ecase side (:before t) (:after nil))))
    (%vi-editor "boundary-visit" (getf reading :ref) x (old x-side) y (old y-side))))

(defun vi-boundary-map (reading rows &optional (selected (getf reading :after)))
  "Show rows of (after-site name-only-p before-sites peer-sites) on the Vi display."
  (dolist (row rows)
    (destructuring-bind (site name-only prior peers) row
      (apply #'%vi-editor "boundary-row" site name-only (length prior) (append prior peers))))
  (%vi-editor "boundary-map" (getf reading :ref) (or selected 0)))

(defun %observation-rules (steps)
  (loop for pair in steps
        unless (and (listp pair) (= 2 (length pair)) (every #'stringp pair))
          do (error "Expected a list of (label pattern) string pairs")
        append pair))

(defun asymmetry (file method other-method &key (against file) steps (limit 64))
  "Align direct invocations of two C# methods in source order."
  (apply #'%observe "procedures" *source-directory* limit file method against other-method
         (%observation-rules steps)))

(defun failure-paths (file method &key steps (limit 64))
  "List effects and the catches and explicit cleanup surrounding each one."
  (apply #'%observe "failures" *source-directory* limit file method (%observation-rules steps)))

(defun duplicate-decisions (path &key concepts (minimum (if concepts 3 8)) (limit 64))
  "Collect repeated C# decisions after renaming local variables."
  (apply #'%observe "duplicates" *source-directory* limit path minimum (%observation-rules concepts)))

(defun flow-cuts (path &key (at :fork) (minimum 1) (depth 0) (limit 100))
  "Local inputs shared across an early result or carried into a caller-supplied enumeration."
  (%observe (ecase at (:fork "fork") (:carry "carry")) *source-directory* limit path minimum depth))

(defun contract-mentions (sources terms &key (limit 64))
  "Count mentions of supplied names or literals in each C# file or directory."
  (apply #'%observe "contracts" *source-directory* limit (length sources) (append sources terms)))

(defun boundaries (sources rules &key (limit 64))
  "Compare selected operations across C# scopes."
  (apply #'%observe "boundaries" *source-directory* limit (length sources)
         (append sources (%observation-rules rules))))

(defun change-propagation (repository &key changed (commits 500) (support 3) (limit 64))
  "Compare the supplied or current changed paths with their historical companions."
  (apply #'%observe "changes" *source-directory* limit repository commits support changed))

(defun boundary (repository selection &key (revision "HEAD") (commits 12))
  "Resolve historical uses of path.cs, path.cs#Type or path.cs#Type.Member."
  (%observe "boundary" *source-directory* commits repository selection revision))

(defun coupling (repository anchor scope &key (revision "HEAD") (commits 500)
                 (support 3) (limit 64) (offset 0) family exclude-directories exclude-suffixes)
  "Compare external C# changes in scope commits with and without the anchor."
  (apply #'%observe "coupling" *source-directory* limit repository anchor scope
         revision commits support offset family (length exclude-directories)
         (append exclude-directories exclude-suffixes)))

(defun corr-wait (ref &key (seconds 600))
  "Wait for a complete search. Signal a condition on error or timeout."
  (loop repeat (ceiling (* 20 seconds))
        for status = (corr-status ref)
        for state = (getf status :state)
        when (equal state "complete") return status
        unless (equal state "running") do (error "Search ~A ~A" state (or (getf status :error) ""))
        do (sleep 0.05)
        finally (error "Search ~A timed out" ref)))

(defun %mark (cell)
  (let ((state (getf cell :state)))
    (cond ((equal state "present") "+")
          ((equal state "conditional") "~")
          ((equal state "absent") ".")
          (t "?"))))

(defun %measurement (cell)
  (let ((count (getf cell :count)) (base (getf cell :denominator)))
    (cond ((getf cell :display))
          (base (format nil "~D/~D" count base))
          ((and count (plusp count)) (format nil "+~D~A" count (if (getf cell :partial) "?" "")))
          (t (%mark cell)))))

(defun %fit (string width &optional tail)
  (cond ((<= (length string) width) (format nil "~vA" width string))
        (tail (concatenate 'string ".." (subseq string (- (length string) width -2))))
        (t (concatenate 'string (subseq string 0 (- width 2)) ".."))))

(defun %evidence-lines (columns cells)
  (loop for name in columns for cell in cells
        for detail = (getf cell :detail)
        append
        (cons (format nil "~A ~A~A" (%mark cell) name (if detail (format nil "   ~A" detail) ""))
              (loop for item in (getf cell :sites)
                    for line = (getf item :line)
                    append (list (if (zerop line) (getf item :path)
                                     (format nil "~A:~D" (getf item :path) line))
                                 (getf item :text) (getf item :context))))))

(defun %wrapped-lines (lines)
  (loop for s in lines when s append
        (loop for i from 0 below (length s) by 77
              collect (subseq s i (min (+ i 77) (length s))))))

(defun %site-name (site)
  (let* ((path (getf site :path))
         (slash (position-if (lambda (c) (or (char= c #\/) (char= c #\\))) path :from-end t)))
    (format nil "~A:~D" (if slash (subseq path (1+ slash)) path) (getf site :line))))

(defun %coupling-page (report row page)
  (let* ((cols (getf report :timeline)) (a (getf (getf report :query) :anchor))
         (mask (getf row :eligible)) (hits (getf row :touched)))
    (if (zerop page)
        (%wrapped-lines (list (concatenate 'string "A  " a)
                              (concatenate 'string "B  " (getf row :label))
                              (format nil "~D eligible   ~D absent   ~D unknown"
                                      (count #\1 mask) (count #\0 mask) (count #\? mask))))
        (loop for i from (* 9 (1- page))
              for col in (nthcdr i cols) repeat 9
              for changed = (char= (char hits i) #\1)
              for state = (case (char mask i)
                            (#\0 "absent") (#\? "unknown")
                            (t (if (getf col :anchor)
                                   (if changed "A + B" "A only")
                                   (if changed "B only" "neither"))))
              collect (format nil "~A  ~8A  ~A" (getf col :date) state (getf col :id))))))

(defun observation-table (report)
  "A live matrix over a report. *point* follows the selected observation."
  (let* ((rows (getf report :rows)) (names (getf report :columns))
         (n (length rows)) (span (min 4 (length names)))
         (history (equal (getf report :instrument) "coupling"))
         (width (if history 12 (floor 48 span)))
         (label-width (if history 38 26))
         (at (or (and history 0) (position-if (lambda (item)
                                (let ((marks (mapcar #'%mark (getf item :cells))))
                                  (and (member "." marks :test #'equal)
                                       (intersection marks '("+" "~") :test #'equal)))) rows) 0))
         (left 0) (page 0) (pages 1) (notes (zerop n)))
    (labels
        ((pick (i) (setf at (min (max 0 (1- n)) (max 0 i)) page 0))
         (columns (list) (subseq list left (+ left span)))
         (across (values) (format nil "~{~A~}" (loop for s in values collect
                              (concatenate 'string " " (%fit s (1- width) t)))))
         (draw ()
           (let* ((item (nth at rows)) (visible (columns names))
                  (cells (when item (columns (getf item :cells))))
                  (top (max 0 (min (- at 4) (- n 10))))
                  (lines
                    (cond
                      (notes (%wrapped-lines (getf report :notes)))
                      (history (%coupling-page report item page))
                      ((plusp page)
                       (%wrapped-lines (append (list (getf item :label) (getf item :detail))
                                               (%evidence-lines visible cells))))
                      (t (cons (%fit (or (getf item :detail) (getf item :label)) 77)
                           (loop for name in visible for cell in cells
                                 for site = (first (getf cell :sites))
                                 append
                                 (list (format nil "~A ~A ~A" (%mark cell) (%fit name 23 t)
                                               (if (and site (plusp (getf site :line)))
                                                   (%fit (%site-name site) 50 t)
                                                   (or (getf cell :detail) "")))
                                       (%fit (or (getf site :text) (getf cell :detail) "") 77)))))))
                  (start (if (and history (not notes)) 0 (* 9 (max 0 (if notes page (1- page)))))))
             (setf *point* item
                   pages (cond ((and history (not notes)) (ceiling (length (getf report :timeline)) 9))
                               ((or notes (plusp page)) (max 1 (ceiling (length lines) 9)))
                               (t 1)))
             (apply #'stack
                    (dim (format nil "~A~A" (%fit (if (< n (getf report :total))
                                                     (format nil "~D/~D  of ~D" (1+ at) n (getf report :total))
                                                     (format nil "~D/~D" (if item (1+ at) 0) n)) (+ label-width 2))
                                             (across visible)))
                    (append
                      (loop for i from top below (min n (+ top 10)) for r = (nth i rows)
                            for line = (format nil "~A~A~A" (if (= i at) "> " "  ")
                                               (%fit (getf r :label) label-width history)
                                               (across (mapcar #'%measurement (columns (getf r :cells)))))
                            collect (if (= i at) (text line) (dim line)))
                      (list (dim (if (or notes (plusp page))
                                     (format nil "  ~D/~D" (if notes (1+ page) page) pages) ""))
                            (apply #'text (subseq lines start (min (+ start 9) (length lines)))))))))
         (move (key x y part)
           (declare (ignore x y part))
           (case key
             ((:up :wheel-up) (pick (1- at)))
             ((:down :wheel-down) (pick (1+ at)))
             (:pageup (pick (- at 10))) (:pagedown (pick (+ at 10)))
             (:home (pick 0)) (:end (pick n))
             (:right (setf left (min (1+ left) (- (length names) span)) page 0))
             (:left (setf left (max 0 (1- left)) page 0))
             (:n (when (plusp n) (setf notes (not notes) page 0)))
             (:back (setf page (max 0 (1- page))))
             (:space (setf page (mod (1+ page) (if notes pages (1+ pages))))))))
      (live #'draw #'move))))
