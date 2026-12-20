;; SC-003. A first pass using stock T80 only. Supply 2..16 directories.
(defparameter *sc-rules*
  '(("try"      "call:(^|[.])Try[A-Z]")
    ("lookup"   "call:(^|[.])(ContainsKey|TryGetValue|GetOrAdd|GetValueOrDefault|ToLookup)$")
    ("compare"  "call:(^|[.])(Equals|Compare|CompareTo|SequenceEqual)$")
    ("validate" "call:(^|[.])(Validate|Check|Ensure|Verify)")
    ("parse"    "call:(^|[.])(Parse|TryParse|Read|Load|Deserialize)")
    ("write"    "call:(^|[.])(Write|Save|Publish|Serialize)")
    ("batch"    "declare:((Batch|Bulk)|[A-Za-z](Many|Range|Batch|Bulk))")
    ("throw"    "control:^throw$")))
(when *arguments*
  (let ((report (boundaries *arguments* *sc-rules*)))
    (observation-table report)))
