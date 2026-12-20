(in-package :cl-user)

(defun %expect-index (records key side)
  ;; A position is always positive, including for NIL keys and NIL records.
  (let ((index (make-hash-table :test #'equal)))
    (values index
            (loop for i from 1 for value across records
                  for id = (funcall key value)
                  for previous = (gethash id index)
                  when previous do (error "Duplicate ~A identity ~S at ~D and ~D" side id previous i)
                  do (setf (gethash id index) i)
                  collect id))))

(defun %expect-print (object)
  (let ((*print-circle* t) (*print-pretty* nil) (*print-length* nil)
        (*print-level* nil) (*print-base* 10) (*print-radix* nil))
    (prin1-to-string object)))

(defun %expect-axis (keys)
  ;; Allocate by Lisp equality before printing. Distinct objects can have
  ;; identical printed representations. Real axes run in numerical order.
  (let ((lookup (make-hash-table :test #'equal)) (distinct nil))
    (dolist (key keys)
      (unless (gethash key lookup)
        (setf (gethash key lookup) t)
        (push key distinct)))
    (setf distinct (nreverse distinct))
    (when (every #'realp distinct) (setf distinct (stable-sort distinct #'<)))
    (loop for key in distinct for n from 1
          do (setf (gethash key lookup) (vector n (%expect-print key))))
    lookup))

(defun %expect-send (report target display)
  ;; Only printable evidence leaves the image. Never read a printed value
  ;; back in order to compare it. Positions are NIL on the missing side.
  (let* ((rows (getf report :rows))
         (axes (getf report :coordinates))
         (xs (when axes (%expect-axis (loop for row in rows collect (getf row :x)))))
         (ys (when axes (%expect-axis (loop for row in rows collect (getf row :y)))))
         (names (when (getf report :property-mode)
                  (%expect-axis (loop for row in rows append
                                  (loop for p in (getf row :properties) collect (getf p :name)))))))
    (labels ((tag (symbol) (string-downcase (symbol-name symbol)))
             (property (p)
               (let ((change (getf p :change)))
                 (vector (gethash (getf p :name) names) (tag (getf p :status))
                         (unless (eq change :added) (%expect-print (getf p :before)))
                         (unless (eq change :removed) (%expect-print (getf p :after))))))
             (postcondition (check)
               (let ((rule (getf check :rule)) (presence (getf check :presence)))
                 (vector (tag (first rule)) (%expect-print (second rule))
                         (when (cddr rule) (%expect-print (third rule)))
                         (when (eq (first rule) :value) (%expect-print (fourth rule)))
                         (tag (getf check :status)) (tag presence)
                         (when (eq presence :present) (%expect-print (getf check :actual)))
                         (getf check :after-index))))
             (record (row)
               (let ((a (getf row :before-index)) (b (getf row :after-index)))
                 (vector (%expect-print (getf row :id)) (tag (getf row :status))
                         a (when a (funcall display (getf row :before)))
                         b (when b (funcall display (getf row :after)))
                         (when axes (gethash (getf row :x) xs))
                         (when axes (gethash (getf row :y) ys))
                         (when names (map 'vector #'property (getf row :properties)))))))
      (%expect-report target (map 'vector #'record rows)
                      (map 'vector #'postcondition (getf report :postconditions))))))

(defun %expect-property-index (plist id side)
  ;; Store the cons holding the value. A present NIL must differ from a
  ;; missing key, and the original list belongs to the caller.
  (let ((index (make-hash-table :test #'equal)) (keys nil))
    (loop while plist do
      (unless (and (consp plist) (consp (cdr plist)))
        (error "Expected a proper property list for ~A record ~S" side id))
      (let ((key (car plist)))
        (when (gethash key index)
          (error "Duplicate property ~S for ~A record ~S" key side id))
        (push key keys)
        (setf (gethash key index) (cdr plist)
              plist (cddr plist))))
    (values index (nreverse keys))))

(defun %expect-properties (id before after presence project test permit permit-property counts)
  (multiple-value-bind (left keys)
      (%expect-property-index (unless (eq presence :added) (funcall project before)) id :before)
    (multiple-value-bind (right more)
        (%expect-property-index (unless (eq presence :removed) (funcall project after)) id :after)
      ;; Whole-record membership is decided once, even for empty records.
      (let ((status (cond ((null presence) :same)
                          ((funcall permit id) :permitted) (t :unexpected)))
            (details nil))
        (labels ((compare-one (key a b)
                   (let* ((change (cond ((null a) :added) ((null b) :removed)
                                        ((funcall test (car a) (car b)) :same) (t :changed)))
                          (state (cond (presence status)
                                       ((eq change :same) :same)
                                       ((and permit-property (funcall permit-property id key)) :permitted)
                                       (t :unexpected))))
                     (when (or (eq status :same) (eq state :unexpected))
                       (setf status state))
                     (incf (getf counts state))
                     (incf (getf counts :total))
                     (push (list :name key :change change :status state
                                 :before (car a) :after (car b)) details))))
          (dolist (key keys)
            (compare-one key (gethash key left) (gethash key right)))
          (dolist (key more)
            (unless (gethash key left) (compare-one key nil (gethash key right)))))
        (values status (nreverse details))))))

(defun %expect-validate-rules (rules properties)
  (unless (ignore-errors (list-length rules))
    (error "REQUIRE expects a proper list of rules"))
  (loop for rule in rules for i from 1
        for n = (ignore-errors (list-length rule)) do
          (unless (and n (case (first rule)
                           (:value (= n 4))
                           ((:present :absent) (or (= n 2) (= n 3)))))
            (error "Invalid REQUIRE rule ~D. Expected (:value id property value), (:present id [property]) or (:absent id [property])" i))
          (when (and (> n 2) (null properties))
            (error "REQUIRE rule ~D needs PROPERTIES" i))))

(defun %expect-postconditions (rules rows)
  ;; Reuse projected evidence. A rule can name an identity missing from
  ;; both scans, and even an unchanged record can fail a required value.
  (let ((after (make-hash-table :test #'equal)))
    (dolist (row rows)
      (when (getf row :after-index) (setf (gethash (getf row :id) after) row)))
    (loop for rule in rules collect
      (let* ((row (gethash (second rule) after))
             (fieldp (cddr rule))
             (field (when fieldp
                      (find (third rule) (getf row :properties)
                            :key (lambda (p) (getf p :name)) :test #'equal)))
             (presence (cond ((null row) :missing-record)
                             ((and fieldp (or (null field) (eq :removed (getf field :change))))
                              :missing-property)
                             (t :present)))
             (actual (getf (if fieldp field row) :after))
             (passed (ecase (first rule)
                       (:value (and (eq presence :present) (equal (fourth rule) actual)))
                       (:present (eq presence :present))
                       (:absent (eq presence (if fieldp :missing-property :missing-record))))))
        (list :rule rule :status (if passed :passed :failed)
              :presence presence :actual actual :after-index (getf row :after-index))))))

(defun expect (before after &key (identity #'identity) (permit (constantly nil)) (otherwise #'equal)
                                 properties permit-property (permit-add permit) (permit-remove permit)
                                 require x y)
  "Compare two sequences by EQUAL keys. PROPERTIES projects records to property lists.
OTHERWISE compares matched values, or whole records without PROPERTIES.
PERMIT-PROPERTY receives the identity and changed property name. With PROPERTIES,
PERMIT covers only additions and removals of entire records.
PERMIT-ADD and PERMIT-REMOVE override PERMIT for their respective directions.
REQUIRE checks the final state independently of permissions and OTHERWISE.
Property rules require the record to exist, including (:absent id property).
X and Y receive the original record or, for an addition, the new record."
  (when (and permit-property (null properties))
    (error "PERMIT-PROPERTY requires PROPERTIES"))
  (unless (eq (null x) (null y)) (error "Supply both X and Y coordinates"))
  (when require (%expect-validate-rules require properties))
  (let ((a (coerce before 'vector)) (b (coerce after 'vector))
        (counts (when properties (list :total 0 :same 0 :permitted 0 :unexpected 0)))
        (rows nil) (same 0) (permitted 0) (unexpected 0))
    (multiple-value-bind (left keys) (%expect-index a identity :before)
      (multiple-value-bind (right more) (%expect-index b identity :after)
        (labels ((compare-one (id i j)
                   (let* ((old (when i (aref a (1- i)))) (new (when j (aref b (1- j))))
                          (source (if i old new))
                          (presence (cond ((null i) :added) ((null j) :removed)))
                          (permission (case presence (:added permit-add) (:removed permit-remove)
                                                     (otherwise permit))))
                     (multiple-value-bind (status details)
                         (cond (properties (%expect-properties id old new presence properties
                                                               otherwise permission permit-property counts))
                               ((and (null presence) (funcall otherwise old new)) :same)
                               ((funcall permission id) :permitted)
                               (t :unexpected))
                       (ecase status
                         (:same (incf same)) (:permitted (incf permitted)) (:unexpected (incf unexpected)))
                       (let* ((change (or presence (if (eq status :same) :same :changed)))
                              (row (list :id id :status status :change change
                                         :before-index i :before old :after-index j :after new)))
                         (when properties (setf (getf row :properties) details))
                         (when x (setf (getf row :x) (funcall x source)
                                      (getf row :y) (funcall y source)))
                         (push row rows))))))
          (loop for id in keys for i from 1 do (compare-one id i (gethash id right)))
          (loop for id in more for j from 1
                unless (gethash id left) do (compare-one id nil j)))))
    (let ((report (list :instrument "expect" :total (+ same permitted unexpected)
                        :same same :permitted permitted :unexpected unexpected
                        :coordinates (and x t) :property-mode (and properties t) :rows (nreverse rows))))
      (when properties (setf (getf report :property-counts) counts))
      (when require
        (let ((checks (%expect-postconditions require (getf report :rows))))
          (setf (getf report :postconditions) checks
                (getf report :required) (length checks)
                (getf report :failed) (count :failed checks :key (lambda (check) (getf check :status))))))
      (when (%expect-report "observing") (%expect-send report "emit" #'%expect-print))
      report)))

(defun expectation-summary (report)
  "Return the counts without printing the records."
  (append (loop for key in '(:total :same :permitted :unexpected) append (list key (getf report key)))
          (when (getf report :property-mode) (list :property-counts (getf report :property-counts)))
          (when (getf report :required)
            (list :required (getf report :required) :failed (getf report :failed)))))

(defun failed-postconditions (report)
  "Return unmet requirements in declaration order."
  (remove-if-not (lambda (check) (eq :failed (getf check :status))) (getf report :postconditions)))

(defun unexpected-changes (report)
  "Select unexpected rows, retaining the original records and their positions."
  (remove-if-not (lambda (row) (eq :unexpected (getf row :status))) (getf report :rows)))

(defun vi-expect (report &key (display #'%expect-print))
  "Open REPORT in Vi. Outside Vi return its counts. DISPLAY formats a record."
  (unless (equal (getf report :instrument) "expect") (error "Expected an EXPECT report"))
  (if (and (or (getf report :rows) (getf report :postconditions)) (%expect-report "editing"))
      (%expect-send report "show" display)
      (expectation-summary report)))
