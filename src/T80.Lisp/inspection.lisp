(in-package :cl-user)

(defun capture (id)
  "Refer to a PowerShell table captured in this T80 window."
  (%capture id))

(defun data-table (fields rows)
  "Make a table from a list of field names and a list of equally wide rows."
  (%data-table fields rows))

(defun data-fields (table)
  "Return the column names in their original order."
  (%data-fields table))

(defun data-rows (table)
  "Return fresh lists of values in capture order. NIL means missing."
  (%data-rows table))

(defun data-column (table name)
  "Return one column in capture order, including missing values."
  (%data-column table name))

(defun inspect-data (table &key group sum column sort (descending t)
                                (filter "") (view :table) (row 1) (inside 0) detail)
  "Open an interactive table or treemap. ROW and INSIDE address original rows."
  (%inspect-data table group sum column sort (if descending 1 0) filter
                 (ecase view (:table 0) (:treemap 1)) row inside (if detail 1 0)))
