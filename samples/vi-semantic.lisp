;; SEMANTIC  /  Apply a Lisp rule to the selected column of :boundary.
;; Load :runtime vi-semantic, then :semantic. Redefine sc-question and
;; evaluate (sc-replay) to compare readings without a new Git query.
;; (sc-pipe (sc-keep #'sc-unmatched)) filters the current selection.
;; (sc-current) returns :site, :prior, :peer, :selection and :reading.
;; Batch: --run vi-semantic.lisp [events] -- repo selector consumer revision
;; Batch and sc-open retain the standalone Lisp scope and its event model.

;; A register holds a list of records. Instructions read the original register
;; and the current selection. Each returns a new selection. Keep the inputs
;; read-only, so independent programs can share one observation.
(defun sc-run (facts &rest program)
  (reduce (lambda (rows step) (funcall step facts rows))
          program :initial-value facts))

(defun sc-keep (test)
  (lambda (facts rows)
    (declare (ignore facts))
    (remove-if-not test rows)))

(defun sc-index (records key)
  ;; NIL keys have no known identity. Never match two unknowns.
  (let ((table (make-hash-table :test 'equal)))
    (dolist (item (reverse records) table)
      (let ((id (funcall key item)))
        (when id (push item (gethash id table)))))))

(defun sc-link (field key test &optional (other-key key))
  ;; Attach all witnesses from the input, even when the selection is narrow.
  ;; Empty lists record a lack of matches in this reading.
  (lambda (facts rows)
    (let ((table (sc-index (remove-if-not test facts) other-key)))
      (loop for item in rows
            collect (list* field (gethash (funcall key item) table) item)))))

;; Boundary adapter. Preserve both sides and their exact commit identities.
(defun sc-decode (report)
  (let ((column (first (getf report :timeline)))
        (sites (coerce (getf report :sites) 'vector)))
    (unless (and (= 1 (length (getf report :timeline))) (getf column :available))
      (error "Need one available boundary comparison."))
    (flet ((lookup (index) (when index (aref sites index))))
      (loop for row in (getf report :rows)
            for cell = (first (getf row :cells))
            append (loop for delta in (getf cell :changes)
                         collect (list :commit column :file (getf row :path)
                                       :consumer-project (getf row :project)
                                       :edited (getf cell :edited) :change delta
                                       :old (lookup (getf delta :before))
                                       :new (lookup (getf delta :after))))))))

(defun sc-state (item) (getf (getf item :change) :state))
(defun sc-use (item) (getf (getf item :new) :use))
(defun sc-owner (item) (getf (getf item :new) :caller))
(defun sc-id (item side &optional name-only)
  ;; A documentation ID includes the qualified name and parameter types.
  (let* ((site (getf item side)) (id (getf site :symbol)))
    (when (and site (not (getf site :diagnostic))
               (getf site :project) id (plusp (length id))
               (not (equal (sc-state item) "unknown")))
      (list (getf site :project)
            (if name-only (subseq id 0 (position #\( id)) id)))))

(defun sc-target (item) (sc-id item :new))
(defun sc-prior-key (side &optional name-only)
  (lambda (item)
    (let ((id (sc-id item side name-only)))
      (when id (list (getf item :consumer-project) (getf item :file) id)))))

(defun sc-steady (item)
  (and (equal (sc-state item) "retained") (not (getf item :edited))))

;; The question. Redefine this function, then evaluate (sc-replay).
(defun sc-question (facts consumer &optional project)
  (sc-run facts
    (sc-keep (lambda (item)
               (and (or (null project) (equal (getf item :consumer-project) project))
                    (equal (getf item :file) consumer)
                    (equal (sc-state item) "added"))))
    (sc-link :prior (sc-prior-key :new) #'identity (sc-prior-key :old))
    (sc-link :names (sc-prior-key :new t) #'identity (sc-prior-key :old t))
    (sc-link :peers #'sc-target #'sc-steady)))

(defun sc-changed (item)
  (and (sc-steady item) (getf (getf item :change) :declaration-changed)))

(defun sc-history (item) (or (getf item :prior) (getf item :names)))
(defun sc-previous (item) (getf (getf item :old) :use))
(defun sc-class (item)
  (cond ((getf item :prior) :same) ((getf item :names) :name) (t :unseen)))

(defun sc-unmatched (item) (null (getf item :peers)))

(defvar *sc-pointer* nil)
(defun sc-current ()
  (unless *sc-pointer* (error "No reading."))
  (funcall *sc-pointer*))

(defun sc-short (name)
  (let* ((end (or (position #\( name) (length name)))
         (dot (position #\. name :from-end t :end end)))
    (subseq name (if dot (1+ dot) 0) end)))

(defun sc-leaf (file)
  (subseq file (1+ (or (position #\/ file :from-end t) -1))))

(defun sc-location (use)
  (format nil "~A:~D:~D" (sc-leaf (getf use :path))
          (getf use :line) (getf use :column)))

(defun sc-files (rows)
  (remove-duplicates
    (loop for item in rows append
          (loop for peer in (getf item :peers) collect (getf peer :file)))
    :test #'equal :from-end t))

;; One diagram. The 3 axes use parent line, added-site rank and file rank.
;; Data and geometry are built once per selection. Only the cursor is dynamic.
(defun sc-y (index count) (+ 10.0 (* 364.0 (/ (+ index 0.5) count))))
(defun sc-x (index count) (+ 474.0 (* 476.0 (/ (+ index 0.5) count))))
(defun sc-old-y (earlier)
  (let ((use (sc-previous earlier)))
    (sc-y (1- (getf use :line)) (max 1 (getf use :line-count)))))
(defun sc-arc (earlier y ink)
  (let ((old (sc-old-y earlier)))
    (cubic (complex 18 old) (complex 226 old) (complex 230 y) (complex 438 y) ink)))

(defun sc-layout (rows)
  (let* ((files (sc-files rows)) (n (length rows)) (m (length files))
         (wires
           (geometry
             (scope-line 18 10 18 374 54)
             (scope-line 438 10 438 374 64)
             (loop for i below m for x = (sc-x i m) do (scope-line x 10 x 374 27))
             (loop for item in rows for i from 0 for y = (sc-y i n) do
               (scope-line 450 y 950 y 24)
               (dolist (earlier (getf item :prior))
                 (sc-arc earlier y 128)
                 (scope-line 11 (sc-old-y earlier) 18 (sc-old-y earlier) 174))
               (case (sc-class item)
                 (:name (circle (complex 438 y) 5 228))
                 (:unseen (polyline (list (complex 432 y) (complex 438 (- y 6))
                                          (complex 444 y) (complex 438 (+ y 6))
                                          (complex 432 y)) 232))))))
         (spots
           (geometry
             (loop for item in rows for i from 0 for y = (sc-y i n) do
               (when (getf item :prior) (scope-dot 438 y 210))
               (loop for path in files for j from 0 for x = (sc-x j m)
                     for hits = (count path (getf item :peers) :test #'equal
                                       :key (lambda (p) (getf p :file)))
                     do (when (plusp hits)
                          (let ((r (* 2 (min 5 (1- hits)))))
                            (scope-line (- x r) y (+ x r) y 189)))))))
         (stats (format nil "~D same   ~D name only   ~D unseen    +~D  ~D matched  ~D links  ~D files"
                   (count :same rows :key #'sc-class) (count :name rows :key #'sc-class)
                   (count :unseen rows :key #'sc-class) n
                   (count-if (lambda (x) (getf x :peers)) rows)
                   (loop for row in rows sum (length (getf row :peers))) m)))
    (list files wires spots stats)))

(defun sc-field (layout rows at prior peer)
  (destructuring-bind (files wires spots stats) layout
    (declare (ignore stats))
    (let ((y (sc-y at (length rows))) (item (nth at rows)))
      (scope :width 960 :height 384 :name "uses"
        (layer :geometry wires :width 1)
        (layer :geometry spots :width 4)
        (layer :width 1.4
          (scope-line 452 y 950 y 99)
          (dolist (old (getf item :prior)) (sc-arc old y (if (eq old prior) 255 180)))
          (when prior (circle (complex 18 (sc-old-y prior)) 5))
          (crosshair (complex 438 y) 9)
          (when peer
            (let* ((col (position (getf peer :file) files :test #'equal))
                   (x (sc-x col (length files))))
              (circle (complex x y) 7))))))))

(defun sc-details (item prior peer)
  (let ((use (sc-use item))
        (decl (first (getf (getf item :new) :declarations))))
    (stack
      (dim (if prior
               (format nil "~A ~D  ~A  ~A"
                       (if (getf item :prior) "SAME" "NAME")
                       (getf (sc-previous prior) :line)
                       (sc-short (getf (getf prior :old) :caller))
                       (getf (getf prior :old) :expression))
               "No earlier matching name observed in this file"))
      (dim (format nil "+ ~A" (sc-location use)))
      (text (string-trim '(#\Space #\Tab) (getf use :text)))
      (dim (if decl (format nil "  ~A" (sc-location decl)) "  ?"))
      (dim (if peer (format nil "= ~A" (sc-location (sc-use peer)))
               "= no matching site observed"))
      (text (if peer (string-trim '(#\Space #\Tab) (getf (sc-use peer) :text)) "")))))

(defun sc-batch-panel (items reading &optional anchor)
  (let* ((column (first (getf (third reading) :timeline)))
         (rows items) (other 0) (old 0) (narrow nil)
         (layout (when rows (sc-layout rows)))
         (at (or (position (getf anchor :change) rows :test #'eq
                           :key (lambda (item) (getf item :change))) 0))
         (revision (subseq (getf column :id) 0 8))
         (issues (getf column :issues)))
    (labels ((here () (nth at rows))
             (peers () (getf (here) :peers))
             (peer () (nth other (peers)))
             (prior () (nth old (sc-history (here))))
             (current () (list :site (here) :peer (peer) :prior (prior)
                               :selection rows :reading reading))
             (pick (i)
               (setf at (min (1- (length rows)) (max 0 i)) other 0 old 0))
             (isolate ()
               (let* ((item (here))
                      (next (if narrow items
                                (remove-if-not (lambda (x) (equal (sc-owner x) (sc-owner item))) items)))
                      (new-layout (sc-layout next)))
                 (setf narrow (not narrow) rows next layout new-layout
                       at (position item rows :test #'eq))))
             (click (x y)
               (pick (floor (* (length rows) (- y 10)) 364))
               (let* ((files (first layout))
                      (j (floor (* (length files) (- x 474)) 476)))
                 (when (and (<= 0 j) (< j (length files)))
                   (setf other (or (position (nth j files) (peers) :test #'equal
                                            :key (lambda (p) (getf p :file))) 0)))))
             (paint ()
               (stack
                 (text (format nil "~A  ~A  ~A" revision (fourth layout)
                               (if (plusp issues) (format nil "PARTIAL ~D" issues) "")))
                 (sc-field layout rows at (prior) (peer))
                 (text (format nil "~A  ~D/~D  ~A   prior ~D/~D   peer ~D/~D"
                             (sc-short (sc-owner (here))) (1+ at) (length rows)
                             (if narrow "caller" "all")
                             (if (prior) (1+ old) 0) (length (sc-history (here)))
                             (if (peer) (1+ other) 0) (length (peers))))
                 (sc-details (here) (prior) (peer))))
             (move (key x y part)
               (case key
                 ((:up :wheel-up) (pick (1- at)))
                 ((:down :wheel-down) (pick (1+ at)))
                 (:home (pick 0)) (:end (pick (1- (length rows))))
                 (:space (isolate))
                 (:click (when (equal part "uses") (click x y)))
                 ((:pageup :pagedown)
                  (when (prior)
                    (setf old (mod (+ old (if (eq key :pageup) -1 1))
                                   (length (sc-history (here)))))))
                 ((:left :right)
                  (when (peers)
                    (setf other (mod (+ other (if (eq key :left) -1 1))
                                     (length (peers)))))))
               (setf *sc-pointer* #'current)))
      (setf *sc-pointer* #'current)
      (if items (live #'paint #'move)
          (dim (format nil "~A  0 selected  ~D issues" revision issues))))))

(defun sc-after (item) (getf (getf item :change) :after))
(defun sc-before (item) (getf (getf item :change) :before))

;; Native displays return only the chosen site numbers. Resolve them against
;; this selection. The original observation stays available to further rules.
(defun sc-map (items reading anchor)
  (let* ((cursor (fourth reading))
         (index (sc-index items #'sc-after)))
    (vi-boundary-map cursor
      (loop for item in items
            collect (list (sc-after item) (eq :name (sc-class item))
                          (mapcar #'sc-before (sc-history item))
                          (mapcar #'sc-after (getf item :peers))))
      (or (sc-after anchor) (getf cursor :after)))
    (setf *sc-pointer*
          (lambda ()
            (let* ((point (vi-boundary-cursor))
                   (here (first (gethash (getf point :after) index)))
                   (ids (getf point :selection)))
              (unless (equal (getf point :ref) (getf cursor :ref))
                (error "Boundary reading has changed"))
              (list :reading reading :site here
                    :selection (if ids (loop for id in ids
                                              collect (first (gethash id index))) items)
                    :prior (find (getf point :prior) (sc-history here) :key #'sc-before)
                    :peer (find (getf point :peer) (getf here :peers) :key #'sc-after))))))
  nil)

(defun sc-panel (items reading &optional anchor)
  (cond ((null (fourth reading)) (sc-batch-panel items reading anchor))
        ((null items) (vi-message "0 selected"))
        (t (sc-map items reading anchor))))

(defun sc-semantic ()
  (let* ((cursor (vi-boundary-reading))
         (report (getf cursor :reading))
         (facts (sc-decode report))
         (file (getf cursor :path)))
    (sc-panel (sc-question facts file (getf cursor :project))
              (list facts file report cursor))))

(defun sc-visit (&optional (side :prior))
  (let* ((state (sc-current))
         (cursor (fourth (getf state :reading)))
         (other (getf state side)))
    (unless (and cursor other) (error "No selected witness"))
    (ecase side
      (:prior (vi-boundary-visit cursor (sc-after (getf state :site)) (sc-before other)))
      (:peer (vi-boundary-visit cursor (sc-after (getf state :site)) (sc-after other)
                                :y-side :after)))))

(defun sc-replay ()
  (let* ((state (sc-current)) (reading (getf state :reading)))
    (sc-panel (sc-question (first reading) (second reading) (getf (fourth reading) :project))
              reading (getf state :site))))

(defun sc-pipe (&rest program)
  (let* ((state (sc-current)) (reading (getf state :reading))
         (selection (getf state :selection)))
    (sc-panel (apply #'sc-run (first reading)
                     (lambda (facts rows) (declare (ignore facts rows)) selection)
                     program)
              reading (getf state :site))))

(defun sc-open (repository selector consumer revision)
  (let* ((report (boundary repository selector :revision revision :commits 1))
         (facts (sc-decode report)))
    (sc-panel (sc-question facts consumer) (list facts consumer report))))

(vi-command "semantic" (vi-interactive #'sc-semantic))
(when *arguments* (apply #'sc-open *arguments*))
