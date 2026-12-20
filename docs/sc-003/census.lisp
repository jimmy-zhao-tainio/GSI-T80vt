;; One pair of reports per root. No application names, error codes, or identifiers.
(dolist (path *arguments*)
  (flow-cuts path :at :fork :limit 200)
  (flow-cuts path :at :carry :limit 200))
(text "done")
