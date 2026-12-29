# T80vt

T80vt is a programmable, monochrome computing environment for Windows.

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

Each T80vt window maintains a persistent Common Lisp image shared by the console, editor and interactive instruments.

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

T80vt includes a collection of instruments for examining the structure, relationships and evolution of source code.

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

### COUPLING — Files that change together

![COUPLING showing five joint edits to the script navigator and the extractor in the last seven of 30 commits.](docs/images/coupling.png)

COUPLING measures how often changes to a selected file coincide with edits to files outside its directory tree.

Each column represents a commit affecting the directory tree, with the oldest on the left. The top row marks edits to the selected file. Each row below tracks a file outside the tree. A bright dot marks a joint edit. A grey dot marks an edit to that file while the selected file remained unchanged.

In the example above, the extractor changed in five of the eight commits that touched the script navigator and in none of the other 22. All five joint edits occurred in the last seven commits.

The distribution of joint edits over time helps distinguish a recurring pattern from a brief period of coordinated work.

### FIELD — Dependency history

![FIELD tracking callers across nine revision comparisons, with 19 additions in the selected file.](docs/images/boundary-field.png)

FIELD follows the consumers of a declaration through Git history. The highlighted row tracks calls from a script extractor to the navigator class.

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

The ribbon diagram follows each variable from left to right in source order. The highlighted column marks the start of the loop. Each strand ends at a reference to the variable in the loop body.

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

Each row in the upper panel represents a distinct pair of outcomes. The marks show which trials produced that pair, in input order. The lower panel lists the inputs and both results for each trial.

The example above compares the two join implementations identified by FORK. In 16 of 49 trials, the hash join returned no rows while the nested loop reported a type mismatch.

All 16 disagreements involved an integer and a string. The highlighted trial compares `1` with `'1'`.

[Static code analysis manual](OBSERVATIONS.md) · [Structural Correlator](VI.md#structural-correlator)

## Charts and network visualization

The T80vt charting library contains 36 chart types, including statistical distributions, time series, heatmaps, treemaps, Sankey diagrams and ribbon charts.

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

## Applications

### Room correction

ROOM calculates correction settings for independently driven subwoofers from measurements at the listening position.

![ROOM showing the individual loudspeaker responses, proposed corrections and combined response in a simulated room.](docs/images/room-paths.png)

In the simulation above, the largest gain increase applied to either subwoofer at 106 Hz is 1.05 dB. Reduced cancellation raises the combined level by 9.50 dB.

On a miniDSP Flex HT, `room -Flex` fits both subwoofers together and checks the result with a fresh sweep. The mains and the crossover remain fixed.

![ROOM comparing measured and predicted bass decay at the listening position. The lower trace shows the frequencies still present 80 to 300 ms after the peak.](docs/images/room-decay.png)

At the listening position, the ratio of late to early bass energy was −16.5 dB with the subwoofer EQ bypassed. ROOM predicted −23.3 dB after correction. The microphone measured −23.0 dB.

[Room correction](ROOM.md) · [Measurement setup](SETUP.md) · [System sweep](TERMINAL.md#system-response) · [Flex HT survey](FLEX.md) · [Simulation](samples/room-replay.lisp)

### Acoustic field simulation

The `mist -Scene Pulse` command emits a single 2.5 ms pulse in a simulated rigid chamber. A stereo microphone sits 5 cm to the right of center.

<picture>
  <source media="(prefers-reduced-motion: no-preference)" type="image/avif" srcset="docs/images/mist-stereo.avif">
  <img src="docs/images/mist-stereo.png" alt="A spherical wave expands from a single source and reflects off the chamber walls. Three traces follow the left capsule, the right capsule and their mono mix.">
</picture>

The wave reaches the left capsule 0.365 ms before the right. The first reflections arrive after the source has fallen silent. The lower trace is the mono mix.

[Stereo microphone](TERMINAL.md#stereo-mist) · [Acoustic model](src/T80/Acoustics/StudioField.cs)

In an offline experiment, the same source says “Hello, I’m Astra.” The microphone stays in place. Each path loses 60 dB in 1.2 seconds of travel.

https://github.com/user-attachments/assets/c3225e2c-4d71-4ea5-9e64-30b3ddd3d024

132,981,313 acoustic paths to say three words.

[Dry.mp3](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/dedfc3b5fe87ef5abc4b934090ac302efff21738/docs/audio/Dry.mp3) · [Moderate.mp3](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/dedfc3b5fe87ef5abc4b934090ac302efff21738/docs/audio/Moderate.mp3) · [Download MP4](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/dedfc3b5fe87ef5abc4b934090ac302efff21738/docs/images/mist-voice.mp4) · [Recording notes](TERMINAL.md#voice-recording) · [Stereo recording code](docs/mist-voice/)

The animation below shows 40 ms of “Hello” at 1/400 speed.

<picture>
  <source media="(prefers-reduced-motion: no-preference)" type="image/avif" srcset="docs/images/mist-voice.avif">
  <img src="docs/images/mist-voice.png" alt="Forty milliseconds of the first vowel in Hello, slowed 400 times. The wavefronts cross the microphone and overlap with their reflections.">
</picture>

In *Empty Room*, the same sentence is recorded twice. The second take shifts the source away from the quarter points and moves both microphones below half height.

[Original placement](docs/images/mist-empty-room-original.mp4) · [Asymmetric placement](docs/images/mist-empty-room.mp4) · [Chamber modes](TERMINAL.md#empty-room)

### Connected rooms

`mist -Scene Geometry` sends a pulse through a 1.4 m doorway. The source and microphone are in separate rooms. This offline rendering adds diffraction at the angled corners, shelf, screen and doorway to the live instrument’s specular field.

![At 14.792 ms the pulse has reached both microphone capsules. The horizontal section shows the wavefronts curving into the shadows of the door jambs.](docs/images/mist-geometry.png)

Press **F6**, change `(span 1400)` to `(span 0)` and press **F5**. The door closes. Both microphone traces go flat.

[Geometry program](samples/mist-geometry.lisp) · [Controls and acoustic model](TERMINAL.md#finite-surfaces)

The diffraction study takes the same horizontal section through the receiving room. In the middle panel a diagonal runs from the lower jamb into the room. It disappears when the calculation includes sound that bends around the screen and then around the jamb.

[![The receiving room at 14.792 ms. Specular propagation, diffraction at one edge, and successive diffraction at two edges, at equal gain.](docs/images/mist-doorway.png)](docs/mist-doorway/)

[Download the interactive comparison](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/main/docs/images/mist-doorway.html) · [Experiment and measurements](docs/mist-doorway/)

### Weather

The `weather` command displays global wind, temperature and atmospheric pressure alongside an hourly forecast for the selected location.

![Sea-level pressure over the North Atlantic and the hourly forecast for Reykjavík.](docs/images/weather.png)

The globe and the local forecast share a time cursor.

[Weather manual](TERMINAL.md#weather) · [Source code](src/T80.Lisp/weather.lisp) · [NOAA GFS](https://registry.opendata.aws/noaa-gfs-bdp-pds/) · [Open-Meteo](https://open-meteo.com/)

## Automation

T80vt supports programmatic operation through persistent Lisp sessions, a command-line interface and an external shell interface.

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
