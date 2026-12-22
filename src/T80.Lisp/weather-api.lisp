;; Describe the display once. The native instrument can then change station,
;; hour, projection and scale without running the Lisp program again.
(defpackage :t80-weather
  (:nicknames :wx)
  (:use :cl)
  (:shadow :trace)
  (:export :weather :layers :keys :forecast-panel :trace :bars :overlay :field
           :change :average))

(in-package :t80-weather)

(defparameter *measurements*
  '((:temperature    "TEMP"     "C"   "0.0"  :signed)
    (:precipitation  "PRECIP"   "mm"  "0.##" :zero)
    (:cloud          "CLOUD"    "%"   "0")
    (:wind-speed     "WIND"     "m/s" "0.0"  :zero)
    (:wind-direction "DIR"      "deg" "0")
    (:pressure       "MSLP"     "hPa" "0.0")
    (:humidity       "HUMIDITY" "%"   "0")
    (:dew-point      "DEW"      "C"   "0.0"  :signed)
    (:gusts          "GUST"     "m/s" "0.0"  :zero)))

(defun hours (n)
  (unless (typep n '(integer 1 96)) (error "Expected 1 to 96 whole hours"))
  n)

(defun change (source hours)
  "Subtract the sample HOURS earlier from each reading."
  (list source :change (hours hours)))

(defun average (source hours)
  "Mean of the last HOURS samples, including the selected hour."
  (list source :average (hours hours)))

(defun caption (text limit)
  (unless (and (stringp text) (<= (length text) limit)
               (every (lambda (c) (<= 32 (char-code c) 126)) text))
    (error "Expected up to ~D printable ASCII characters" limit))
  text)

(defun band (input label unit digits bars fill arrows total)
  (destructuring-bind (source &optional operation n)
      (if (keywordp input) (list input) input)
    (destructuring-bind (id name units pattern &optional scale)
        (or (assoc source *measurements*) (error "Unknown measurement ~S" source))
      (when operation
        (hours n)
        (unless (member operation '(:change :average)) (error "Unknown operation ~S" operation))
        (when (eq id :wind-direction) (error "A bearing needs circular arithmetic")))
      (when (and arrows (not (and (eq arrows :wind-direction) (member id '(:wind-speed :gusts)))))
        (error "Use :arrows :wind-direction with wind speed or gusts"))
      (when (and total (or operation (not (eq id :precipitation))))
        (error "Use :total with hourly precipitation"))
      (when (and digits (not (member digits '("0" "0.0" "0.00" "0.##") :test #'equal)))
        (error "Expected format 0, 0.0, 0.00 or 0.##"))
      (let ((delta (eq operation :change)) (mean (eq operation :average)))
        (list "Source" (string-downcase (symbol-name id))
              "Label" (caption (or label (cond (delta (format nil "~A D~DH" name n))
                                              (mean (format nil "~A AVG ~DH" name n))
                                              (t name))) 32)
              "Unit" (caption (or unit units) 16)
              "Format" (or digits pattern)
              "Bars" bars "Fill" (not (null fill)) "Arrows" (not (null arrows))
              "Zero" (or delta (eq scale :zero))
              "Signed" (or delta (eq scale :signed))
              "Change" (if delta n 0) "Average" (if mean n 0)
              "TotalHours" (if total (hours total) 0))))))

(defun trace (source &key label unit format fill arrows)
  (band source label unit format nil fill arrows nil))

(defun bars (source &key label unit format total)
  (band source label unit format t nil nil total))

(defun field (source)
  (unless (eq source :cloud) (error "Expected a cloud field"))
  source)

(defun overlay (band field)
  (unless (and (equal (first band) "Source") (eq field :cloud))
    (error "Overlay a trace or bars on a cloud field"))
  (list* "Cloud" t band))

(defun forecast-panel (&rest bands)
  (unless (and (<= 1 (length bands) 6)
               (every (lambda (b) (and (consp b) (member (first b) '("Source" "Cloud") :test #'equal)))
                      bands))
    (error "Expected one to six forecast bands"))
  bands)

(defun layers (&rest names)
  "Assign map layers to the number keys in order."
  (unless (and names (equal names (remove-duplicates names))
               (every (lambda (n) (member n '(:wind :temperature :pressure :radar))) names))
    (error "Choose distinct layers from wind, temperature, pressure and radar"))
  (mapcar (lambda (n) (string-downcase (symbol-name n))) names))

(defun key-name (name)
  (or (and (stringp name)
           (or (find name '("0" "Left" "Right" "PageUp" "PageDown" "Home" "End" "Space" "+" "-"
                            "F1" "F2" "F3" "F4" "F5" "F7" "F8" "F9" "F10" "F11" "F12")
                     :test #'string-equal)
               (and (= 1 (length name))
                    (find (char-upcase (char name 0)) "ABCDEFGHIJKLMNOPRSTUVWXYZ")
                    (string-upcase name))))
      (error "Unavailable weather key ~S" name)))

(defun keys (&rest bindings)
  (unless (evenp (length bindings)) (error "Pair each key with an action"))
  (let ((seen nil))
    (loop for (key action) on bindings by #'cddr
          for name = (key-name key)
          do (when (member name seen :test #'equal) (error "Duplicate key ~A" name))
             (push name seen)
             (unless (member action '(:local :globe :previous-hour :next-hour :previous-day :next-day
                                      :now :end :pause :refresh :zoom-in :zoom-out))
               (error "Unknown action ~S" action))
          append (list name (string-downcase (symbol-name action))))))

;; At the boundary, printable ASCII strings need only quote and backslash
;; escaping. The Lisp string printer handles both. No user forms cross it.
(defun json-value (x)
  (cond ((null x) "false") ((eq x t) "true")
        ((integerp x) (format nil "~D" x))
        ((stringp x) (prin1-to-string (caption x 32)))
        (t (error "Invalid weather value ~S" x))))

(defun json-object (fields)
  (format nil "{~{~A~^,~}}"
          (loop for (name value) on fields by #'cddr
                collect (format nil "~A:~A" (json-value name) (json-value value)))))

(defun weather (layers panel keys)
  (let ((*print-pretty* nil) (*print-circle* nil) (*print-length* nil) (*print-level* nil))
    (format nil "{\"Layers\":[~{~A~^,~}],\"Keys\":~A,\"Bands\":[~{~A~^,~}]}"
            (mapcar #'json-value layers) (json-object keys) (mapcar #'json-object panel))))

(in-package :cl-user)
