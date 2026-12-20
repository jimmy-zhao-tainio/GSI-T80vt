# A line at 169 Hz

A one-second recording contains a carrier at 143.3 Hz and a second
oscillator at 560 Hz with 31 Hz modulation. A calibration tone lies
60 dB below the first carrier.

```lisp
(let ((record
        (loop for i below 2048
              for a = (* 2 pi (/ i 2048d0))
              for fm = (+ (* 560 a) (* 7.5d0 (sin (* 31 a))))
              collect (+ (sin (* 143.3d0 a))
                         (* .001d0 (sin (* 169 a)))
                         (* .3d0 (sin fm))))))
  (spectrum-plot record 2048))
```

## Window

Select the small peak at 169 Hz. Press W once for Blackman and
again for a rectangular window. The carrier runs through a fraction
of a cycle at the end of the record. Its leakage now covers the tone.

Two more presses restore Hann. Press D to read peak amplitude.
The tone measures about 0.001.

## Spacing

In the group on the right, pin a peak with P and move to its
neighbour. The separation is 31 Hz.
