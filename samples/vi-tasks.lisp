;; Load with :runtime vi-tasks, then run :tasks in a Markdown buffer.
;; ]t and [t visit unfinished tasks. Try 3]t. Toggle the current line with gt.
;; The status counts completed tasks out of all tasks.

(defun vi-task-marker (text start end)
  (let* ((space '(#\Space #\Tab))
         (i (position-if-not (lambda (c) (member c space)) text :start start :end end)))
    (when (and i (<= (+ i 5) end)
               (string= "- [" text :start2 i :end2 (+ i 3))
               (find (char text (+ i 3)) " xX")
               (char= (char text (+ i 4)) #\])
               (or (= (+ i 5) end) (member (char text (+ i 5)) space)))
      (+ i 3))))

(defun vi-task-jump (pending here forward)
  ;; Pushing during the scan collected the markers in reverse order.
  (cond ((null pending) (vi-message "No unfinished tasks"))
        ((and (null (cdr pending)) (eql here (car pending)))
         (vi-message "Only this task remains"))
        (t (let* ((items (if forward (nreverse pending) pending))
                  (origin (or here (vi-point)))
                  (first (position-if (lambda (p) (if forward (> p origin) (< p origin))) items))
                  (index (+ (or first 0) (1- (vi-count)))))
             (vi-goto (nth (mod index (length items)) items))))))

(defun vi-tasks (&optional action)
  (let ((text (vi-buffer-string)) (point (vi-point))
        (start 0) (done 0) (total 0) pending here)
    (loop while (< start (length text)) do
      (let* ((end (or (position #\Newline text :start start) (length text)))
             (mark (vi-task-marker text start end)))
        (when mark
          (incf total)
          (when (<= start point end) (setf here mark))
          (if (char= (char text mark) #\Space) (push mark pending) (incf done)))
        (setf start (1+ end))))
    (cond ((zerop total) (vi-message "No tasks"))
          ((eq action :toggle)
           (if here
               (let ((open (char= (char text here) #\Space)))
                 (vi-replace here (1+ here) (if open "x" " "))
                 (vi-goto point)
                 (incf done (if open 1 -1)))
               (vi-message "No task on this line")))
          (action (vi-task-jump pending here (eq action :next))))
    (vi-status (format nil "TODO ~D/~D" done total))))

(vi-command "tasks" (vi-interactive #'vi-tasks))
(vi-command "next-task" (vi-interactive (lambda () (vi-tasks :next))))
(vi-command "previous-task" (vi-interactive (lambda () (vi-tasks :previous))))
(vi-command "task" (vi-interactive (lambda () (vi-tasks :toggle))))
(vi-bind "]t" (vi-command "next-task"))
(vi-bind "[t" (vi-command "previous-task"))
(vi-bind "gt" (vi-command "task"))
