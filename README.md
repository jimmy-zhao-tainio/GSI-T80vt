# GSI-T80vt

The General Specific Instruments Type 80 is a programmable, monochrome computing environment for Windows.

It combines a Vi editor, Common Lisp and a collection of interactive instruments for static code analysis, numerical computation and data visualization.

## Vi

The editor supports modal editing, multiple buffers, split windows, registers, macros, command completion, file navigation and persistent command history.

![Vi editing its own manual, with Markdown source on the left and the rendered table on the right.](docs/images/editor.png)

Markdown documents can be displayed alongside their source, with changes reflected immediately in the rendered document.

Common Lisp extends the editor itself. Functions can operate on buffers, selections and windows, define new commands and introduce additional keyboard bindings during a running session.

### Live documents

A Markdown document can contain executable Lisp programs whose results appear directly within the document.

![Two oscillators in a live Markdown document. The selected trace shows the waves cancelling at half a second.](docs/images/live-document.png)

The example above examines the interference between two oscillators. The program, its explanation and the resulting interactive instrument occupy the same document.

The reader can inspect individual samples, change frequencies, modify the program and repeat the calculation.

[Editor manual](VI.md)

## Common Lisp

Each Type 80 window maintains a persistent Common Lisp image shared by the console, editor and interactive instruments.

Programs can be developed incrementally. Definitions, datasets and intermediate results remain available throughout the session.

```lisp
(defparameter *signal* '(12 17 9 23 14 19))

(graph *signal*)
```

The result is an interactive graph. The original data remains available for subsequent calculations.

```lisp
(graph (reverse *signal*))
```

The graphics library provides raster and vector drawing, coordinate transformations, sampled signals, interactive charts and network visualization.

### Numerical computation

The numerical library includes linear algebra, interpolation, differentiation and integration.

![Stacked diffraction patterns with the trace for a separation of five slit widths selected.](docs/images/slits.png)

The example above calculates the diffraction patterns produced by two slits at 48 different separation distances.

Individual traces can be selected, superimposed and measured against a common reference.

[Common Lisp](LISP.md) · [Numerical methods](MATH.md) · [Graphs](GRAPH.md)

## Static code analysis

The Type 80 includes a collection of instruments for examining the structure, relationships and evolution of source code.

Each instrument presents a different view of the source material. Observations remain connected to their underlying expressions, declarations and revisions, allowing the operator to move between an overview of a codebase and the individual lines responsible for a particular pattern.

### MATRIX — Structural correlation

![MATRIX comparing the branches for PIVOT and UNPIVOT at lines 303 and 306.](docs/images/correlator.png)

MATRIX compares source code across two dimensions. Each axis represents a sequence of source locations. The intensity of a point represents the degree of structural similarity between them.

When a source tree is compared with itself, the principal diagonal represents identical locations. Parallel streaks reveal recurring sequences, while larger rectangular structures indicate regions with extensive similarities.

The instrument can locate duplicated implementations, variations of common algorithms and small differences between otherwise similar passages.

The selected expressions above belong to two branches handling related operations. Their structural correlation is 70.8%.

### SPAN — Repeated decisions

![SPAN connecting repeated conditions, with the selected pair of expressions on the right.](docs/images/decisions.png)

SPAN identifies recurring conditions and decision structures across a codebase. Local variable and parameter names are normalized during comparison.

Each point represents a source location. Arcs connect occurrences of the same decision. Their horizontal extent indicates how far apart the occurrences are in source order.

Arcs above the centre connect occurrences with identical opening lines. Arcs below connect occurrences whose opening lines differ.

This makes it possible to locate independently maintained implementations of the same rule and examine whether they have diverged.

### FIELD — Dependency history

![FIELD tracking callers across nine revision comparisons, with 19 additions in the selected file.](docs/images/boundary-field.png)

FIELD follows the consumers of a declaration through Git history.

Each column represents a comparison between a revision and its parent. Horizontal bands represent relationships between callers and declarations.

A continuous band indicates that a relationship persists across the displayed revisions. Bands beginning or ending within a column indicate additions and removals.

The instrument reveals which consumers are affected when an implementation changes, and which remain undisturbed. Both observations are useful when evaluating the effectiveness of an abstraction.

### SPECTRUM — Distribution of changes

![SPECTRUM showing the distribution of calls within each file, with the call at line 303 and its declaration selected.](docs/images/boundary.png)

SPECTRUM presents the same historical observations as FIELD while preserving the relative position of each occurrence within its source file.

Within each revision, the horizontal position of a mark corresponds to its location in the file.

The example above contains 19 newly introduced calls. Fourteen are distributed between lines 26 and 112. The remaining five occupy a single sequence between lines 301 and 307.

This distinguishes changes distributed throughout an implementation from changes concentrated within a particular operation.

### SEMANTIC — Origin and reuse

![SEMANTIC connecting two earlier calls at lines 453 and 586 to a single call at line 301.](docs/images/semantic.png)

SEMANTIC examines the origin of operations introduced by a revision.

The centre represents newly introduced calls. Connections to the left identify corresponding operations in the previous revision. Connections to the right identify existing uses in files that were untouched by the change.

In the selected example, two previously separate calls converge on a single call in a newly introduced helper method.

The instrument helps distinguish newly introduced behavior from the relocation, consolidation and reuse of existing behavior.

### CARRY — State across enumeration

![CARRY tracing a parser and a builder across the enumeration at line 77 to their uses inside the loop.](docs/images/flow-ribbon.png)

CARRY identifies local variables initialized before an enumeration and referenced within its body.

The ribbon diagram follows each variable from left to right in source order. The highlighted column marks the enumeration boundary. Individual strands terminate at references to the variable.

Obtaining the next element of an enumerable can execute code supplied by the caller. State established before the enumeration may therefore have changed by the time the loop body executes.

In the example above, both a parser and a builder have been constructed before the first item is requested. The builder is subsequently used to establish a checkpoint, perform an operation and handle rollback.

This identifies a specific location at which to investigate reentrancy, shared state and assumptions about the lifetime of an object.

### FORK — Alternative execution paths

![FORK tracing five inputs through a hash join attempt and its nested-loop fallback.](docs/images/flow-sankey.png)

FORK identifies inputs shared by an early-return condition and the execution path that follows it.

The Sankey diagram connects each input to its references in the two regions. The width of each band represents the number of source references.

The example above examines a method that attempts a hash join before falling back to a nested-loop implementation. Five inputs are shared between the two paths.

Alternative implementations of the same operation are natural candidates for comparative testing. Differences in validation, error handling or interpretation of input values can produce different results for equivalent requests.

### PAIR — Behavioral comparison

![PAIR highlighting a trial in which one execution returned an empty result and the other reported a type mismatch.](docs/images/pair.png)

PAIR compares recorded outcomes from two implementations or two variations of an operation.

Each trace represents a single input. The left and right margins represent the corresponding outcomes. Traces terminating at different heights indicate disagreement.

The example above compares 49 pairs of join operations using the alternative paths identified by FORK. Sixteen produce different results.

The selected case compares the integer `1` with the string `'1'`. One execution returns an empty result. The other reports a type mismatch.

The instrument preserves the connection between each disagreement, its input and both recorded outcomes.

[Static code analysis manual](OBSERVATIONS.md) · [Structural Correlator](VI.md#structural-correlator)

## Automation

The Type 80 supports programmatic operation through persistent Lisp sessions, a command-line interface and an external shell interface.

Interactive instruments can receive programmatic input, allowing an investigation developed manually to be repeated automatically.

The Vi editor also integrates with Codex, providing access to editor operations and the running Lisp environment.

[Shell interface](LINK.md) · [Headless operation](LISP.md#operate-without-a-window) · [VS Code](vscode/README.md)

<a name="build-and-test"></a>

## Build

Windows x64, .NET 9 SDK and PowerShell.

```powershell
dotnet publish src/T80/T80.csproj -c Release -r win-x64 `
    --self-contained false -p:PublishSingleFile=true `
    -p:DebugType=none -o out

.\out\t80.exe -NoLink
```

## Charts and network visualization

The Type 80 charting library contains 36 chart types, including statistical distributions, time series, heatmaps, treemaps, Sankey diagrams and ribbon charts.

Multiple instruments can share a selection while presenting different projections of the same dataset.

The network instrument provides four complementary representations of a graph.

| View | Representation |
| --- | --- |
| FORCE | Force-directed spatial layout |
| FAN | Local connectivity and hub structure |
| BUNDLE | Connectivity within and between groups |
| HOPS | Graph distance and shortest paths |

The views share selection, grouping and network state. Each maintains its own camera.

The following demonstration contains **1,949 stations, 5,121 connections and 17 exchanges**, generated by a Common Lisp program.

```powershell
lisp .\samples\network.lisp
```

[Chart library](BI.md) · [Source code](samples/network.lisp) · [Network manual](LISP.md#live-networks) · [60 fps recording](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/07a5c4c0b631fa29ffbad371d67b3a38b4aef204/docs/images/network-views.webm)

<a href="https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/07a5c4c0b631fa29ffbad371d67b3a38b4aef204/docs/images/network-views.webm" title="Download the 60 fps WebM">
  <picture>
    <source media="(prefers-reduced-motion: no-preference)" type="image/avif" srcset="docs/images/network-views.avif">
    <img src="docs/images/network.png" alt="Selecting station 01.000 reveals its links across the network. HOPS traces a three-hop route from that station to 04.035.">
  </picture>
</a>
