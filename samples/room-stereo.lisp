;;; Independent stereo bass management. All transfers share the same marker.
;;; The pair sweeps and the simultaneous half-level sweep are separate readings.
(in-package :studio)

(defun stereo-ir (path)
  (multiple-value-bind (ir rate) (cl-user::read-wave path)
    (unless (and (= rate 48000) (= 60000 (length ir))) (error "Expected a ROOM impulse at 48 kHz"))
    (room::resolve-ir ir)))

(defun stereo-sum (l r)
  (map 'vector (lambda (x y) (* .5d0 (+ x y))) l r))

(defun stereo-check-sum (traces)
  ;; A clock jump, a changed level or a routing change invalidates phase addition.
  (unless (and (= (length traces) 3)
               (every (lambda (h) (and (= 141 (length h)) (some (lambda (x) (> (abs x) 1d-12)) h))) traces))
    (error "Missing stereo response"))
  (let ((res (room::residual-db (stereo-sum (first traces) (second traces)) (third traces))))
    (unless (<= res -18d0) (error "Stereo sum disagrees (~,1F dB). Check timing, mutes and volume." res))
    res))

(defun stereo-lab (mains pairs &key original (rise 3) (corner 80) (boost 6))
  "MAINS = (L R) with both subs muted. PAIRS = (L R BOTH) with the sub EQ bypassed."
  (unless (and (= 2 (length mains)) (= 3 (length pairs))
               (or (not original) (= (length original) 3))
               (<= 0 rise 9) (<= 0 boost 6) (<= 40 corner 160))
    (error "Check stereo paths and correction limits"))
  (dolist (v (append mains pairs original))
    (unless (and (= 141 (length v)) (some (lambda (x) (> (abs x) 1d-12)) v))
      (error "Missing stereo response")))
  (when original (stereo-check-sum original))
  (let* ((subs (mapcar (lambda (pair main) (map 'vector #'- pair main)) pairs mains))
         (sites (loop for main in mains for sub in subs for pair in pairs for name in '("L" "R")
                      collect (room::measured name :fit main (list sub) pair nil)))
         (data (room:prepare sites :rise rise)))
    ;; With the wrong mute state, subtraction mostly recovers noise.
    (dolist (sub subs)
      (unless (> (room::db (sqrt (/ (loop for i from 0 to 40 sum (room::power (aref sub i))) 41)))
                 (- (getf data :reference-db) 20))
        (error "Very little sub output. Check the mutes and crossover.")))
    (list :mains mains :subs subs :pairs pairs :original original :target (getf data :target)
          :rise rise :corner corner :boost boost :closure (stereo-check-sum pairs))))

(defun stereo-read (p slots)
  (loop for slot in slots collect (stereo-ir (base p (stereo-file slot)))))

(defun stereo-survey (p corner rise boost)
  (stereo-lab (stereo-read p '(:main-l :main-r))
              (stereo-read p '(:pair-l :pair-r :pair-both))
              :original (stereo-read p '(:old-l :old-r :old-both))
              :corner corner :rise rise :boost boost))

(defun stereo-deviation (lab response)
  (map 'vector (lambda (x y) (- (room::db x) y)) response (getf lab :target)))

(defun stereo-rms (lab response)
  (sqrt (/ (loop for d across (stereo-deviation lab response) sum (* d d)) 141d0)))

(defun stereo-coefficients (v)
  (let ((f (aref v 1)) (g (aref v 2)) (q (aref v 3)))
    (cond ((equal "APF" (aref v 0)) (room::coefficients (list :ap f q)))
          ((equal "PK" (aref v 0)) (pulse:bell 48000 f g q))
          (t (error "Unknown output section")))))

(defun stereo-cascade (bank &optional skip-phase)
  (room::cascade (make-array 141 :initial-element 1d0) (loop for v across bank
                           unless (and skip-phase (equal (aref v 0) "APF"))
                             collect (stereo-coefficients v))))

(defun stereo-predict (lab filters)
  (let ((lr (loop for main in (getf lab :mains) for sub in (getf lab :subs) for h in filters
                  collect (map 'vector (lambda (m s k) (+ m (* s k))) main sub h))))
    (append lr (list (stereo-sum (first lr) (second lr))))))

(defun stereo-plan (lab banks)
  (let* ((filters (loop for bank across banks collect (stereo-cascade bank)))
         (peq (loop for bank across banks collect (stereo-cascade bank t))))
    (list :banks banks :filters filters :plan (stereo-predict lab filters)
          :peq (stereo-predict lab peq))))

(defun stereo-start (corner boost phase)
  ;; Starting points only. The numerical search moves all sections, then
  ;; quantizes the settings and checks the cascade between the measurement bins.
  (let ((cuts (loop for (hz db q) in '((35 -2 5) (45 -5 5) (60 -4 5) (78 -3 6) (130 -3 7) (155 -3 5))
                    collect (vector "PK" hz db q))))
    (coerce
      (append cuts
        (when (plusp boost)
          (list (vector "PK" 25 (min boost 2) 1)
                (vector "PK" (min 160 (round (* 1.25d0 corner))) (min boost 4) 3)
                (vector "PK" (min 160 (round (* 1.56d0 corner))) (min boost 3) 4)))
        (when phase
          (list (vector "APF" (min 160 (round (* corner (if (eq phase :high) 1.1d0 .625d0))))
                        0 (if (eq phase :high) 3.5d0 2.5d0)))))
      'vector)))

(defun stereo-fit (lab &key (weight 1.9d0) (phase t))
  "Try level correction alone and both orientations of phase rotation."
  (let* ((corner (getf lab :corner)) (boost (getf lab :boost))
         (m (getf lab :mains)) (s (getf lab :subs))
         (best nil))
    (dolist (orientation (if phase '((nil nil) (:high :low) (:low :high)) '((nil nil))))
      (let ((trial (cl-user::%room-stereo-refine
                    (first m) (first s) (second m) (second s) (getf lab :target)
                    (stereo-start corner boost (first orientation))
                    (stereo-start corner boost (second orientation)) boost weight corner)))
        (when (or (null best) (< (aref trial 2) (aref best 2))) (setf best trial))))
    (stereo-plan lab (vector (aref best 0) (aref best 1)))))

(defun stereo-input-order (p banks)
  ;; This permutation is its own inverse. Never infer USB order from labels.
  (if (= (getf (first (mains p)) :input) 1) banks (vector (aref banks 1) (aref banks 0))))

(defun stereo-map (p info left)
  (loop for i in (list left (- 3 left)) for main in (mains p) for sub in (subs p)
        for row = (aref info (1- i))
        do (setf (getf main :input) i (getf main :out) (aref row 0)
                 (getf sub :out) (aref row 1)
                 (getf main :name) (short (aref row 2) 28)
                 (getf sub :name) (short (aref row 3) 28)))
  (check-map p))

(defun stereo-corner (info)
  (round (+ (aref (aref info 0) 7) (aref (aref info 1) 7)) 2))

(defun stereo-settings (p plan)
  (let ((v (stereo-input-order p (getf plan :banks))))
    (cl-user::%room-flex-write (base p "original.xml") (base p "correction.xml")
                               (aref v 0) (aref v 1))))

(defun stereo-check-id (p file)
  (cl-user::%room-flex-identity (base p file)))

(defun stereo-receipt (p file data)
  ;; Read only ordinary text. No reader evaluation in measurement folders.
  (if (probe-file (base p file))
      (unless (equal data (lines (base p file))) (error "Survey changed. Check ~A" file))
      (write-lines (base p file) data)))

(defun stereo-stamp (p)
  (mapcar (lambda (file) (stereo-check-id p file)) '("original.xml" "bypass.xml" "room.txt")))

(defun stereo-lock-source (p)
  ;; A failed first take can leave a provisional receipt. Until a session
  ;; starts, only its room.txt hash may follow changes on the Sound page.
  (let* ((name "stereo/source.txt") (path (base p name)) (stamp (stereo-stamp p))
         (old (and (probe-file path) (lines path))))
    (if (and (= (length old) 3) (equal (subseq old 0 2) (subseq stamp 0 2))
             (not (equal old stamp)) (not (probe-file (base p "session.txt")))
             (notany (lambda (slot) (probe-file (base p (stereo-file slot)))) *stereo-slots*))
        (write-lines path stamp :supersede)
        (stereo-receipt p name stamp))))

(defun stereo-record (p)
  (append (stereo-stamp p)
          (loop for slot in '(:old-l :old-r :old-both :main-l :main-r :pair-l :pair-r :pair-both)
                collect (stereo-check-id p (stereo-file slot)))))

(defun stereo-commit (p plan rise boost)
  (let ((id (stereo-record p)))
    (stereo-settings p plan)
    (let ((data (append (list (princ-to-string rise) (princ-to-string boost)
                              (stereo-check-id p "correction.xml")) id)))
      (stereo-receipt p "stereo/plan.txt" data))))

(defun stereo-reopen (p info)
  (let* ((data (lines (base p "stereo/plan.txt")))
         (rise (integer-field (first data) 0 9)) (boost (integer-field (second data) 0 6)))
    (unless (and (equal (third data) (stereo-check-id p "correction.xml"))
                 (equal (nthcdr 3 data) (stereo-record p)))
      (error "The calibration, preset or measurements changed"))
    (let* ((lab (stereo-survey p (stereo-corner info) rise boost))
           (filters (cl-user::%room-flex-banks (base p "correction.xml"))))
      (values lab (stereo-plan lab (stereo-input-order p filters))))))

(in-package :cl-user)
