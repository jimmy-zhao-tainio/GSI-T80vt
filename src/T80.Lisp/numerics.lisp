(in-package :cl-user)

(defun matrix (rows) (%matrix rows))
(defun matrix-rows (a) (%matrix-rows a))
(defun transpose (a) (%transpose a))
(defun matmul (a b) (%matmul a b))
(defun determinant (a) (%determinant a))
(defun matrix-inverse (a) (%matrix-inverse a))
(defun solve (a b) (%solve a b))
(defun least-squares (a b) (%least-squares a b))
(defun polyfit (x y degree) (%polyfit x y degree))
(defun polyval (coefficients x) (%polyval coefficients x))

(defun linear-regression (x y)
  "Fit Y = intercept + slope X. R2 is NIL for constant Y."
  (let ((fit (%linear-regression x y)))
    (list :intercept (aref fit 0) :slope (aref fit 1) :r2 (aref fit 2)
          :fitted (aref fit 3) :residuals (aref fit 4))))

(defun read-wave (path)
  "Read a mono PCM or floating-point WAV. Return samples and rate in Hz."
  (let ((pair (%read-wave (namestring (merge-pathnames path)))))
    (values (aref pair 1) (aref pair 0))))

(defun convolve (x h) (%convolve x h))

(defun biquad (samples coefficients)
  "Filter from rest. Coefficients are b0 b1 b2 a1 a2 with positive feedback."
  (%biquad samples coefficients))

(defun signal-stats (samples &key (start 0) (end (length samples)))
  "Energy, absolute peak and its first sample index in [START,END)."
  (let ((v (%signal-stats samples start end)))
    (values (aref v 0) (aref v 1) (aref v 2))))

(defun fft (samples) (%fft samples 0))
(defun ifft (bins) (%fft bins 1))

(defun spectrum (samples rate &key (window :rectangular) db)
  "One-sided peak amplitudes and frequencies. RATE is in samples per second."
  (let ((pair (%spectrum samples rate (string-upcase (string window)) (if db 1 0) 0)))
    (values (aref pair 0) (aref pair 1))))

(defun spectrum-plot (samples rate &key (window :hann) (db t))
  "Inspect a one-sided spectrum. W cycles the window, D switches units."
  (let ((record (copy-seq samples)) (chart nil) (frequency nil))
    (labels ((refresh ()
               (let* ((pair (%spectrum record rate (string-upcase (string window)) (if db 1 0) 1))
                      (amplitude (aref pair 0)) (hz (aref pair 1))
                      (at (if frequency (graph-nearest hz frequency)
                              (position (reduce #'max amplitude) amplitude))))
                 (setf frequency (aref hz at)
                       chart (graph amplitude :x hz :x-unit " Hz" :y-unit (if db " dB" "")
                                    :name "spectrum" :names (list (string-upcase (string window)))
                                    :sample at
                                    :on-select (lambda (row index x y)
                                                 (declare (ignore row index y))
                                                 (setf frequency x))))))
             (receive (key x y part)
               (case key
                 (:w (setf window (case window (:hann :blackman) (:blackman :rectangular)
                                    (:rectangular :hamming) (otherwise :hann)))
                     (refresh))
                 (:d (setf db (not db)) (refresh))
                 (otherwise (operate chart key x y part)))))
      (refresh)
      (live (lambda () chart) #'receive))))
