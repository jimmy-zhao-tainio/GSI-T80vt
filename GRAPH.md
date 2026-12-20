# Graphs

`graph` is part of the T80 Common Lisp image. Evaluate a form with **F5** in Vi or the Lisp editor. The resulting instrument lives in the transcript.

```lisp
(graph '((12 15 18 17 21 24)
         (12 14 19 16 21 23))
       :x #(0 1 2 4 8 16) :x-unit "s" :y-unit "mV"
       :names '("A" "B") :sample 2)
```

At two seconds A reads 18 mV. Press **P**, then **Down**. The second receiver reads 19 mV at the same instant. Press **Right**. The reference stays on A at two seconds. The difference is now +2 s and −2 mV.

## Waterfall

From the repository root in T80 PowerShell, run `lisp .\samples\slits.lisp`.

![Stacked diffraction curves with the trace for five slit widths selected.](docs/images/slits.png)

The [program](samples/slits.lisp) varies the centre spacing of two slits from one to 6.875 slit widths. The horizontal coordinate is slit width times the sine of the viewing angle, divided by wavelength. The reading is intensity relative to the central maximum.

Click a tick at the left to choose a spacing. The selected trace stays visible where another peak would cover it. Press **Space** to put all 48 traces on one baseline. The cursor stays at the same sample.

## Scatter

Run `lisp .\samples\rotor.lisp`.

![One orbit of the kicked rotor marked in white across six islands.](docs/images/rotor.png)

The [rotor](samples/rotor.lisp) receives 1,024 kicks from each of 100 starting angles. Each point gives angle and momentum after one kick. The six bright loops belong to one orbit. Press **Space** to isolate it. Step through successive kicks with **Right**. Restore the other orbits and click a point in the outer band.

## Operation

| Input | Effect |
| --- | --- |
| **Left**, **Right** | Move one sample in acquisition order. |
| **Home**, **End** | Select the first or last sample. |
| **Up**, **Down**, wheel | Change series at the same sample index. |
| **P** | Pin the current point or clear the pin. The differences are current minus pinned. |
| **Space** | Switch waterfall and overlay, or isolate and restore a scatter series or path. |
| Click a trace | Select the nearest X sample and then the closest trace there. Click the bottom scale to retain the series. |
| Click a point on a scatter plot or path | Select the closest displayed sample in the plane. |

## Calling convention

The [library](src/T80.Lisp/graph.lisp) takes a list or vector of real numbers, or a sequence of equally long series. A trace needs two samples. A scatter series can contain a single point.

| Argument | Meaning |
| --- | --- |
| `:x` | Shared sample positions, strictly increasing for traces. Defaults to zero-based indices. Scatter and path also accept one X sequence per series. |
| `:view` | `:overlay` draws on a common scale. `:waterfall` offsets successive traces towards the front. `:scatter` draws individual points. `:path` connects points in acquisition order, allowing X to reverse. The default is overlay through five series and waterfall thereafter. |
| `:names` | One label per series. |
| `:name` | Scope name for click events and default series label. Defaults to `"graph"`. |
| `:x-unit`, `:y-unit` | Suffixes for readings and differences. |
| `:selected`, `:sample` | Initial zero-based series and sample indices. Defaults to the first series and the middle sample. Status positions count from one. |
| `:on-select` | Function of four arguments, series index, sample index, original X and original Y. Called when selection changes. |

The result accepts [instrument operations](LISP.md#instruments-as-values). For example, collect a reading without a window.

```lisp
(let* ((picked (cursor nil))
       (g (graph #(4 9 16) :x #(2 3 4)
                 :on-select (lambda (i j x y)
                              (setf (cursor-value picked) (list i j x y))))))
  (operate g :end)
  (cursor-value picked))  ; (0 2 4 16)
```

From an external PowerShell session, replay a measurement through the worker.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\slits.lisp p down space right
```

The graph retains the background geometry while the cursor moves. The selected series and markers are separate layers. A waterfall clips rear segments against the nearest visible envelope at the sample positions. The [vector scope budget](LISP.md#lifetime-and-limits) includes the highlighted series.
