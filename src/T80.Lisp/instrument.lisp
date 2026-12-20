(in-package :cl-user)

(defvar *source-directory* "")
(defvar *arguments* nil)
(defvar *editor-keys* (make-hash-table :test 'equal))

(defun beside-source (file)
  (concatenate 'string *source-directory* file))

(defun bind-editor (key transform)
  (let ((name (string-upcase (string key))))
    (unless (member name '("F1" "F2" "F3" "F4" "F7" "F8" "F9")
                    :test #'equal)
      (error "No programmable key ~A" name))
    (if transform
        (setf (gethash name *editor-keys*) transform)
        (remhash name *editor-keys*))
    (%editor-key name (not (null transform)))
    key))

(defun %transform (name source)
  (let ((result (funcall (gethash name *editor-keys*) source)))
    (check-type result string)
    result))

(defun vi-bind (keys &optional (action nil supplied-p))
  "Look up KEYS or bind them to a native action or text transform. NIL unbinds."
  (if supplied-p (%vi-bind keys action) (%vi-bind keys)))

(defun vi-command (name &optional (action nil supplied-p))
  "Look up or bind an Ex command by name, without the colon. NIL unbinds."
  (if supplied-p (%vi-command name action) (%vi-command name)))

;; Functions registered with vi-interactive run against a private working
;; buffer. All positions are zero-based, with an exclusive upper bound.
(defun vi-interactive (function) (%vi-interactive function))
(defun vi-buffer-string () (%vi-editor "buffer"))
(defun vi-buffer-id () (%vi-editor "id"))
(defun vi-file-name () (%vi-editor "file"))
(defun vi-modified-p () (%vi-editor "modified"))
(defun vi-point () (%vi-editor "point"))
(defun vi-point-max () (%vi-editor "length"))
(defun vi-line-number () (%vi-editor "line"))
(defun vi-line-beginning () (%vi-editor "bol"))
(defun vi-line-end () (%vi-editor "eol"))
(defun vi-count () (%vi-editor "count"))
(defun vi-argument () (%vi-editor "argument"))
(defun vi-region-active-p () (%vi-editor "region"))
(defun vi-region-beginning () (%vi-editor "begin"))
(defun vi-region-end () (%vi-editor "end"))
(defun vi-substring (start end) (%vi-editor "slice" start end))
(defun vi-region-string () (vi-substring (vi-region-beginning) (vi-region-end)))
(defun vi-goto (position) (%vi-editor "goto" position))
(defun vi-select (start end) (%vi-editor "select" start end))
(defun vi-replace (start end text) (%vi-editor "replace" start end text))
(defun vi-insert (&rest strings)
  (vi-replace (vi-point) (vi-point) (apply #'concatenate 'string strings)))
(defun vi-delete (start end) (vi-replace start end ""))
(defun vi-message (control &rest args) (%vi-editor "message" (apply #'format nil control args)))
(defun vi-status (text) (%vi-editor "status" (or text "")))

(defun source-tree (path)
  "An on-disk tree or single text file relative to the active Vi buffer."
  (check-type path string)
  path)

(defun %correlation-recipe (source against normalize compare support background gain)
  (dolist (item normalize)
    (unless (member item '(whitespace comments local-identifiers literals))
      (error "Unknown normalization ~A" item)))
  (let ((weights (case compare
                   (expression-structure '(3 4 5 0))
                   (tokens '(1 0 0 0))
                   (shape '(0 1 0 0))
                   (context '(0 0 1 0))
                   (names '(0 0 0 1))
                   (otherwise (if (functionp compare) (list compare) compare)))))
    (unless (and (listp weights) (member (length weights) '(1 4)))
      (error "Unknown comparison ~A" compare))
    (append (list source against support (not (null background)) gain)
            (mapcar (lambda (item) (not (null (member item normalize))))
                    '(whitespace comments local-identifiers literals))
            weights)))

(defun correlate (source &key (against source)
                             (normalize '(whitespace comments local-identifiers))
                             (compare 'expression-structure)
                             (support 3) background (gain 0))
  "Launch a Vi correlation. COMPARE accepts a preset, four weights or a function."
  (apply #'%vi-editor "correlate"
         (%correlation-recipe source against normalize compare support background gain)))

(defun corr-search (source &key (against source)
                               (normalize '(whitespace comments local-identifiers))
                               (compare 'expression-structure)
                               (support 3) (gain 0) (minimum 0.8d0) (count 20) exhaustive)
  "Start a background comparison and return its search reference."
  (unless (or (null exhaustive) (eq exhaustive t) (typep exhaustive '(integer 1 16)))
    (error "Expected NIL, T or 1 to 16 workers"))
  (apply #'%vi-editor "search" "start" minimum count (if (eq exhaustive t) -1 (or exhaustive 0))
         (%correlation-recipe source against normalize compare support t gain)))

(defun corr-page (ref &key (offset 0) (count 0))
  "Return ranked families. A zero COUNT uses the original search count."
  (%vi-editor "search" "page" ref offset count))
(defun corr-members (ref &key (offset 0) (count 20))
  (%vi-editor "search" "members" ref offset count))
(defun corr-inspect (ref) (%vi-editor "search" "inspect" ref))
(defun corr-dismiss (ref) (%vi-editor "search" "dismiss" ref))
(defun corr-undo (ref) (%vi-editor "search" "undo" ref))
(defun corr-status (ref) (%vi-editor "search" "status" ref))
(defun corr-cancel (ref) (%vi-editor "search" "cancel" ref))
(defun corr-release (ref) (%vi-editor "search" "release" ref))
(defun corr-visit (ref) (%vi-editor "search-visit" ref))

(defun vi-wrap (&optional (on nil supplied-p))
  (if supplied-p (%vi-editor "wrap" on) (%vi-editor "wrap")))

(defun vi-run-command (name)
  "Invoke a loaded interactive Lisp command in the current editor transaction."
  (vi-buffer-id) ; Require an editor even if the command never reads its buffer.
  (let* ((binding (vi-command name))
         (callback (%vi-interactive-function binding)))
    (unless binding (error "Unknown Vi command ~A" name))
    (unless callback (error "Vi command ~A is not an interactive Lisp command" name))
    (funcall callback)))

(defun %show (value)
  (let ((*print-length* 120) (*print-level* 12) (*print-circle* t)
        (*print-pretty* t) (*print-right-margin* 78))
    (prin1-to-string value)))

;; Read and evaluate in sequence. A form may change the package or the
;; reader used for the very next form. The editor never runs the reader.
(defun %run-source (source directory)
  (setf *source-directory* directory)
  (let ((end (gensym)) (result nil))
    (with-input-from-string (input source)
      (loop
        (let ((start (file-position input)))
          (%bounds start start)
          (let ((form (read input nil end)))
            (when (eq form end) (return result))
            (%bounds start (file-position input))
            (setf result (multiple-value-list (eval form)))
            (setf *** **  ** *  * (first result)
                  /// //  // /  / result)))))))

;; Console input follows the shell for this evaluation only. Other users
;; of the same image, including file buffers, keep their pathname defaults.
(defun %run-prompt (source directory)
  (let ((*default-pathname-defaults* (pathname directory)))
    (%run-source source directory)))

(defun text (&rest lines)
  (apply #'%text "text" (mapcar #'princ-to-string lines)))

(defun dim (&rest lines)
  (apply #'%text "dim" (mapcar #'princ-to-string lines)))

(defun inverse (&rest lines)
  (apply #'%text "inverse" (mapcar #'princ-to-string lines)))

(defun row (&rest parts) (apply #'%box "row" parts))
(defun stack (&rest parts) (apply #'%box "stack" parts))

(defun plot (width height &optional (name ""))
  (%plot width height name))

(defun network (nodes links &key (name "network") (layout :force) (curved :auto))
  "Draw a network in :force, :fan, :bundle or :hops layout. Supply node plists
with :id and optional :label, :group and :weight. Each link is (from-id to-id [weight]).
With :curved :auto, FORCE and HOPS draw arcs and FAN draws straight spokes.
Use :curved t or nil to override those defaults. BUNDLE has its own routing.
Keep the name and node IDs stable across LIVE snapshots to retain positions."
  (unless (keywordp layout) (error "Expected a network layout keyword."))
  (%network nodes links name (string-downcase (symbol-name layout)) curved))

(defun line (plot x0 y0 x1 y1 &optional (ink 255))
  (%line plot (round x0) (round y0) (round x1) (round y1) ink))

(defun dot (plot x y &optional (ink 255))
  (%dot plot (round x) (round y) ink))

;; Draw into the innermost scope, layer or geometry. Special bindings unwind
;; on errors and let an ordinary function contribute to the current drawing.
(defvar *scope-target* nil)
(defvar *scope-width* 640)
(defvar *scope-height* 360)

(defun %drawing-form (function forms)
  (let (options)
    (loop while (keywordp (car forms)) do
      (push (pop forms) options)
      (unless forms (error "Missing drawing option value"))
      (push (pop forms) options))
    `(,function (lambda () ,@forms) ,@(nreverse options))))

(defun %paint-scope (paint &key (width 640) (height 360) (name "scope"))
  (let ((*scope-target* (%scope width height name))
        (*scope-width* width) (*scope-height* height))
    (funcall paint)
    (%scope-finish *scope-target*)))

(defmacro scope (&rest forms)
  "Record a vector panel. Leading options are :width, :height and :name."
  (%drawing-form '%paint-scope forms))

(defun %paint-layer (paint &key (intensity 1) (width 1.25) transform (spin 0) (pivot 0) geometry deflect)
  (let ((*scope-target* (%layer *scope-target* intensity width transform spin pivot geometry deflect)))
    (funcall paint)))

(defmacro layer (&rest forms)
  "Set this layer's intensity, stroke width in pixels, affine transform, spin and deflection."
  (%drawing-form '%paint-layer forms))

(defmacro geometry (&body forms)
  "Record a reusable path for one or more layers with different settings."
  `(let ((*scope-target* (%geometry)))
     ,@forms
     (%geometry-finish *scope-target*)))

(defun scope-fill (points &optional (ink 255) alpha)
  "Fill a closed polygon in scope coordinates using the even-odd rule."
  (%scope-fill *scope-target* points ink alpha))

(defun scope-label (x y value &key (align :center) (ink 153) (paper 0))
  "Place VGA text at a scope coordinate. Earlier labels have priority."
  (%scope-label *scope-target* x y (princ-to-string value)
                (ecase align (:left 0) (:center 1) (:right 2)) ink paper))

(defun scope-line (x0 y0 x1 y1 &optional (ink 255))
  (%scope-line *scope-target* x0 y0 x1 y1 ink))
(defun scope-dot (x y &optional (ink 255)) (%scope-dot *scope-target* x y ink))
(defun segment (a b &optional (ink 255)) (%segment *scope-target* a b ink))
(defun point (p &optional (ink 255)) (%point *scope-target* p ink))
(defun arc (center radius start sweep &optional (ink 255))
  (%arc *scope-target* center radius start sweep ink))
(defun circle (center radius &optional (ink 255)) (arc center radius 0 (* 2 pi) ink))
(defun cubic (a b c d &optional (ink 255)) (%cubic *scope-target* a b c d ink))
(defun polyline (points &optional (ink 255)) (%scope-path *scope-target* points ink nil))
(defun trajectory (points &optional (ink 255)) (polyline points ink))
(defun path (points &optional (ink 255)) (polyline points ink))
(defun point-cloud (points &optional (ink 255)) (%scope-path *scope-target* points ink t))
(defun crosshair (position &optional (radius 5) (ink 255))
  (%crosshair *scope-target* position radius ink))

(defun grid (kind &key (center (complex (/ *scope-width* 2) (/ *scope-height* 2)))
                       (radius (/ (min *scope-width* *scope-height*) 2))
                       (rings 4) (spokes 12) (step 32) (ink 255))
  (ecase kind
    (:polar
     (check-type rings (integer 0 4096))
     (check-type spokes (integer 0 4096))
     (check-type radius (real 0 10000000))
     (let ((c (if (numberp center) center
                  (complex (elt center 0) (elt center 1)))))
       (dotimes (i rings) (circle c (* radius (/ (1+ i) rings)) ink))
       (dotimes (i spokes) (segment c (+ c (* radius (cis (/ (* i 2 pi) spokes)))) ink))))
    (:cartesian
     (check-type step (real (0)))
     (loop for x from 0 below *scope-width* by step do (scope-line x 0 x *scope-height* ink))
     (loop for y from 0 below *scope-height* by step do (scope-line 0 y *scope-width* y ink)))))

(defun live (paint &optional receive)
  (%live paint (when receive
                 (lambda (key x y part)
                   (funcall receive (intern key :keyword) x y part)))))

(defun snapshot (instrument) (%snapshot instrument))

(defun operate (instrument key &optional (x 0) (y 0) (part ""))
  (%operate instrument (string-upcase (string key)) x y part)
  instrument)

(defun inspect-panel (instrument)
  (%describe-panel instrument))

(defstruct (cursor (:constructor cursor (value))) value)

;; The inspector is an ordinary instrument. It retains objects, not their
;; printed representation. A point can be used as input to the next form.
(defvar *point* nil)

(defun %items (x)
  (cond ((and (vectorp x) (not (stringp x))) x)
        ((hash-table-p x)
         (coerce (loop for k being the hash-keys in x using (hash-value v)
                       collect (vector k v))
                 'vector))
        ((consp x)
         (if (ignore-errors (list-length x))
             (coerce x 'vector)
             (vector (car x) (cdr x))))
        (t (vector x))))

(defun %brief (x)
  (let ((*print-length* 6) (*print-level* 3) (*print-circle* t)
        (*print-pretty* nil))
    (substitute #\Space #\Newline (prin1-to-string x))))

(defun browse (value)
  (let ((items (%items value)) (at 0) parents)
    (labels ((pick (n) (setf at (max 0 (min n (1- (length items))))))
             (point () (when (plusp (length items)) (aref items at)))
             (draw ()
               (setf *point* (point))
               (apply #'stack
                      (dim (format nil "~s    ~d entries    ~{[~d]~}"
                                   (type-of value) (length items)
                                   (reverse (mapcar #'third parents))))
                      (loop for i from (max 0 (- at 7)) below (min (+ at 9) (length items))
                            for line = (format nil "~a ~6d   ~a" (if (= i at) ">" " ")
                                               i (%brief (aref items i)))
                            collect (if (= i at) (text line) (dim line)))))
             (move (key x y part)
               (declare (ignore x y part))
               (case key
                 ((:up :wheel-up) (pick (1- at)))
                 ((:down :wheel-down) (pick (1+ at)))
                 (:pageup (pick (- at 15)))
                 (:pagedown (pick (+ at 15)))
                 (:home (pick 0))
                 (:end (pick (length items)))
                 (:right (when (and (plusp (length items)) (not (eq value (point))))
                           (push (list value items at) parents)
                           (setf value (point) items (%items value) at 0)))
                 (:left (when parents
                          (destructuring-bind (previous entries index) (pop parents)
                            (setf value previous items entries at index)))))))
      (live #'draw #'move))))

(defun %inspect-last ()
  (browse (if (%viewp *) (inspect-panel *) *)))
