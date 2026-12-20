# Monochrome charts in Type 80 Lisp

Load `:runtime vi-bi` in Vi. The gallery opens on a stream chart. Press **Space** and click a chart, or move with the arrows and press Space again. Page Up and Page Down cycle through the charts and preserve each selection. Inside a chart, use arrows, the wheel, Home, End or a click to select a row.

Use `:bi sankey` to jump straight to a chart. The library leaves any existing `:bi` binding alone. From the T80 prompt in the repository root, run `lisp .\samples\vi-bi.lisp`. In Lisp, use `(bi-charts)`, `(bi-gallery :bubble)` or a single `(bi-demo :waterfall)`. All gallery data is synthetic.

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
| stream, ribbon, stacked-column | Nonnegative `:values` in column order. Centered stack, ranked stack with crossings, or separate columns |
| line, small-multiples, strata | `:values` with a common scale, shown together, in panels or in offset rows |
| parallel-coordinates, braid | `:values` with independent axis scales or descending rank per column |
| sankey, decomposition-tree | `:path` list and `:weight`. Group by stage value or entire prefix. Trees support up to six levels |
| bubble | Numeric `:x` and `:y`, area proportional to `:weight` |
| treemap, marimekko | Optional `:group` and `:weight` determine tile areas and group widths |
| dumbbell | `:values (before after)` with open and filled endpoints |
| beeswarm | `:value` and optional `:group` |
| bar, waterfall, delta | Signed `:value` per row. Waterfall includes the total |
| fork, pair | `:a` and `:b` compared with EQUAL. Pair also uses `:x` and `:y` category keys |
| slice | `:side :in` or `:side :out` and a list of keys in `:path` |
| carry, repeat | `:from` and `:to` in turns clockwise from the top. Carry ends after it starts and can cross 1 by up to one full turn from the start |
| stack | Nonnegative `:from`, larger `:to` and nonnegative integer `:depth` |

Series and paths use equal-length lists with at least two entries. Use short labels and aggregate dense data before rendering. The 1040 × 416 plot abbreviates labels. White fills use `:alpha` from 0 to 1. Overlapping ribbons, flows and bubbles use source-over blending. The focused row is brighter. `:band-width` is the fraction of the column pitch, strictly between 0 and 1.

Set `:initial` to a zero-based index. Supply `:on-select` with a function taking the original row. For linked views, give each chart its own `:name` and share a `:cursor` initialized with a row ID. A live wrapper can direct keyboard events to just one chart.

For a headless check use `t80-lisp --run samples/vi-bi.lisp right pagedown space -- ribbon`. Set `*bi-autostart*` to NIL before loading to suppress the gallery.
