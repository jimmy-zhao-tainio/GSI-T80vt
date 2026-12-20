# GSI-T80vt

Open the Vi manual in Vi. Edit a table on the left and read the result on the right. From the same buffer, trace a method through Git history or compare the source tree against itself.

![Vi editing its own manual. The Markdown source is on the left and a live rendering of the same table is on the right.](docs/images/editor.png)

## First run in Vi

GSI-T80vt is a monochrome PowerShell terminal for Windows. [Build T80](#build-and-test), then run this command from the repository root.

```powershell
.\out\t80.exe -NoLink -Vi .\VI.md
```

1. Run `:set wrap`. Press `G` to go to the end of the manual.
2. Type `?Panes, files and buffers` and press **Enter** to search backward. The heading appears at the top of the window.
3. Run `:mdsplit`. The right pane renders the same table.
4. Click `Effect` in the table header on the left. Type `ciw` followed by `Result`. The preview updates with each keystroke. Press **Esc**, then `u` to restore `Effect` in both panes.

**Ctrl+Shift+E** switches between Vi and the PowerShell session behind it. The buffers, including unsaved edits, stay open.

In [VS Code](vscode/README.md), open `VI.md` and run **T80: Open Markdown Split** from the Command Palette. The split opens at the current line.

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

In the `VI.md` source pane, run `:only` to close the preview. Press **Ctrl+Shift+E** to reach PowerShell. From the T80 repository root, make a separate checkout of [Meta-BI at `fbea67c0`](https://github.com/jimmy-zhao-tainio/meta-bi/tree/fbea67c0684518897e18e96a08a9f0cc14c3fce6).

```powershell
git clone --no-checkout https://github.com/jimmy-zhao-tainio/meta-bi.git ..\meta-bi-fbea67c0
git -C ..\meta-bi-fbea67c0 switch --detach fbea67c0
```

Boundary history reads Git commits. Keep the checkout at `fbea67c0` for MATRIX and SPAN, which read the files on disk.

Press **Ctrl+Shift+E** to return to Vi. Load `vi-observe`, then open the history.

```text
:runtime vi-observe
:boundary ../meta-bi-fbea67c0 | MetaTransform/Script/Sql/TransformScriptNavigator.cs#TransformScriptNavigator | fbea67c0684518897e18e96a08a9f0cc14c3fce6 | 10
```

Each column compares a commit with its parent, oldest first. With the last column selected, click row 7, `TransformScriptExtraction`, in the list on the right. Press `.` until the status line reads `ADDED 16/102`. FIELD and SPECTRUM now show the call to `TryGetPivotedTableReference` on line 303.

### FIELD · persistence

![FIELD showing nine commit columns and the selected call to TryGetPivotedTableReference](docs/images/boundary-field.png)

Press `f`. Row 7 reads `+19`. Now read across the top band. All 14 uses in `BusinessRuleSql.cs` persist through nine comparisons. In `OutputKeys.cs`, three uses appear in column three and remain through column nine.

### SPECTRUM · distribution

![SPECTRUM showing the same commits, extractor line 303 and declaration line 90, with marks spread by source location](docs/images/boundary.png)

Press `s` to spread the marks by source line within each column. The same call stays selected. Fourteen of the new calls fall between lines 26 and 112. The other five sit together on lines 301 through 307, where the extractor handles joins, pivots and unpivots.

### SEMANTIC · reuse

The first of the five calls used to be two.

From [line 303](OBSERVATIONS.md#calibration), press `,` once to select line 301. Enter these commands in SPECTRUM, then press **Page Down**.

```text
:runtime vi-semantic
:semantic
```

![SEMANTIC showing two earlier calls at lines 453 and 586 converging on line 301. The bright trace selects the second call in VisitTable.](docs/images/semantic.png)

The 19 additions run down the centre. Follow the two curves that meet at the crosshair. In the parent revision, `ScanTableReference` at line 453 and `VisitTable` at line 586 both asked the Navigator to look inside a parenthesized join. Both now call `TryGetWrappedTable`. The join lookup is on line 301.

Press **Space** to isolate the five calls in `TryGetWrappedTable`. Each diamond below the crosshair marks a name with no earlier match in the extractor. Follow the four curves to the right. They end in two unchanged files where the binding code already used these operations.

Press **Enter** to open line 301 beside line 586. Vi reads both revisions from the [same observation](OBSERVATIONS.md#semantic).

## Structural Correlator

In the left pane, look two lines below the join lookup. The four calls form two branches, one for `PIVOT` and one for `UNPIVOT`. How closely do they match?

From either source pane, enter [`:corr ../meta-bi-fbea67c0/MetaDataQuality/Core`](VI.md#structural-correlator). Both axes follow the same files in line order. The white diagonal pairs each line with itself. A parallel streak marks a passage that repeats elsewhere.

### MATRIX · correlation

![MATRIX comparing the PIVOT and UNPIVOT branches of TryGetWrappedTable at lines 303 and 306. The selected pair scores 70.8 percent at +12 dB.](docs/images/correlator.png)

Point 78% of the way down the diagonal. Use the arrow keys to align both excerpts on line 303 of `TransformScriptExtraction`. Press **Down** three times to move Y to line 306.

Read the score, then press `]` four times. At [+12 dB](VI.md#gain), the faint streaks brighten. The score for lines 303 and 306 holds at **70.8%**.

Step **Right**, then **Down**, to advance both excerpts one line. Repeat once.

| PIVOT | UNPIVOT | Operation | Correlation |
| ---: | ---: | --- | ---: |
| 303 | 306 | Identify the wrapper | 70.8% |
| 304 | 307 | Retrieve its input table | 69.9% |
| 305 | 308 | Return the input and a path segment | 76.1% |

Both branches return the input table. One labels it `"Pivot"`, the other `"Unpivot"`. Where does the label go?

### SPAN · repeated decisions

Press `q` to leave the matrix. Enter `:decisions ../meta-bi-fbea67c0/MetaDataQuality/Core` and select row 35 with the arrow keys.

![SPAN joining the two calls to TryGetWrappedTable in the extractor, on lines 249 and 334.](docs/images/extractor-span.png)

The bright arc joins two identical tests, 85 lines apart. Press **Enter** to read them side by side. In each pane, follow `wrapped.Path`.

Both callers append the label to the path and continue with the input table. At line 249, `ScanTableReference` is looking for joins. At line 334, `VisitTable` is tracing a join input back to its base tables.

The label survives in two places. Line 283 records the path to the join in `ScopePath`. Line 373 records the path to the base table in `ResolutionPath`.

Use `:corr` to return to the selected arc.

## C# and Git observations

| Question | Instrument |
| --- | --- |
| Where do two revisions diverge? | [`:corr before \| after`](VI.md#structural-correlator) compares two directories or recorded traces. Use `:corr!` to scan while editing. |
| Which calls occur in only one procedure? | [`:steps`](OBSERVATIONS.md#structural-asymmetry) aligns two call sequences. |
| Which handlers surround a call? | [`:failures`](OBSERVATIONS.md#failure-paths) lists enclosing catch and explicit finally regions. |
| Where does a predicate recur? | [`:decisions`](OBSERVATIONS.md#repeated-decisions) groups repeated decisions after renaming local variables. |
| Which scopes mention a name or perform an operation? | [`:mentions` and `:boundaries`](OBSERVATIONS.md#contract-mentions-and-ownership-boundaries) compare supplied names or rules. |
| Which files tend to change together? | [`:companions`](OBSERVATIONS.md#change-propagation) finds historical co-edits. [`:coupling`](OBSERVATIONS.md#change-across-a-boundary) compares edits with and without a selected file. |
| Which consumers use a declaration at each revision? | [`:boundary`](OBSERVATIONS.md#boundary-history) follows direct bindings through local Git history. |
| Who already called this method? | [`:semantic`](OBSERVATIONS.md#semantic) connects it to earlier calls in the same file and retained calls in untouched files. |

Press `q` to leave SPAN, then **Ctrl+Shift+E** to return to PowerShell. Retrieve the same two calls by name from the [machine-readable report](OBSERVATIONS.md#command-line-operation).

```powershell
$core = '..\meta-bi-fbea67c0\MetaDataQuality\Core'
$report = .\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- decisions $core |
    ConvertFrom-Json
($report.rows | Where-Object label -like '*TryGetWrappedTable*').cells.sites |
    Select-Object line, text
```

## Instrument specimens

### CARRY · remaining uses

How wide should the table in the [first Vi session](#first-run-in-vi) be? In the `VI.md` source pane, load the [flow instruments](OBSERVATIONS.md#local-flow) and select the Markdown layout routine.

```text
:runtime vi-flow
:carry src/T80/Markdown | 5
```

![CARRY showing five inputs to T80's Markdown table layout routine. The bright column marks the row enumeration at line 23.](docs/images/flow-layout.png)

Read from left to right in source order. Five ribbons cross the bright column where `Layout` takes the next row. Each strand ends at a use of the variable. Point at `natural` and `word` to see the two measurements made at [lines 37 and 38](src/T80/Markdown/MdTable.cs#L37-L38). One records the longest line in a column, the other its longest unbroken run.

Press `v` to switch to the source graph and back. The selected pair stays in place. Press `q` to return to Vi.

### FORK · alternative paths

In [MetaWeave](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Tables.cs#L409-L445), five inputs reach two implementations of a join. With `meta` beside the T80 repository, run `:fork ../meta/MetaWeave/Script/Execution` and select `ExecuteJoin`.

![FORK tracing five inputs through the hash join guard and the continuation to their source lines. The selected strand ends at line 428.](docs/images/flow-sankey.png)

Follow `predicate`. Line 411 passes it to `TryExecuteHashJoin`. If the call returns a result, the method exits. Otherwise line 428 passes the same predicate to the evaluator inside two nested loops. Band width counts source references.

Do the two paths agree?

### PAIR · observed results

At the T80 PowerShell prompt, run the [comparison reader](docs/sc-003/pairs.lisp). It opens the recorded trials directly from this repository.

```powershell
lisp .\docs\sc-003\pairs.lisp
```

![PAIR showing 49 inner joins. The selected comparison of integer 0 and string '1' returns an empty result on the left and ValueKindMismatch on the right.](docs/sc-003/pairs.png)

The centre lists 49 trials in order. Equal results occupy the same height on both margins. Sixteen traces change height when `ON a.Id = b.Id` becomes `ON a.Id = b.Id AND 1 = 1`.

Press **Space** four times to reach [line 19](docs/sc-003/Weave.tsv#L19). The keys are now integer `1` and string `'1'`. The first query succeeds with zero rows. The second reports `ValueKindMismatch`.

[SC-003](docs/sc-003/README.md) repeats the comparison with the hash join disabled. [SC-004](docs/sc-004/README.md) examines two SQL exports that agree until a view in another model is renamed.

## Common Lisp

At the same T80 prompt, run the [binary lens](samples/lens.lisp).

```powershell
lisp .\samples\lens.lisp
```

### LENS · binary microlensing

<picture>
  <source media="(prefers-reduced-motion: no-preference)" type="image/avif" srcset="docs/images/lens-orbit.avif">
  <img src="docs/images/lens.png" alt="Two equal masses orbit in front of a synthetic star field. Five circles mark images of one reference star at a total magnification of 186.86 times.">
</picture>

The crosses mark the two masses. The five circles mark **one star**. Press **Right** once. Three images merge into one. The count falls from five to three and the magnification drops from 186.86 to 73.98. **Left** reverses the step.

Click to move the pair across the sky. Press **Space** to remove the lens. Press it again to restore the field.

Lisp draws the sky once and calculates the image positions and critical curve. The [`:deflect` layer](LISP.md#binary-lens) samples the sky at each display pixel as the masses orbit. Press **Esc** to return to the prompt. The orbit continues in the transcript.

## Common Lisp chart library

From the T80 prompt, run `lisp .\samples\vi-bi.lisp`. In Vi, use `:runtime vi-bi`. The [library](samples/vi-bi.lisp) opens a gallery of 24 charts. Press **Space** for the index. **Page Up** and **Page Down** change charts and retain each selection. The following readings use synthetic data.

### STREAM · volume

![STREAM showing eight series over 18 revisions. Filter is selected and the total rises from 18 to 134.](docs/images/bi-stream.png)

The opening chart follows eight series through 18 revisions. Read the total above each column and the selected series along the bottom. Between revisions 13 and 14 the total falls by two while `Filter` reaches its maximum of 26. Click another band to read its contribution.

### STRATA · displacement

![STRATA showing 22 profiles of 36 samples each. Revision 14 is highlighted across two peaks.](docs/images/bi-strata.png)

Select STRATA in the index or enter `:bi strata` in Vi. Each trace contains 36 samples. Press **Home**, then **End**. The first peak advances eight sample positions and the second advances two. The peaks are six positions closer together by revision 22.

### REPEAT · paired positions

With the library loaded, enter `:vnew` in Vi, insert the following form and press **F5**.

```lisp
(bi :repeat
    (loop for i below 144
          collect (list :label (format nil "Sample ~D" i)
                        :from (/ i 144)
                        :to (/ (mod (* 17 i) 144) 144)))
    :title "144 positions   /   x17" :initial 43)
```

![REPEAT linking 144 positions around a circle. The selected arc runs from sample 43 to sample 11.](docs/images/bi-repeat.png)

Positions are measured in turns clockwise from the top. The selected curve joins 43 to 11. Every ninth position maps to itself, producing 16 straight spokes. Change the multiplier to `8` and run the form again. Only the top spoke remains.

The [chart manual](BI.md) gives the row format for each plot and describes how to link selections across views with a shared cursor.

## Programming instruments

Vi and the Lisp editor share a Lisp image in each window. Press **Ctrl+Shift+L** at the prompt for the Lisp editor. The PowerShell command `lisp path` runs a file in the same window. In Vi, **Space** then `e` evaluates the enclosing form, **Ctrl+Enter** evaluates the selection or current line and **F5** evaluates the whole buffer. Use `-Lisp` to open a file as text or `-Run` to evaluate it with your account's permissions.

| Interface | Operation |
| --- | --- |
| [Panels](LISP.md#instruments-as-values) | `text` and `dim` produce VGA lines. `row` divides the width. `stack` reserves text rows and distributes the remaining height. |
| [Drawing](LISP.md#vector-scope) | `plot` supplies a raster for `dot` and `line`. `scope` draws vector layers with independent intensity, transformations and rotation. Paths, curves and point clouds scale with the display. |
| Live input | `(live paint receive)` retains a display function and a receiver for `(key x y part)`. A click supplies the panel name and logical coordinates. `operate` delivers an event from Lisp. `snapshot` captures the display. |
| [Correlation](samples/vi-correlator.lisp) | Supply a comparison function in Lisp. Run a [background search](VI.md#ranked-investigations) to rank differences between similar passages. |
| [Editor commands](VI.md#interactive-lisp-commands) | `vi-bind` assigns a key sequence. `vi-command` installs a command. Interactive commands can read the selection, replace text and update the status line. |

For a working extension, enter `:runtime vi-tasks` in Vi. In a Markdown checklist, `]t` visits the next open item and `gt` changes its state. Read the [extension](samples/vi-tasks.lisp) to see how it binds the keys and updates the status line.

### Run without a window

From the repository root, repeat the **Right** and **Left** steps from LENS in a fresh Lisp image.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\lens.lisp right left
```

The [runner](LISP.md#operate-without-a-window) prints the initial panel tree and one reading per event. Follow the `IMAGES` column through the three readings. It starts at five, drops to three and returns to five.

## Terminal and transcript

At the T80 prompt, open a still frame from the same orbit.

```powershell
view .\docs\images\lens.png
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

[Terminal](TERMINAL.md) · [Vi](VI.md) · [Common Lisp](LISP.md) · [Charts](BI.md) · [Structural Correlator](VI.md#structural-correlator) · [Source observations](OBSERVATIONS.md) · [Shell link](LINK.md)
