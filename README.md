# GSI-T80vt

Open the Vi manual in Vi. Edit a table on the left and read the result on the right. From the same buffer, trace a method through Git history or compare the source tree against itself.

![Vi editing its own manual. The Markdown source is on the left and a live rendering of the same table is on the right.](docs/images/editor.png)

## First run in Vi

GSI-T80vt is a monochrome PowerShell terminal for Windows. [Build T80](#build-and-test), then run this command from the repository root.

```powershell
.\out\t80.exe -NoLink -Vi .\VI.md
```

1. Run `:set wrap`. Type `/Panes, files and buffers`, press **Enter**, then `zz` to center the heading.
2. Run `:mdsplit`. The right pane renders the current buffer.
3. Click the word `Panes` in the left pane. Press `i` and type a word. The heading changes on the right before you save. Press **Esc**, then `u` to undo the edit in both panes.

**Ctrl+Shift+E** switches between Vi and the PowerShell session behind it. The buffers, including unsaved edits, stay open.

## Vi editing and navigation

Run `vi file` at the T80 prompt, or `Edit-T80 file` if another program owns the name. The last `:q` returns to the prompt. If you started T80 with `-Vi` or [Windows Open with](VI.md#windows-open-with), the last `:q` closes the window.

| Task | Controls |
| --- | --- |
| Open files | Type `:e` and a space, then press **Tab** for the [file explorer](VI.md#file-explorer). Use `:ls` and `:b 2` to list and select buffers. |
| Arrange panes | `:split`, `:vsplit` and `:only` divide a pane or keep the current one. **Ctrl+W** followed by `h`, `j`, `k` or `l` moves focus. Panes on the same buffer share text and undo history. |
| Navigate | `gg`, `G` and `:42` visit the start, end or a line number. `%` matches a delimiter. `j k` move by file line, `gj gk` by displayed row. |
| Select and edit | `v` selects characters and `V` selects lines. Drag past the pane edge to scroll. Use `ciw` to change a word, `di(` to delete inside parentheses and `"+y` to copy a selection to Windows. |
| Search and replace | `/word` and `?word` search forward and backward. `n` repeats, `N` reverses. `:%s/old/new/g` replaces throughout the buffer. [Patterns and replacements](VI.md#search-and-substitution) are literal. |
| Repeat and save | `.` repeats a change. `qa` records until `q`, then `@a` replays the macro. `u` undoes, **Ctrl+R** redoes and `:wq` writes and closes. |

Vi preserves the encoding and line endings of UTF-8 and BOM-marked UTF-16 and UTF-32 files, including files with mixed line endings. It checks for external edits before writing. New files use UTF-8 without a BOM and LF.

## Boundary history

At revision `fbea67c0`, T80 marks 19 calls to `TransformScriptNavigator` as additions in the Meta-BI SQL extractor. Where in the file did they land?

With [Meta-BI](https://github.com/jimmy-zhao-tainio/meta-bi) cloned beside `GSI-T80vt`, enter these two commands in the `VI.md` source pane.

```text
:runtime vi-observe
:boundary ../meta-bi | MetaTransform/Script/Sql/TransformScriptNavigator.cs#TransformScriptNavigator | fbea67c0684518897e18e96a08a9f0cc14c3fce6 | 10
```

Each column compares a commit with its parent, oldest first. With the last column selected, click row 7, `TransformScriptExtraction`, in the list on the right. Press `.` until the status line reads `ADDED 16/102`. Both displays below show the call to `TryGetPivotedTableReference` on line 303.

### FIELD · persistence

![FIELD showing nine commit columns and the selected call to TryGetPivotedTableReference](docs/images/boundary-field.png)

Press `f`. Row 7 reads `+19`. Now read across the top band. All 14 uses in `BusinessRuleSql.cs` persist through nine comparisons. In `OutputKeys.cs`, three uses appear in column three and remain through column nine.

### SPECTRUM · distribution

![SPECTRUM showing the same commits, extractor line 303 and declaration line 90, with marks spread by source location](docs/images/boundary.png)

Press `s` to spread the marks by source line within each column. The same call stays selected. Fourteen of the new calls fall between lines 26 and 112. The other five sit together on lines 301 through 307, where the extractor handles joins, pivots and unpivots.

Step through the calls with `.` and `,`. Press **Enter** on line 303 to open the call beside its declaration on line 90. Both panes show revision `fbea67c0`. Use `:corr` to return to the [Navigator display](OBSERVATIONS.md#calibration).

## Structural Correlator

Press `q` to leave the history display. To examine T80 itself, enter `:corr src` in the `VI.md` source pane. Both axes follow the same files in line order.

### MATRIX · correlation

![The correlator examining T80's own command handlers. The selected pair scores 46.9 percent at +12 dB.](docs/images/correlator.png)

The white diagonal compares every location with itself. A parallel streak indicates a sequence repeated elsewhere. Point at the streak to read both passages. Brighter points indicate stronger correlation.

| Control | Operation |
| --- | --- |
| Wheel, drag | Magnify about the pointer, pan |
| `[`, `]` | Lower or raise gain in 3 dB steps |
| `g`, `0` | Reset gain, fit both axes |
| `n`, `N` | Visit the next or previous candidate omission |
| **Enter** | Open the two locations in adjacent Vi panes |
| `:corr` | Return to the same selection, magnification and gain |

Gain is applied after scoring. The pair above measures 46.9% at any gain setting.

Use `:corr before | after` to compare two directories or two recorded text traces. Use `:corr! src` to search while editing. A [background search](VI.md#ranked-investigations) can flag a possible omission and show the passages where that step usually occurs. The [comparison function](samples/vi-correlator.lisp) can be supplied in Lisp.

At overview scale a pixel represents a group of lines on each axis. Zoom in to separate individual pairs. The percentage always refers to the selected pair.

## C# and Git observations

Leave the map with `q` and enter `:decisions src` in the same source pane. If you started here, load `:runtime vi-observe` first. Each arc connects occurrences of the same decision.

![A table length check in CorrelationRenderer.Render and ScoredSearch.Run](docs/images/decisions.png)

The renderer and the search routine both expect a comparison table with 6,561 entries. Press **Enter** to read the two checks side by side. Use `:corr` to return to the graph.

| Question | Instrument |
| --- | --- |
| Which calls occur in only one procedure? | [`:steps`](OBSERVATIONS.md#structural-asymmetry) aligns two call sequences. |
| Which handlers surround a call? | [`:failures`](OBSERVATIONS.md#failure-paths) lists enclosing catch and explicit finally regions. |
| Where does a predicate recur? | [`:decisions`](OBSERVATIONS.md#repeated-decisions) groups repeated decisions after renaming local variables. |
| Which scopes mention a name or perform an operation? | [`:mentions` and `:boundaries`](OBSERVATIONS.md#contract-mentions-and-ownership-boundaries) compare supplied names or rules. |
| Which files tend to change together? | [`:companions`](OBSERVATIONS.md#change-propagation) finds historical co-edits. [`:coupling`](OBSERVATIONS.md#change-across-a-boundary) compares edits with and without a selected file. |
| Which consumers use a declaration at each revision? | [`:boundary`](OBSERVATIONS.md#boundary-history) follows direct bindings through local Git history. |

For [machine-readable output](OBSERVATIONS.md#command-line-operation), compare file operations and control flow in the terminal and Lisp worker.

```powershell
.\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- boundaries .\src\T80 .\src\T80.Lisp
```

`--observe` writes one UTF-8 JSON object per observation.

## Common Lisp · three traces

Leave the graph with `q`. In a Vi source pane, enter `:new` to open a scratch buffer. Press `i`, paste the form below with **Ctrl+V**, then press **Esc** and **F5**. Each trace plots the sum of two vectors rotating in opposite directions.

```lisp
(let ((n 11))
  (flet ((dial (k)
           (scope :width 360 :height 360
             (trajectory
               (loop for i from 0 to 2400
                     for a = (* 2 pi (/ i 2400))
                     collect (+ #C(180 180) (* 96 (cis (* k a)))
                                           (* 70 (cis (* (- n) a)))))))))
    (live (lambda () (row (dial 2) (dial 5) (dial 8)))
          (lambda (key x y part)
            (declare (ignore x y part))
            (case key (:left (setf n (max 1 (1- n))))
                      (:right (setf n (min 32 (1+ n)))))))))
```

![Three vector traces at n = 11. The left trace has rounded loops, the middle trace has narrow petals and the right trace has nineteen sharp points.](docs/images/traces.png)

Press **Right** once. The right-hand figure drops from nineteen points to five. The two vectors now make eight and twelve turns. The pen covers the same path four times. **Left** restores the original figure.

Press **F6** to return to the source. Change `(dial 8)` to `(dial 9)` and press **F5**. The new traces replace the previous ones in the same transcript block.

## Programming instruments

Vi and the Lisp editor share a Lisp image in each window. Press **Ctrl+Shift+L** at the prompt for the Lisp editor. The PowerShell command `lisp path` runs a file in the same window. In Vi, **Space** then `e` evaluates the enclosing form, **Ctrl+Enter** evaluates the selection or current line and **F5** evaluates the whole buffer. Use `-Lisp` to open a file as text or `-Run` to evaluate it with your account's permissions.

| Interface | Operation |
| --- | --- |
| [Panels](LISP.md#instruments-as-values) | `text` and `dim` produce VGA lines. `row` divides the width. `stack` reserves text rows and distributes the remaining height. |
| [Drawing](LISP.md#vector-scope) | `plot` supplies a raster for `dot` and `line`. `scope` draws vector layers with independent intensity, transformations and rotation. Paths, curves and point clouds scale with the display. |
| Live input | `(live paint receive)` retains a display function and a receiver for `(key x y part)`. A click supplies the panel name and logical coordinates. `operate` delivers an event from Lisp. `snapshot` captures the display. |
| [Editor commands](VI.md#interactive-lisp-commands) | `vi-bind` assigns a key sequence. `vi-command` installs a command. Interactive commands can read the selection, replace text and update the status line. |

For a working extension, enter `:runtime vi-tasks` in Vi. In a Markdown checklist, `]t` visits the next open item and `gt` changes its state. Read the [extension](samples/vi-tasks.lisp) to see how it binds the keys and updates the status line.

### Run without a window

Save the three-trace form as `traces.lisp` in the repository root. From PowerShell, send the same two events to a fresh Lisp image.

```powershell
.\out\lisp\t80-lisp.exe --run .\traces.lisp right left
```

The [runner](LISP.md#operate-without-a-window) prints the initial panel tree and one reading per event. For this form, each reading contains three 360 × 360 scopes.

## Terminal and transcript

Press **Ctrl+Shift+E** in Vi to reach the PowerShell prompt. Open the saved image of the three traces in the transcript.

```powershell
view .\docs\images\traces.png
```

Double-click the image to switch between fit and 1:1. The wheel magnifies about the source pixel under the pointer. Press **Enter** to fill the window, then **Q** or **Esc** to bring the shell caret back into view.

| Content | Operation |
| --- | --- |
| Shell text | Drag to select. **Ctrl+C** copies the selection or interrupts the shell when nothing is selected. |
| Text and Markdown | Scroll a focused file. **Alt+Z** toggles wrap. **M** switches a Markdown result between source and formatted text. |
| PNG, JPEG, BMP, GIF | Drag to pan. **R** restores fit. The viewer uses nearest-neighbor sampling. |
| ASCII and binary STL | Drag to rotate, right-drag to pan and use the wheel to zoom. |

`view` accepts paths, wildcards and file objects from a pipeline. `inspect` starts at window size. **Tab** and **Shift+Tab** move between files during inspection.

At an empty prompt, click a name in a plain `dir` or `ls` listing. A file inserts a `view` command, a folder inserts `cd` and the parent entry inserts `cd ..`. Review the command and press **Enter** to run it.

The [terminal](TERMINAL.md#how-it-works) runs the shell in a Windows pseudoconsole. Galleries reflow as the window changes size. Alternate-screen programs use the full text grid. The IBM VGA font has 256 glyphs at 8 × 16 pixels. Characters outside the repertoire select a slot by their low byte. U+2601 displays as a smiling face. Copying it returns U+2601.

## Build and test

Use Windows x64, the .NET 9 SDK and PowerShell. Run from the repository root.

```powershell
dotnet publish src/T80/T80.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o out
```

Keep the contents of `out` together. The target machine needs the .NET 9 Desktop Runtime. Run `.\out\t80.exe -NoLink` for the prompt or [start in Vi](#first-run-in-vi). T80 looks for PowerShell 7 under Program Files and falls back to Windows PowerShell. The session adds its commands without changing profiles on disk.

The tests use Git, local PowerShell scripts and PSReadLine.

```powershell
dotnet test GSI-T80vt.sln -c Release -- xUnit.MaxParallelThreads=4
```

### Operator access

A regular launch with `.\out\t80.exe` enables the [shell link](LINK.md). Processes in the same Windows logon that can run the companion can read the shell screen and enter commands with the shell's permissions. Put `-NoLink` first to start with access disabled. **Ctrl+Shift+F8** disconnects an operator and toggles access.

In Vi, [`:ai`](VI.md#ai-in-the-editor) sends the request and editor context, including selected text or buffer contents, to Codex through a local installation. It can execute editor commands, write files and evaluate Lisp with the user's permissions.

## Manuals

[Terminal](TERMINAL.md) · [Vi](VI.md) · [Common Lisp](LISP.md) · [Structural Correlator](VI.md#structural-correlator) · [Source observations](OBSERVATIONS.md) · [Shell link](LINK.md)
