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

Vi stores the text of each buffer in a rope. To see which parts of the editor call `Rope.Replace`, enter `:runtime vi-observe` in the `VI.md` source pane. Then read four non-merge commits from the local Git history.

```text
:boundary . | src/T80/Vi/Rope.cs#Rope.Replace | HEAD | 4
```

The two readings below use [a fixed revision of Meta-BI](OBSERVATIONS.md#calibration). Both select the call to `TryGetPivotedTableReference` on line 303 of the extractor. Press `f` for FIELD or `s` for SPECTRUM. The selection, zoom and gain stay in place.

### FIELD · persistence

![FIELD showing nine commit columns and the selected call to TryGetPivotedTableReference](docs/images/boundary-field.png)

Read across the top band. All 14 uses in `BusinessRuleSql.cs` persist through the nine displayed comparisons. In the third row, three uses appear in `OutputKeys.cs` in column three and remain through column nine.

### SPECTRUM · distribution

![SPECTRUM showing the same commits, extractor line 303 and declaration line 90, with marks spread by source location](docs/images/boundary.png)

Within each column, source lines run from left to right. The extractor gains 19 uses in the final column. Fourteen fall between lines 26 and 112. The other five occupy just seven lines, 301 through 307. A faint band behind the traces records continuing relationships.

Use `.` and `,` to step through individual uses. **Enter** opens the historical call and declaration in Vi. The working tree stays in place. `:corr` recalls the display.

**Reading limits.** Each column compares a commit with its parent. The reader skips roots, shallow boundaries and commits touching more than 50 paths. It resolves explicit C# names from committed sources and project references without checking out or building the project. `PARTIAL` counts reported issues across the two snapshots. Check the [diagnostics and coverage](OBSERVATIONS.md#interpretation-and-scope) before treating a dark area as an absence.

## Structural Correlator

Press `q` to leave the history display. In the `VI.md` source pane, enter `:corr src` to compare T80 with itself. Both axes follow the same files in line order.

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

The index compares lexical patterns. At overview scale a pixel represents groups of lines. Zoom in to inspect individual pairs. A tree scan indexes up to one million lines and 128 MiB per axis, with 8 MiB per file. Check [skipped inputs](VI.md#scope) and [search coverage](VI.md#ranking-and-coverage) when assessing an apparent gap. A sampled search can leave pairs unvisited.

## C# and Git observations

Leave the map with `q` and enter `:decisions src` in the same source pane. If you started here, load `:runtime vi-observe` first. Each arc connects occurrences of a decision. Select a pair and press **Enter** to inspect both implementations.

![Two uses of the same 6,561-entry lookup table check in the renderer and search code](docs/images/decisions.png)

| Question | Instrument |
| --- | --- |
| Which calls occur in only one procedure? | [`:steps`](OBSERVATIONS.md#structural-asymmetry) aligns two call sequences. |
| Which handlers surround a call? | [`:failures`](OBSERVATIONS.md#failure-paths) lists enclosing catch and explicit finally regions. |
| Where does a predicate recur? | [`:decisions`](OBSERVATIONS.md#repeated-decisions) groups repeated decisions after renaming local variables. |
| Which scopes mention a name or perform an operation? | [`:mentions` and `:boundaries`](OBSERVATIONS.md#contract-mentions-and-ownership-boundaries) compare supplied names or rules. |
| Which files tend to change together? | [`:companions`](OBSERVATIONS.md#change-propagation) finds historical co-edits. [`:coupling`](OBSERVATIONS.md#change-across-a-boundary) compares edits with and without a selected file. |
| Which consumers use a declaration at each revision? | [`:boundary`](OBSERVATIONS.md#boundary-history) follows direct bindings through local Git history. |

The [syntax instruments](OBSERVATIONS.md#input-scope) parse saved C# files. They can identify a matching name or an enclosing catch block. Check the source to establish which declaration the name refers to and which exceptions the handler catches. `:boundary` additionally resolves names using Roslyn. Its static view of the project can differ from a build that uses packages, generators or custom targets.

For [machine-readable output](OBSERVATIONS.md#command-line-operation), compare file operations and control flow in the terminal and Lisp worker.

```powershell
.\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- boundaries .\src\T80 .\src\T80.Lisp
```

`--observe` emits one UTF-8 JSON object per observation. Check the exit code even if records have already arrived.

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

Vi and the Lisp editor share a Lisp image in each window. Press **Ctrl+Shift+L** at the prompt for the Lisp editor. The PowerShell command `lisp path` runs a file in the same window. In Vi, **Space** then `e` evaluates the enclosing form, **Ctrl+Enter** evaluates the selection or current line and **F5** evaluates the whole buffer. Opening a file as text leaves it unevaluated. Run trusted forms only. Lisp runs with your account's permissions.

| Interface | Operation |
| --- | --- |
| [Panels](LISP.md#instruments-as-values) | `text` and `dim` produce VGA lines. `row` divides the width. `stack` reserves text rows and distributes the remaining height. |
| [Drawing](LISP.md#vector-scope) | `plot` supplies a raster for `dot` and `line`. `scope` draws vector layers with independent intensity, transformations and rotation. Paths, curves and point clouds scale with the display. |
| Live input | `(live paint receive)` retains a display function and a receiver for `(key x y part)`. A click supplies the panel name and logical coordinates. `operate` delivers an event from Lisp. `snapshot` captures the display. |
| [Editor commands](VI.md#interactive-lisp-commands) | `vi-bind` assigns a key sequence. `vi-command` installs a command. Interactive commands can read the selection, replace text and update the status line. |

For a working extension, enter `:runtime vi-tasks` in Vi. In a Markdown checklist, `]t` visits the next open item and `gt` changes its state. The [extension](samples/vi-tasks.lisp) runs in the current window's Lisp image. Definitions last until the image resets or the window closes.

### Run without a window

Save the three-trace form as `traces.lisp` in the repository root. From PowerShell, send the same two events to a fresh Lisp image.

```powershell
.\out\lisp\t80-lisp.exe --run .\traces.lisp right left
```

The [runner](LISP.md#operate-without-a-window) prints the initial panel tree and one reading per event. Text panels report their contents. Graphics panels report their kind and dimensions. Each frame allows up to 64 vector layers and 131,072 primitives. See [frame and lifetime limits](LISP.md#lifetime-and-limits).

## Terminal and transcript

Press **Ctrl+Shift+E** in Vi to reach the PowerShell prompt. Open the saved image of the three traces in the transcript.

```powershell
view .\docs\images\traces.png
```

Double-click the image to switch between fit and 1:1. The wheel magnifies about the source pixel under the pointer. Press **Enter** to fill the window, then **Q** or **Esc** to bring the shell caret back into view.

| Content | Operation | Limits |
| --- | --- | --- |
| Shell text | Drag to select. **Ctrl+C** copies a selection or interrupts the shell when nothing is selected. | 10,000 rows of scrollback |
| Text and Markdown | Scroll a focused file. **Alt+Z** toggles wrap. **M** switches a Markdown result between source and formatted text. | 2 MiB per preview |
| PNG, JPEG, BMP, GIF | Drag to pan. **R** restores fit. Zoom uses nearest-neighbor sampling up to 4096×. | 128 MiB and 32 megapixels per image |
| ASCII and binary STL | Drag to rotate, right-drag to pan and use the wheel to zoom. | 128 MiB per model |

`view` accepts paths, wildcards and file objects from a pipeline. `inspect` starts at window size. **Tab** and **Shift+Tab** move between files during inspection. The transcript retains up to 32 tiles and evicts old galleries as a unit.

At an empty prompt, click a name in a plain `dir` or `ls` listing. A file inserts a `view` command, a folder inserts `cd` and the parent entry inserts `cd ..`. Review the command and press **Enter** to run it. Scripts and redirected listings keep their ordinary PowerShell behavior.

The [terminal](TERMINAL.md#how-it-works) runs the shell in a Windows pseudoconsole. A gallery takes space in the transcript without changing the row count reported to the program. Alternate-screen programs use the full text grid. The IBM VGA font has 256 glyphs at 8 × 16 pixels. Characters outside the repertoire select a slot by their low byte. U+2601 displays as a smiling face. Copying it returns U+2601.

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
