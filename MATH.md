# Numerical methods

At a T80 PowerShell prompt, enter `lisp`. At `CL>`, try

```lisp
(solve '((4 1) (2 3)) #(6 8))
```

The solution is approximately `#(1 2)`. Use **Up** to recall the equations and change a coefficient.

## A line at 169 Hz

Open [Spectrum.md](samples/Spectrum.md) in Vi. Search for `/spectrum-plot`, press **Enter**, then **F5**. Press **F6** to operate the display.

![The source and its live spectrum in Vi. A weak peak lies just to the right of the 143.3 Hz carrier.](docs/images/spectrum.png)

The recording is one second long. It contains a calibration tone at one thousandth of the carrier amplitude. Click near 169 Hz and trim the cursor with **Left** and **Right**. With the Hann window the tone reads about −60 dB. Press **W** twice. The rectangular window admits enough energy from the neighbouring carrier to cover the tone. The record in memory is unchanged.

| Control | Operation |
| --- | --- |
| **W** | Cycle through Hann, Blackman, rectangular and Hamming windows |
| **D** | Switch between peak amplitude and decibels relative to amplitude 1 |
| **Home**, **End** | Select the first or last displayed frequency |
| **P** | Pin a sample in the current trace and read frequency and amplitude differences |

`(spectrum-plot samples rate :window :hann :db t)` opens the [graph](GRAPH.md) at the strongest component. For long records it keeps both endpoints and the strongest bin in each interior band, up to 2,049 points in all. The cursor reports the frequency of the retained bin.

### Read the full spectrum

```lisp
(multiple-value-bind (amplitude hz)
    (spectrum #(0 1/4 0 -1/4 0 1/4 0 -1/4) 8)
  (let ((i (position (reduce #'max amplitude) amplitude)))
    (list (aref hz i) (aref amplitude i))))
```

This returns 2 Hz at amplitude 0.25. Supply at least two real samples and the sampling rate in Hz. `spectrum` defaults to a rectangular window and linear amplitude. It returns all `floor(N/2) + 1` bins. The windows are periodic. Amplitudes are divided by the sum of the window weights, then doubled except for DC and the Nyquist bin of even records. `:db t` uses 20 times the base-10 logarithm of amplitude with a −160 dB floor.

`(fft samples)` accepts real or complex values. Its forward transform uses a negative exponent and no scaling. `(ifft bins)` divides by N. Both return complex vectors in transform order, starting at DC.

## Grids and curves

```lisp
(let ((x (linspace 0 5 501)))
  (graph (interpolate #(0 1 3 4 5) #(0 9 10 2 0) x :method :pchip)
         :x x))
```

`linspace` includes both endpoints and accepts a count of two or more. Supply strictly increasing knots to `interpolate`. Queries may be a single coordinate or a sequence in any order inside the measured interval. The default method is `:linear`. The shape-preserving cubic method `:pchip` fits once for a whole vector of queries.

## Matrices and fits

```lisp
(let* ((x #(0 1 2 3 4))
       (y #(1 0 3 10 21))
       (p (polyfit x y 2)))
  (list p (polyval p 5)))
```

The coefficients are approximately `#(1 -3 2)` in ascending powers. The value at 5 is 36.

| Form | Result |
| --- | --- |
| `(matrix rows)` | A rank-two Lisp array. Read row i, column j with `(aref a i j)`, counting from zero. |
| `(matrix-rows a)` | A vector of row vectors for `graph` |
| `(transpose a)`, `(matmul a b)` | The transpose, or a product with another matrix or a column vector |
| `(determinant a)`, `(matrix-inverse a)` | Determinant or inverse of a square matrix |
| `(solve a b)` | The solution vector of a square system |
| `(least-squares a b)` | Coefficients for a design matrix with independent columns and one observation per row |
| `(linear-regression x y)` | Property list with `:intercept`, `:slope`, `:r2`, `:fitted` and `:residuals`. For constant Y, R² is `nil`. |
| `(polyfit x y degree)` | Least-squares polynomial up to degree 64. Use more samples than the degree and centre large X coordinates before fitting. |
| `(polyval coefficients x)` | Polynomial evaluated at one X or a sequence of X values |

Matrix inputs may be nested lists, vectors of rows or `#2A` arrays. Solves and polynomial fits use QR factorization with column scaling.

## Integration and motion

```lisp
(integrate #'sin 0 pi)
```

The result is approximately 2. Adaptive Simpson integration takes an absolute tolerance (`:tolerance 1d-9`) and a subdivision limit (`:max-depth 20`). It signals an error if refinement runs out before meeting the estimate.

```lisp
(multiple-value-bind (states time)
    (rk4 (lambda (seconds state)
           (declare (ignore seconds))
           (vector (aref state 1) (- (aref state 0))))
         #(1 0) 0 (* 4 pi) 512)
  (graph (matrix-rows (transpose states)) :x time
         :names '("Position" "Velocity") :x-unit " s"))
```

`(rk4 function initial start end steps)` integrates a scalar or vector state by fixed-step fourth-order Runge–Kutta. The function receives time and state and returns a derivative of the same shape. The two results are the states and times, including both endpoints.

## Execution

The Lisp image holds the data. A call passes a whole sequence to C# in the same worker. Math.NET Numerics supplies dense matrix operations, QR, splines and Fourier transforms. The C# integration loops invoke the supplied Lisp function directly. Pass a vector of points in one call to reuse a fitted curve.

Inputs are finite numbers converted to double precision. Vectors and matrices hold up to 1,048,576 elements per input or result. The RK4 budget includes every state component and time. The functions leave the supplied arrays intact.
