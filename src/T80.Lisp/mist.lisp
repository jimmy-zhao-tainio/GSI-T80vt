;; Lisp owns the geometry, material laws and excitation. The worker traces
;; stationary paths once and retains signed stereo impulse responses.
(defpackage :t80-mist
  (:nicknames :mist)
  (:use :cl)
  (:export :scene :source :microphone :face :vault :cap :material :set-material
           :preview :estimate :compile-scene :info :response :record :drive :wave-rate :sweep))

(in-package :t80-mist)

(defun xyz (p)
  (unless (and (listp p) (= 3 (length p)) (every #'realp p))
    (error "Expected an (x y z) point"))
  p)

(defun source (position &key (delay-us 0))
  (append (xyz position) (list delay-us)))

(defun microphone (centre &key (axis '(1 0 0)) (spacing 180))
  (append (xyz centre) (xyz axis) (list spacing)))

(defun face (name vertices &optional reflection)
  "One named polygon, coordinates in mm. NIL means rigid."
  (list name (mapcar #'xyz vertices) reflection))

(defun vault (name centre radius length &key (half-angle 90) (crown '(0 0 1))
                                              (axis '(0 1 0)) reflection)
  "Finite open barrel. The centre is the midpoint of the axis. Half-angle in degrees."
  (list name (append (xyz centre) (xyz crown) (xyz axis) (list radius half-angle length))
        reflection "VAULT"))

(defun cap (name centre radius &key (half-angle 90) (crown '(0 0 1)) axis reflection)
  "Spherical cap. The centre is the centre of curvature."
  (let ((transverse (or axis (if (> (abs (first crown)) (abs (second crown)))
                                '(0 1 0) '(1 0 0)))))
    (list name (append (xyz centre) (xyz crown) (xyz transverse) (list radius half-angle))
          reflection "CAP")))

(defun material (law &key (cosines '(0 1/4 1/2 3/4 1)))
  "Sample (LAW incidence-cosine sample-rate) at these knots on compilation."
  (lambda (rate)
    (mapcar (lambda (mu) (cons mu (coerce (funcall law mu rate) 'list))) cosines)))

(defun scene (extent microphone sources &key faces (horizon-ms 50) t60 box diffraction pitch-mm)
  "VIEW without faces is free space. Only :BOX T creates implicit walls."
  (when (and box (or faces diffraction)) (error "BOX cannot contain faces or edges"))
  (unless (and sources (listp sources)) (error "Supply a list of MIST sources"))
  (list :extent (xyz extent) :mic microphone :sources sources :box box
        :faces (mapcar #'copy-list faces) :ms horizon-ms :t60 t60 :edges diffraction :pitch pitch-mm))

(defun set-material (scene name reflection)
  "Treat all faces with this name. Existing compiled transfers stay immutable."
  (let ((found nil))
    (dolist (face (getf scene :faces))
      (when (equal (first face) name)
        (setf (third face) reflection found t)))
    (unless found (error "Unknown MIST face ~S" name))
    scene))

(defun plan (scene rate pulse)
  (with-output-to-string (s)
    (flet ((row (tag values)
             (format s "~A ~A~%" tag (cl-user::%mist-numbers (coerce values 'vector)))))
      (row (if (getf scene :box) "BOX" "VIEW")
           (append (getf scene :extent) (list (getf scene :ms))))
      (row "MIC" (getf scene :mic))
      (when (getf scene :t60) (row "T60" (list (getf scene :t60))))
      (when (getf scene :pitch) (row "PITCH" (list (getf scene :pitch))))
      (when (getf scene :edges) (row "DIFFRACTION" '(1)))
      (dolist (p (getf scene :sources))
        (if pulse (row "PULSE" (append p (list 1 pulse))) (row "SOURCE" p)))
      (dolist (f (getf scene :faces))
        (if (fourth f) (row (fourth f) (second f))
            (row "FACE" (apply #'append (second f))))
        (let ((law (third f)))
          (when law
            (let ((rows (if (functionp law) (funcall law rate)
                            (list (cons 1 (coerce law 'list))))))
              (unless rows (error "Empty reflection law for ~S" (first f)))
              (dolist (r rows) (row "REFLECT" r)))))))))

(defun preview (scene &key (intervals 120))
  "Return a 48 kHz pulse scene to the interactive MIST block."
  (plan scene 48000 intervals))

(defun path-string (path)
  (namestring (merge-pathnames path)))

(defun wave-rate (path)
  (cl-user::%mist-rate (path-string path)))

(defun estimate (scene &key (rate 48000) cache (budget-ms 5000))
  "Probe the requested scene without changing the solve. ELAPSED-MS times the
probe. STATUS distinguishes measured and estimated SEARCH-MS. COMPLETED and
TOTAL count engine-specific work units. The relative standard error is a
sampling fraction. It gives no error bound. NIL means unavailable."
  (let ((data (cl-user::%mist-estimate (plan scene rate nil) rate
                                       (if cache (path-string cache) "") budget-ms)))
    (flet ((code (i choices)
             (or (find (aref data i) choices :test #'string-equal :key #'symbol-name)
                 (error "Unrecognized MIST estimate code ~S" (aref data i)))))
      (list :engine (code 0 '(:axial :general :box :curved :diffraction))
            :status (code 1 '(:cached :measured :estimated :unknown :limit))
            :elapsed-ms (aref data 2) :search-ms (aref data 3)
            :completed (aref data 4) :total (aref data 5)
            :relative-standard-error (aref data 6) :detail (aref data 7)))))

(defun compile-scene (scene &key (rate 48000) cache)
  "Freeze the scene at RATE. CACHE is an optional directory of reusable responses."
  (cl-user::%mist-compile (plan scene rate nil) rate (if cache (path-string cache) "")))

(defun info (bank)
  (list :key (aref bank 0) :rate (aref bank 1) :frames (aref bank 2)
        :sources (aref bank 3) :reused (= 1 (aref bank 4))))

(defun response (bank &key (source 0) (capsule :left))
  "Return a copy of the signed impulse response, including the fractional delay."
  (cl-user::%mist-response bank source (ecase capsule (:left "L") (:right "R"))))

(defun drive (input &key (channel 0) (gain 1))
  "One WAV channel or a unit impulse. Negative gain reverses polarity."
  (vector (if (eq input :impulse) "" (path-string input)) channel gain))

(defun sweep (bank output &key (start-hz 20))
  "Drive all sources with a 20 or 10 Hz start. Write both capsules offline."
  (let* ((file (path-string output))
         (result (cl-user::%mist-sweep bank file start-hz)))
    (list :file file :rate (getf (info bank) :rate) :frames (aref result 0)
          :peak (aref result 1) :lead-frames (aref result 2))))

(defun record (bank inputs output &key (capsule :stereo))
  "Write a float WAV. Select :left or :right for a single capsule without mixing."
  (let* ((signals (if (listp inputs) inputs (list inputs)))
         (drives (map 'vector (lambda (x)
                                (if (and (vectorp x) (not (stringp x))) x (drive x)))
                      signals))
         (file (path-string output))
         (mode (ecase capsule (:stereo "LR") (:left "L") (:right "R")))
         (result (cl-user::%mist-record bank drives file mode)))
    (list :file file :frames (aref result 0) :peak (aref result 1))))

(in-package :cl-user)
