(defpackage :t80-listen
  (:nicknames :ear)
  (:use :cl)
  (:shadow :listen)
  (:export :listen :infer-sweep :samples :sample-count :rate :low-hz :high-hz :bandpass))

(in-package :t80-listen)

(defun listen (&key (size 4096) (gain 0) (range 90) (speed 1) harmonics)
  "Set the FFT length, display gain and range in dB, playback speed and harmonic markers."
  (unless (member size '(512 1024 2048 4096 8192 16384))
    (error "Expected a power of two from 512 to 16384"))
  (unless (<= -60 gain 60) (error "Expected gain from -60 to 60 dB"))
  (unless (<= 24 range 120) (error "Expected range from 24 to 120 dB"))
  (unless (member speed '(1/2 1 2) :test #'=) (error "Expected speed 1/2, 1 or 2"))
  (cl-user::%listen-plan size gain range speed (if harmonics 1 0)))

(defun infer-sweep (path &key bins)
  "Fit the first capsule of a LISTEN sweep WAV offline. Unavailable numbers are NIL."
  (let ((fit (cl-user::%listen-infer-sweep (namestring (merge-pathnames path)) (if bins 1 0))))
    (list :verdict (if (= (aref fit 0) 1) :conclusive :inconclusive)
          :reason (aref fit 1) :direct (aref fit 2) :delay-ms (aref fit 3)
          :residual-db (aref fit 4) :bins (aref fit 6)
          :modes (loop for m across (aref fit 5)
                       collect (list :hz (aref m 0) :alpha (aref m 1)
                                     :amplitude (aref m 2) :phase-rad (aref m 3)
                                     :tau-ms (aref m 4) :db-per-second (aref m 5)
                                     :t60-ms (aref m 6) :hz-spread (aref m 7)
                                     :alpha-spread (aref m 8))))))

(defun samples (&key (start 0) end)
  "Copy the unfiltered mono selection from START up to but excluding END."
  (cl-user::%listen-samples start end))

(defun sample-count () (cl-user::%listen-count))
(defun rate () (cl-user::%listen-rate))
(defun low-hz () (cl-user::%listen-low))
(defun high-hz () (cl-user::%listen-high))

(defun bandpass (samples low high)
  "Keep Fourier bins between LOW and HIGH Hz, inclusive, at the selected sample rate."
  (cl-user::%listen-bandpass samples low high))

(in-package :cl-user)
