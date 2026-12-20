# Two oscillators

One oscillator holds at 12 Hz. The other sweeps from 12 to 18 Hz in
quarter-hertz steps. Both start at the crest.

```lisp
(let ((time (loop for i from 0 to 400 collect (/ i 400d0)))
      (sweep (loop for i from 0 to 24 collect (+ 12 (/ i 4)))))
  (flet ((wave (hz s) (cos (* 2 pi hz s))))
    (graph
      (loop for hz in sweep collect
        (loop for s in time collect
          (* .5d0 (+ (wave 12 s) (wave hz s)))))
      :x time :x-unit " s" :selected 12
      :names (loop for hz in sweep collect
               (format nil "~,2F Hz" (float hz))))))
```

## Cancellation

At 15 Hz the two oscillators drift apart by three cycles per second.
At half a second one is at a crest and the other at a trough. The sum
is zero. Move a single trace up or down and the null disappears.

At 18 Hz the oscillators have slipped three full cycles at the same
instant. Both are back at the crest.
