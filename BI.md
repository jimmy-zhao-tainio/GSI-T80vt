# BI charts

From the repository root in T80 PowerShell, run `lisp .\samples\dashboard.lisp`. In Vi, use `:runtime dashboard`.

![Four synchronized charts showing West in fourth place in the source and third in the sorted target display](docs/images/dashboard.png)

The white status bar marks the active chart. Press **Page Down** to move from the trend to the targets. West is fourth in source order and third by August volume. Press **Right**. All four charts select Central. Click a row of the heatmap to pass control to it.

## Linked charts

The [dashboard](samples/dashboard.lisp) uses one cursor and four views. A chart can also run on its own. Evaluate this form in the Lisp editor or Vi with **F5**.

```lisp
(let ((picked (cursor "B"))
      (rows '((:id "A" :value 54 :target 60 :values (20 32 41 54))
              (:id "B" :value 43 :target 38 :values (36 29 44 43))
              (:id "C" :value 28 :target 30 :values (19 26 21 28)))))
  (bi-dashboard
    (list (bi :line rows :name "trend" :cursor picked)
          (bi :bullet (reverse rows) :name "target" :cursor picked))
    :columns 2))
```

`bi-dashboard` takes a list of live charts in row order. Give each chart a distinct `:name`. The default is two columns. Each chart can have its own data, sort order and cursor. Sharing the same cursor links selections by `:id`. A chart without the selected ID keeps its last selection.

## Gallery

Use `:runtime vi-bi` in Vi or `lisp .\samples\vi-bi.lisp` at the T80 prompt. **Page Up** and **Page Down** change charts. **Space** opens the index. Use the arrows and Space or click to choose. The gallery remembers the selection in each chart. After loading it in Vi, `:bi sankey` opens a specific chart.

The library is built in. `(bi-charts)` lists the available kinds. The [gallery file](samples/vi-bi.lisp) supplies the synthetic data, `(bi-example :sankey)`, `(bi-demo :waterfall)` and `(bi-gallery :bubble)`. Set `*bi-autostart*` to NIL before loading that file for its definitions alone.

## Supply rows

```lisp
(defparameter *counts*
  '((:id 1 :label "Join"   :values (14 20 12 26))
    (:id 2 :label "Filter" :values (22 12 17 20))
    (:id 3 :label "Lookup" :values (8  14 10 13))))

(bi :ribbon *counts* :title "Cases by revision"
    :columns '("R1" "R2" "R3" "R4") :band-width .35d0 :alpha .9d0)
```

Pass a nonempty list of property lists. Optional `:id` must be unique and defaults to the zero-based row index. Add `:label` for display. Weights default to 1 and must be positive. See `(bi-example :sankey)` for a complete example and substitute any chart name for its data.

| Chart | Fields and interpretation |
| --- | --- |
| bar, column, delta | Signed `:value` as a horizontal bar, vertical column or stem |
| bullet | `:value` and `:target` on a shared scale including zero |
| waterfall | Signed `:value` increments with a final total |
| grouped-column, stacked-column | `:values` by column. Grouped columns allow negative values. Stacked columns use nonnegative values. |
| line, strata | Equal-length `:values` on a shared scale, overlaid or offset vertically |
| small-multiples | One panel per row on a shared scale. Shading between the trace and its first value shows how far the series has moved. The dot marks the last value. |
| area, stream, ribbon | Nonnegative `:values` stacked from zero, centred, or ranked within each column |
| parallel-coordinates, braid | `:values` on independent column scales or ranked from highest to lowest |
| heatmap | `:values` by column. The light scale spans the entire table. |
| radar | At least three nonnegative `:values`. The outer polygon marks the largest observation across all rows. The inner polygon marks half that value. A brighter fill tracks the selected row. |
| scatter, bubble | Numeric `:x` and `:y`. Bubble area follows `:weight`. |
| histogram | One `:value` per observation. Equal-width bins use the ceiling of the square root of the row count, up to 48. A click selects the first observation in the bin. |
| box-plot | A nonempty list of observations in `:values`. Whiskers reach the minimum and maximum. Quartiles interpolate at (N−1)p. |
| beeswarm | Numeric `:value` and optional `:group` |
| dumbbell | `:values (before after)` with open and filled endpoints |
| pie, donut | Nonnegative `:value` per sector with a positive total |
| candlestick | `:open`, `:high`, `:low`, `:close`. An open body denotes a rise. |
| sankey, decomposition-tree | `:path` and `:weight`. Group by stage value or entire prefix. Trees accept up to six levels. |
| treemap, marimekko | Optional `:group` and `:weight` determine areas and group widths |
| fork, pair | `:a` and `:b` compared with EQUAL. Pair also uses `:x` and `:y` category keys. |
| slice | `:side :in` or `:side :out` and a list of keys in `:path` |
| carry, repeat | `:from` and `:to` in turns clockwise from the top. Carry ends after it starts and can cross 1 by up to one full turn from the start. |
| stack | Nonnegative `:from`, larger `:to` and nonnegative integer `:depth` |

Series and paths use equal-length lists with at least two entries. Use `:columns` for their labels and `:title` for a status line caption. `:alpha` scales fill opacity from 0 to 1. Lower it to follow individual ribbons through a crossing. `:band-width` sets the fraction of a column occupied by a ribbon or stacked column, strictly between 0 and 1. [Vector scope](LISP.md#vector-scope) draws at display resolution. Overlapping fills brighten where they cross. Strokes keep their peak intensity. The [frame budget](LISP.md#lifetime-and-limits) covers the whole dashboard.

## Selection

Use the arrows, wheel, **Home**, **End** or a click. **Page Up** and **Page Down** move dashboard focus. `:initial` is a zero-based row index. `:on-select` receives the original row on direct selection. A linked update redraws the other charts without calling their callbacks.

For headless operation, run the following from the repository root.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\dashboard.lisp pagedown right click,months,300,80
.\out\lisp\t80-lisp.exe --run .\samples\vi-bi.lisp right pagedown space -- ribbon
```

For sample-by-sample measurements, pinning and parametric curves, see [Graphs](GRAPH.md).
