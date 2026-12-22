# Common Lisp on the Type 80

Lisp has a persistent image per terminal window. PowerShell keeps its own process and prompt. Both can put working instruments in the same transcript.

**Run trusted code only.** Lisp has your account's access to the machine, including .NET, files and the network. The worker process gives the window a way to interrupt or discard a computation. It provides no security boundary. Review generated source before evaluating it. The Lisp reader itself can execute code such as `#.` during evaluation.

The [modal editor](VI.md) uses this same image. Evaluate a `vi-bind` or `vi-command` form here to change its behavior while it runs. The shortcuts below describe the Ctrl+Shift+L editor.

Wrap a zero-argument function in [`vi-interactive`](VI.md#interactive-lisp-commands) to give it access to the active Vi buffer, cursor, selection, edits and status line when invoked from Vi. The [checklist extension](samples/vi-tasks.lisp) is a working example.

See [Monochrome charts](BI.md) for the 36-chart Lisp gallery and the row formats accepted by `bi`.

## Console

At the T80 PowerShell prompt, type `lisp` and press **Enter**. At `CL>`, paste both lines and press **Enter** once.

```lisp
(defparameter *signal* '(12 17 9 23 14 19))
(graph *signal*)
```

The first line names six readings. The second plots them. Press **Home** to read 12, then **Right** to read 17. Press **q** to leave the graph in the transcript. The readings are still in memory. At `CL>`, try the same sweep backwards.

```lisp
(graph (reverse *signal*))
```

Press **q**, then **Esc** at `CL>` to return to PowerShell. Definitions stay in the window's Lisp image. The [graph controls](GRAPH.md#operation) work in either plot.

**Alt+V** at a waiting PowerShell prompt opens `CL>` with the clipboard ready to edit. Any PowerShell draft stays in place. Ordinary paste goes to the current prompt. Both ways into Lisp use the shell's current filesystem directory for relative pathnames.

| Input at `CL>` | Operation |
| --- | --- |
| **Enter** | Evaluate the input. Continue on the next line if a form is still open. |
| **Shift+Enter**, **Ctrl+Enter** | Insert a line break, or submit the input directly to the Lisp reader. |
| **Up**, **Down** | Move through the input. At the first or last line, recall an earlier or later submission. |
| **Ctrl+C** | Copy a selection, clear the draft or interrupt a running form. |
| **Esc** | Discard the draft and return to PowerShell when idle. |

## Running files

Run these from the project directory after [publishing](README.md#build-and-test).

```powershell
.\out\t80.exe -Lisp
.\out\t80.exe -Lisp .\out\samples\keys.lisp
.\out\t80.exe -Run .\out\samples\orbit.lisp
```

`-Lisp` opens an editor. The optional file is loaded as text. `-Run` explicitly evaluates a file and displays its result.

At a T80 PowerShell prompt, `lisp path` runs a file in the current window’s Lisp image.

```powershell
lisp .\samples\scope.lisp
```

Supply one literal path. Relative paths start in the shell's working directory. If another command already owns `lisp`, use `Invoke-T80Lisp`. Press F6 on the instrument to edit its source. Save any changes in the Lisp editor before running another file.

Clicking a file in a listing puts a `view` command at the prompt. Neither `view` nor dropping a file evaluates Lisp.

Ctrl+Shift+L opens the editor from the regular prompt. Opening the Lisp editor, entering `CL>` or opening a `.lisp`, `.lsp` or `.cl` file in Vi starts the window's Lisp worker. It prepares the compiler while idle. Opening a file never evaluates its contents. Plain PowerShell sessions pay no Lisp startup cost.

Use `(beside-source "data.txt")` to resolve a path relative to the source file's directory.

In a blank editor paste the following and press F5.

```lisp
(defun square (n) (* n n))

(let ((c (cursor 7)))
  (row
    (live (lambda () (text (cursor-value c))))
    (live (lambda () (text (square (cursor-value c))))
          (lambda (key x y part)
            (declare (ignore x y part))
            (case key
              (:left  (decf (cursor-value c)))
              (:right (incf (cursor-value c))))))))
```

Right changes the two panels from 7 and 49 to 8 and 64. The form that constructed them has returned. Both closures still have the same cursor.

Press F6. Change the body of `square` to `(* n n n)`. With the caret anywhere inside that definition and no selection, press Shift+Enter. F6 takes you back to the original instrument, now showing 8 and 512. F5 in the **editor** would replace the instrument in place and restart the counter at 7. A callback that calls a named function sees its new definition. A saved function object such as `#'square` keeps the definition it captured.

## Source and results

In Vi, [live Markdown documents](VI.md#live-documents) use this same image. In a fenced Lisp block, **F5** places the result in the preview and **F6** gives the instrument keyboard focus.

The following keys apply to the dedicated Lisp editor.

| Keys | In the editor |
| --- | --- |
| Ctrl+Enter | Evaluate the selection or the form at the caret |
| Shift+Enter | Evaluate the selection or enclosing top-level form |
| F5 | Evaluate the entire buffer, in order |
| Ctrl+I | Browse the last Lisp value or the structure of its instrument |
| F10 | Inspect the latest surviving result from this editor |
| F6 or Ctrl+Shift+L | Switch back to the previous instrument or the shell |
| Esc | Cancel a path entry, otherwise return to the shell and scroll its caret into view |
| Alt+Z | Toggle word wrap in the source editor or a focused printed result |
| Sideways swipe or Shift+wheel | Pan across a long line with wrapping off |
| Ctrl+G | Request a cooperative interrupt |
| Ctrl+Shift+G | Terminate the image, losing definitions and callbacks. Keep the buffer and rendered frames. |
| Ctrl+O / Ctrl+N | Open a UTF-8 file by path or start a blank buffer |
| Ctrl+S / Ctrl+Shift+S | Save or save to a new path |
| Ctrl+A / C / X / V | Select all, copy, cut, paste |
| Ctrl+Z / Ctrl+Y | Undo and redo, including Lisp edits |

The editor keeps one buffer. Opening a different file requires saving pending edits first. Paths are relative to the window's launch directory. Save writes UTF-8 with LF line endings and checks the original content for external changes. The limit for files is 1 MiB. Save before closing the terminal. The editor has no automatic session recovery.

A short answer appears below the source. It also occupies its own place in the transcript. A returned instrument opens in inspection. Enter switches between inspection and inline display. Q or Esc releases a focused result to the shell. In source, Q types a letter. F6 on a focused Lisp result opens its editor. F5 on a focused instrument requests a fresh rendering. For ordinary printed results, the arrows and page keys scroll and Ctrl+C copies the value.

A failure reports the one-based line and column of the offending top-level form. The reader can supply a more detailed location in its message. Earlier successful definitions and side effects survive. Ctrl+G can interrupt a running Lisp loop. A blocking external call may require Ctrl+Shift+G. Nothing is replayed after reset. The next evaluation starts a fresh image.

### Structural operations

| Keys | Effect |
| --- | --- |
| `(` or `"` | Pair delimiters, wrapping the selection if present |
| `)` | Step over the closing parenthesis or close an unfinished list |
| Backspace / Delete | Remove empty pairs together and step past populated delimiters |
| Ctrl+Left / Right | Move backward or forward by expression |
| Ctrl+Up or Ctrl+Space | Expand selection outward. Double-click selects a form. |
| Ctrl+Down | Collapse selection to the caret |
| Alt+Up / Down | Wrap the expression or splice the enclosing list |
| Alt+Left / Right | Exchange the expression with a sibling |
| Ctrl+Shift+Left / Right | Pull the preceding or following sibling into the list |
| Alt+Shift+Left / Right | Push the first or last item out of the list |
| Enter / Tab | Insert an indented line or reindent the current line or selected lines |

The editor tracks the standard Common Lisp readtable structurally. It understands strings, character literals, escapes, quoted symbols, comments including nested block comments, and reader prefixes. It deliberately keeps feature conditionals together without resolving features. Custom readtable changes affect actual DotCL evaluation. They do not teach the editor new syntax. Pasting preserves forms exactly as entered. Source is kept as text even when the VGA character generator displays a fallback slot.

### Modify the editor

Open [keys.lisp](samples/keys.lisp) with `-Lisp`. F5 installs two functions. Put the caret on the opening parenthesis of the final `loop` and press F2. It becomes a timed form. Undo, then try F3. Ctrl+Enter evaluates the edited selection. You can change the function bodies and evaluate the definitions in place.

```lisp
(bind-editor :f2 (lambda (s) (format nil "(time ~a)" s)))
(bind-editor :f2 nil)
```

The first form installs a source transformation. The second removes it. F1 through F4 and F7 through F9 are available. Each function receives the selected source or current form and returns a string. The editor applies the replacement as one undoable change only if the buffer and selection still match the request. Bindings live as long as this Lisp image. The layout, input handling and structural scanner remain native.

### Vi history

The console and Vi share the same Lisp image. At `CL>`, ask for the last five `set` commands and the last three searches.

```lisp
(vi-history :command :prefix "set " :limit 5)
(vi-history :search :limit 3)
```

Each call returns fresh strings in chronological order, without the prompt character. `(vi-history)` returns the command list. Prefixes are case-sensitive.

Vi calls [`vi-history-window`](src/T80.Lisp/vi-history.lisp) when you open [a history split](VI.md#command-history). Evaluate this definition to display only the last ten matching lines.

```lisp
(defun vi-history-window (kind prefix)
  (vi-history kind :prefix prefix :limit 10))
```

The next `q:`, `q/`, `q?` or `:history` uses that definition. Return up to 100 single-line strings. Vi places the caret on the last row. Up and Down still recall the full history directly in the prompt.

## Instruments as values

The native vocabulary lives in [instrument.lisp](src/T80.Lisp/instrument.lisp) in `CL-USER`. Construction, operation and presentation are separate.

- `(text &rest lines)`, `(dim &rest lines)` and `(inverse &rest lines)` give each argument one VGA line. `(row &rest panels)` shares width with a one-column gutter. `(stack &rest panels)` reserves lines for text and shares the remaining height between flexible branches. A string in a box is a one-line panel. The window uses Box Layout for both nested panels and transcript galleries.
- `(plot w h "name")` creates a black raster. `(dot p x y ink)` and `(line p x0 y0 x1 y1 ink)` mutate it and return it. Coordinates are logical pixels from the top left. The optional brightness runs from 0 to 255, default 255. Plot names are optional. The renderer preserves aspect ratio and retains the brightest sample when reducing line drawings.
- `(live paint receive)` retains a zero-argument function returning the panel tree. The optional receiver accepts `(key x y part)`. It updates state, then the host requests a new tree. A plain box passes events to its live children in order. A live wrapper owns dispatch to anything its paint function constructs. If several views share one cursor, assign a single writer to each gesture.
- Named events include `:left`, `:right`, `:up`, `:down`, `:pageup`, `:pagedown`, `:home`, `:end`, `:space`, `:click`, `:wheel-up` and `:wheel-down`. A plot click returns the original logical coordinates and its name. Text uses columns and lines. Keyboard events have coordinates 0,0 and an empty part name. Enter, Tab, Q, Esc, F5 and F6 have terminal meanings.
- `(cursor initial)` creates a shared cell. Read it with `(cursor-value c)` and change it with `setf`, `incf` or `decf`. Use any other Lisp structure when it better represents the selection.
- `(operate object :right)` calls a receiver and returns the instrument. `(operate object :click 42 17 "scope")` supplies coordinates. `(snapshot object)` renders a detached copy, including pixels. `(inspect-panel object)` returns a nested list of kinds, names, dimensions, text and children. Neither inspection nor snapshot includes the live receiver in its output.

The inspector itself is [written in Lisp](src/T80.Lisp/instrument.lisp). Try `(browse '((alpha 3) (beta 7)))`. Move up and down, right into a value, left back out. The current item is available as `*point*`. Ctrl+I inspects the last result without re-evaluating the source. It can also browse vectors and hash-table entries. A Lisp printer may itself have behavior.

### Inspecting data

Pipe objects to the [data inspector](TERMINAL.md#data-inspector) and press **L**. The resulting Vi buffer contains a call to `inspect-data` with a `capture` identifier for this T80 window. A capture remains addressable while its result is retained. The window also keeps the four most recent tables. Press **M** in the inspector to embed a literal table in Markdown for use in another session.

A table can also originate in Common Lisp. At `CL>`, evaluate these forms.

```lisp
(defparameter *orders*
  (data-table '("Region" "Item" "Sales")
              '(("North" "A" 150)
                ("South" "B" 210)
                ("North" "C" 90))))

(inspect-data *orders* :group "Region" :sum "Sales" :view :treemap)
```

North occupies 240 of 450 units. Press **Enter** on North to see the two rows contributing to it. Press **q** to return to the prompt and evaluate `(graph (data-column *orders* "Sales"))`.

`data-fields`, `data-rows` and `data-column` return lists in capture order. The same functions accept the `(capture "...")` form from Vi. To transform a table, construct another one from the returned lists.

```lisp
(inspect-data
  (data-table (data-fields *orders*)
    (remove-if (lambda (row) (< (third row) 100))
               (data-rows *orders*)))
  :sort "Sales" :descending t)
```

`inspect-data` accepts `:group`, `:sum`, `:column`, `:sort`, `:descending`, `:filter` and `:view` (`:table` or `:treemap`). `:row` selects a one-based original record. `:inside` identifies a group by one of its original records. `:detail t` opens the selected record. Numeric cells enter Lisp as integers or exact ratios. Missing cells are `nil`, booleans are `:true` and `:false`. A generated portable table can use `(:number "12.375")` for decimal input and `(:utf8 "...")` for Base64-encoded text containing control characters.

## Weather

Run `weather` at the [PowerShell prompt](TERMINAL.md#weather). Press **F6** on the map to open [weather.lisp](src/T80.Lisp/weather.lisp) in Vi. The build evaluates this program once so the map can open without starting Lisp. **F5** in Vi evaluates the buffer in the window's current Lisp image. Its last form supplies the display for this block.

For a wind forecast with gusts and three-hour pressure tendency, replace the `wx:forecast-panel` form with

```lisp
(wx:forecast-panel
  (wx:trace :wind-speed :arrows :wind-direction :fill t)
  (wx:trace :gusts :fill t)
  (wx:trace (wx:change :pressure 3) :fill t)
  (wx:overlay (wx:bars :precipitation :total 12)
              (wx:field :cloud)))
```

The cursor reads the same hour on each graph. The wind display continues to run while the station supplies the gust series. The native renderer samples the program when the forecast or the program changes.

| Form | Operation |
| --- | --- |
| `wx:layers` | Assign `:wind`, `:temperature`, `:pressure` and `:radar` to number keys in the given order. Omit unwanted layers. |
| `wx:forecast-panel` | Arrange one to six graphs from top to bottom. In a short window the first graphs take priority. |
| `wx:trace`, `wx:bars` | Plot a series. Set `:label`, `:unit` or `:format` to change the reading. Use `:fill t` under a trace, `:arrows :wind-direction` on speed or gust traces, and `:total` for the next N hours of precipitation. |
| `wx:change`, `wx:average` | Subtract the value N hours earlier, or average the last N samples including the cursor. Incomplete intervals leave a gap. N runs from 1 to 96. |
| `wx:keys` | Bind keys in pairs. For example, replace `"Right" :next-hour` with `"J" :next-hour`. F6, Q and Esc stay with the terminal. |

The station supplies `:temperature`, `:wind-speed`, `:wind-direction`, `:pressure`, `:precipitation` and `:cloud`. T80 requests `:humidity`, `:dew-point` and `:gusts` as needed. Direction is a bearing and accepts neither a scalar change nor a mean.

**F6** returns to the map without evaluating. Reopen the buffer to continue editing or undo. On an error Vi stays open and the previous display continues. A successful F5 stores the source in this transcript block. Use `:w forecast.lisp` to keep a file. Subsequent F5 evaluations leave that file alone. A new `weather` command starts with the stock program.

## Graphs

Use `(bi :bar '((:label "A" :value 14) (:label "B" :value 21)))` for categorical data. See [BI charts](BI.md) for all 36 chart types, linked dashboards and the gallery.

`(graph '(2 5 3 8 4))` plots a sequence in the current Lisp image. Pass a list of sequences to compare traces. Press **P** to pin a sample and read signed differences as the cursor moves. See [Graphs](GRAPH.md) for waterfall, overlay, scatter and path displays, including the [diffraction](samples/slits.lisp) and [rotor](samples/rotor.lisp) programs.

The [numerical library](MATH.md) supplies matrices, least squares, interpolation, FFTs, integration and Runge–Kutta solvers. Open [Spectrum.md](samples/Spectrum.md) in Vi to measure a tone 60 dB below its carrier.

## Live networks

Run `:runtime network` in Vi, or `lisp .\samples\network.lisp` at a T80 prompt in the project directory. The [exchange network](samples/network.lisp) starts with 1,949 stations, 5,121 circuits and 17 exchanges. Press **A** to commission another exchange. **D** withdraws the last one. The example uses a repeatable sequence, so adding it again restores the same stations and circuits.

![Network with seventeen exchanges and a common link field](docs/images/network.png)

Click a station to illuminate its direct connections. Press **C** to fold its exchange into a single point. Drag the point, release it and press **C** again. The stations open around their new centre. Parallel connections between folded endpoints appear as one link with their combined weight.

The number keys switch between [four views of the same network](docs/images/network-views.webm). Each view retains its own camera. Selection, folded groups, gain and additions travel with the data.

| Key | View | Reading |
| --- | --- | --- |
| 1 | FORCE | Springs and mutual repulsion move the stations. Switching views holds their positions and velocities. |
| 2 | [FAN](docs/images/network-fan.png) | Bright spokes connect each satellite to one directly linked hub. Other links remain visible at lower intensity. Select a hub to read its spoke count. |
| 3 | [BUNDLE](docs/images/network-bundle.png) | Each group occupies an arc in source order. Local links stay near the rim. Press **X** to isolate links between different named groups. |
| 4 | [HOPS](docs/images/network-hops.png) | Each ring adds one link from the centre. Pick a destination to trace one shortest route. **H** makes the selected station the new centre. |

In BUNDLE, press **X** on the initial network. Of the 5,121 links, 281 run between exchanges. Press **G**. The status line still counts the individual links as the drawing combines them by endpoint.

HOPS starts at the selected station or, on first use without a selection, the station with the most incident links. Distance counts links regardless of weight. Stations beyond reach appear separately on the right and read `NO ROUTE` when selected. A folded exchange counts as a single vertex. This can shorten a route or connect otherwise separate stations. Open all exchanges to read station-to-station distances.

| Control | Operation |
| --- | --- |
| Click, Left, Right | Select a station by position or in source order. Click open space to clear. |
| Drag a station or folded exchange | Pull it through FORCE. In the fixed layouts, drag to pan. |
| Drag open space, right drag | Pan |
| Wheel | Magnify about the pointer. Names appear as space permits, hubs first. |
| Double-click a station, C | Fold or open its group |
| G | Fold all groups, or open them when all are folded |
| B | Switch between straight and curved links in FORCE, FAN and HOPS |
| Space | Hold or resume the simulation |
| `[`, `]` | Change link gain in 3 dB steps |
| 0, R | Clear the selection and resume automatic framing. R also restores 0 dB. |

FORCE and HOPS start with curved links. FAN starts with straight spokes. Each view remembers its own **B** setting as stations enter and leave. In FORCE, press **Space** to hold the stations, then **B** to compare the two drawings. BUNDLE always routes links by sector.

Supply nodes and undirected links in Common Lisp. Choose the initial view with `:layout :force` (default), `:fan`, `:bundle` or `:hops`. The default `:curved :auto` follows the view. Use `:curved t` or `:curved nil` to start all three views with curved or straight links. In FORCE, node weight affects the size of the mark. Link weight affects attraction and brightness. Groups attract their members toward a common centre.

```lisp
(network '((:id 1 :label "North" :group "West")
           (:id 2 :label "South" :group "West")
           (:id 3 :label "Relay" :weight 3)
           (:id 4 :label "East"))
         '((1 2) (1 3 2) (2 3) (3 4)))
```

Each node needs a distinct integer or string `:id`. Integer `7` and string `"7"` refer to the same station. Labels default to the ID. Omit `:group` for independent stations. Each link gives two distinct existing IDs and an optional positive weight. Weights default to 1. One frame holds up to 4,096 nodes and 32,768 links.

For live data, return a new `network` from the paint function of `live` when the data changes. Keep the panel's `:name` and surviving IDs stable. The display retains positions, velocities, selection and camera across snapshots. Lisp handles the data changes. The window computes motion, resolves pointer input and draws the links between updates.

## Vector scope

Run `.\out\t80.exe -Run .\out\samples\scope.lisp` to start the [chronograph](samples/scope.lisp). The first display starts the clock. The left hand turns once per hour, the central hand once per minute and the right hand once per second. The right scale has 100 divisions. The display samples elapsed time at each repaint.

The following instrument sweeps a radial line once every six seconds. The grid and target remain fixed.

```lisp
(let ((origin #C(200 200)))
  (scope :width 400 :height 400 :name "range"
    (layer :intensity 0.25
      (grid :polar :center origin :radius 180 :rings 6 :spokes 24))
    (layer :intensity 0.65 :width 1.5 :pivot origin :spin (/ pi 3)
      (segment origin #C(200 20)))
    (layer :width 1.5
      (crosshair #C(283.5 104.25) 8))))
```

A scope defaults to 640 × 360 logical units and the name `"scope"`. X increases to the right, Y down. A point can be a complex number, a pair such as `'(4 7)` or a vector such as `#(4 7)`. A real number alone lies on the X axis. Fractional coordinates survive the trip to the renderer. The display preserves the aspect ratio. A click reports the scope name and integer coordinates in the original rectangle, before any layer transforms.

| Drawing form | Result |
| --- | --- |
| `(segment a b)` or `(scope-line x0 y0 x1 y1)` | A straight stroke with round ends |
| `(point p)` or `(scope-dot x y)` | A spot with the current stroke diameter |
| `(circle center radius)`, `(arc center radius start sweep)` | Angles in radians, clockwise from positive X. A negative sweep reverses direction. |
| `(cubic a b c d)` | A cubic Bézier from A to D through control points B and C |
| `(path points)`, `(polyline points)`, `(trajectory points)` | Connected vertices from a list or vector |
| `(point-cloud points)` | Independent spots |
| `(crosshair p radius)` | Two perpendicular strokes. Radius defaults to 5. |
| `(grid :cartesian :step 32)`, `(grid :polar :rings 4 :spokes 12)` | A rectangular or polar grid. Polar grids accept `:center` and `:radius`. |

The last optional argument of each primitive is ink, from 0 to 255. Grids take `:ink`. A layer multiplies ink by `:intensity` (0 to 1, default 1). Stroke `:width` stays in display pixels, from 0.125 to 128, default 1.25. Where strokes overlap, the brightest contribution wins. Put VGA readouts above or beside the scope with `stack`, `row`, `text`, `dim` and `inverse`.

Use `(scope-label x y value :align :center :ink 153 :paper 0)` directly inside a scope. The anchor follows the scale of the scope. The glyphs keep the terminal cell size. Alignment can be `:left`, `:center` or `:right` about the anchor, vertically centred. Earlier labels take precedence when two would overlap. A label that would cross the edge is omitted. Each scope takes up to 128 labels of 256 characters apiece. Labels stay fixed as layers move.

Use `:transform '(a b c d tx ty)` to map local coordinates to `(a*x + c*y + tx, b*x + d*y + ty)`. The display then applies `:spin` in radians per second about `:pivot` in scope coordinates. The default pivot is the origin. Layers share the elapsed time of the displayed instrument. Animation runs in the window without invoking Lisp.

Record a path once with `geometry`. This example changes a layer's intensity with the arrow keys while keeping the original points.

```lisp
(let ((trace (geometry (cubic #C(0 90) #C(90 0) #C(230 180) #C(320 90))))
      (level 0.5))
  (live (lambda ()
          (scope :width 320 :height 180
            (layer :geometry trace :intensity level :width 2)))
        (lambda (key x y part)
          (declare (ignore x y part))
          (case key
            (:up   (setf level (min 1 (+ level 0.1))))
            (:down (setf level (max 0 (- level 0.1))))))))
```

Scope snapshots copy the paths and settings, including spin. Consecutive replies for one instrument reuse unchanged paths. The display retains geometry between paints and refines curves as magnification increases. OpenGL 3.3 combines the layers in one monochrome buffer. The window reads that buffer for composition with VGA text. The software renderer uses the same stroke geometry and coverage calculation.

`(scope-fill points ink alpha)` fills a closed polygon directly inside the scope. Supply a list or vector of at least three points. Ink defaults to 255. Omit alpha to keep the brighter fill at each point. Supply alpha from 0 to 1 to blend over earlier fills in drawing order. Two passes of white at `.5` give 75% brightness where they overlap. Strokes retain peak intensity.

The renderer uses the even-odd rule. Each vertex counts as a primitive. Like labels, fills stay fixed in scope coordinates while layers move.

## Binary lens

Run `lisp .\samples\lens.lisp` at the T80 prompt. Two equal masses orbit once every 16 seconds in front of a fixed synthetic sky. Click to move the pair. Space switches between the original and deflected sky. Up and Down show and hide the critical curve.

The crosses mark the masses. The circles mark images of one reference star that moves with the binary. Left and Right move that star along the rotating axis. From the opening position, press Right once. Three images merge into one and the count drops from five to three. Home centers the pair and the star.

`D` measures separation and `X` measures the reference star's position from the midpoint, both in Einstein radii of the total mass. `Q` is the mass ratio. `MAG` sums the absolute magnifications of the reference images.

The first scope layer accepts `:deflect` with up to eight entries of the form `(point strength)` or `(point strength spin pivot)`. Spin rotates the point about the pivot in radians per second. For each output position `p`, the renderer samples the layer at `p - sum(strength * d / |d|^2)`, where `d = p - point` in scope units. Later layers supply undistorted overlays. [The Lisp source](samples/lens.lisp) computes the reference images and the critical curve independently of the display sampling.

## Orbital rendezvous

[orbit.lisp](samples/orbit.lisp) integrates a planar two-body transfer between circular orbits of radius 6,900 and 10,100 km. It is an idealized numerical experiment. The left plot is inertial. The circle marks the ship and the cross the station. The right plot rotates with the station, along-track to the right and radial outward at the top. The strip below it spans 90 minutes of relative range.

Up and Down change the injection burn by 10 m/s. The wheel changes it by 1 m/s. Page Up and Page Down adjust departure by 30 seconds. Left and Right move time by 30 seconds. Click a trajectory or the range strip. End finds closest approach. Home restores the starting plan. Space solves the apogee and departure phase. At a miss under one metre the display adds the velocity change needed for capture. Meeting at the same place still leaves about 622 m/s of relative velocity.

## Operate without a window

The same worker can execute a file and deliver a series of events to its returned instrument. It reports text and the logical dimensions of plots and scopes.

```powershell
$machine = '.\out\lisp\t80-lisp.exe'
& $machine --run .\out\samples\orbit.lisp space left end
```

An event is a key name or `click,part,x,y`. Words following `--` populate the Lisp list `*arguments*`. The runner emits the initial state and one state per event in order. Each panel line gives the event, child-index path, kind and text or graphics metadata separated by tabs. Paths describe that frame only. A program's own printed output may also appear. Exit 2 indicates a runner or evaluation error. By default each invocation gets a fresh image.

Use `--observe` for one machine-readable record per source observation or requested search result. The [instrument manual](OBSERVATIONS.md) covers the report fields, C# comparison rules, Git history and exhaustive searches. For example, these commands group repeated decisions and compare two trees without opening the editor.

```powershell
& $machine --observe .\out\samples\vi-observe.lisp -- decisions .\src\T80.Analysis
& $machine --observe .\out\samples\vi-observe.lisp -- coupling . src/T80/Vi/ViDesk.cs src/T80/Vi
& $machine --observe .\out\samples\disagreement.lisp -- .\src .\tests
```

### Keep a headless image warm

Add `--session NAME` to keep definitions, datasets, instrument controls and correlator references between shell commands. The first call loads the image. Later calls use the same local process, even from a second shell.

```powershell
$machine = '.\out\lisp\t80-lisp.exe'
& $machine --session bench --eval '(defparameter *readings* #(12 17 13 29 26))'
& $machine --session bench --eval '(defparameter *trace* (graph *readings*))'
& $machine --session bench --eval '*trace*' home p right
& $machine --session bench --eval '*trace*' right
& $machine --session bench --close
```

The first trace command pins 12 and advances to 17. The next command starts at 17 with the same pin and advances to 13. Only the logical display crosses the pipe. A Lisp variable can hold the full result of a calculation or a search reference for later use.

| Operation following `--session NAME` | Action |
| --- | --- |
| `--eval FORM` | Evaluate source supplied as one argument. Use `--eval -` to read UTF-8 source to the end of standard input. |
| `--run FILE` | Evaluate a file, print its result and operate the returned instrument. Both `--run` and `--eval` accept events followed by optional `-- ARG ...`. |
| `--observe FILE` | Evaluate the file with the same definitions and searches. Emit only observation records. |
| `--close`, `--reset` | End the process and discard the image. The next request starts fresh. |

Each request takes the caller's working directory and replaces `*arguments*` with the words after `--` or `nil`. For files, `*source-directory*` points to the directory containing the file. An error returns exit code 2. Changes made before an error or interrupt can remain in the image.

Names accept 1 to 64 ASCII letters, digits, hyphens and underscores. The local pipe is restricted to the same user account and scoped to this installation. Use a distinct name per investigation. Commands run one at a time and the host exits after 15 minutes without a request. Close the session when finished to release its files and memory. The session runs trusted Lisp with the account's permissions.

## Lifetime and limits

The [build](src/T80.Lisp/CompileLisp.targets) compiles the bundled Lisp libraries into the worker. Chart families load on first use. Your own forms still compile in the running image. NuGet supplies a private .NET 10 runtime for the build tool. The published worker runs on .NET 9.

The [runtime comparison](LISP-RUNTIMES.md) explains the choice of DotCL. The worker serializes user evaluation and callbacks. The window retains the last complete frame. Scrolling, resizing, ordinary repaint and cursor blinking never run application code. A slow handler can delay the next operation in the image. At most eight result gestures can be outstanding, after which additional input is dropped.

The transcript retains up to 32 tiles. Removing a result releases its worker handle. Definitions, explicit Lisp references and recent result variables can still keep objects alive. The window does not persist the Lisp heap. Save any data you need before closing the window.

A rendered tree allows 512 nodes and a depth of 20 including dynamic wrappers. The frame budget is 4,194,304 units. A raster sample or text character costs one unit and each vector command field costs four. A frame supports up to 64 vector layers and 131,072 primitives. A plot or scope can specify up to 4,096 units on either axis. Text can clip at small sizes. Printed results are bounded.

The worker and window exchange completed results over a private process connection. A retained function is local to that process. Lisp runs with the operator's privileges. The window schedules display updates, and application code runs when the operator evaluates a form or sends an event.
