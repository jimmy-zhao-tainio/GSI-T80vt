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
| Complete commands | Type `:runt` and press **Tab**. Add a space and `vi-`, then use **Tab** and **Shift+Tab** to cycle through [runtime names](VI.md#command-completion). |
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

Press `q` to leave SPAN, then **Ctrl+Shift+E** to return to PowerShell. Retrieve the same two calls by name from the [machine-readable report](OBSERVATIONS.md#command-line-operation).

```powershell
$core = '..\meta-bi-fbea67c0\MetaDataQuality\Core'
$report = .\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- decisions $core |
    ConvertFrom-Json
($report.rows | Where-Object label -like '*TryGetWrappedTable*').cells.sites |
    Select-Object line, text
```

The report lists lines 249 and 334. Both paths preserve the label. So far we have traced a join without executing one.

## SQL execution

### FORK · alternative paths

In [MetaWeave](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Tables.cs#L409-L445), the same join can run as a hash lookup or a pair of nested loops. Check out the revision used for the recorded trials.

```powershell
git clone --no-checkout https://github.com/jimmy-zhao-tainio/meta.git ..\meta-fedb9d89
git -C ..\meta-fedb9d89 switch --detach fedb9d89
```

Press **Ctrl+Shift+E** to return to Vi. Switch back to the manual and load the [flow instruments](OBSERVATIONS.md#local-flow).

```text
:b VI.md
:runtime vi-flow
:fork ../meta-fedb9d89/MetaWeave/Script/Execution
```

Select row 2, `ExecuteJoin`. Five inputs reach both paths.

![FORK tracing five inputs through the hash join guard and the continuation to their source lines. The selected strand ends at line 428.](docs/images/flow-sankey.png)

Follow `predicate`. Line 411 passes it to `TryExecuteHashJoin`. If the call returns a result, the method exits. Otherwise line 428 passes the same predicate to the evaluator inside two nested loops. Band width counts source references.

Do the two paths agree?

### PAIR · observed results

Press `q` to leave FORK. In the same Vi session, open the [recorded joins](OBSERVATIONS.md#paired-results).

```text
:pair docs/sc-003/Weave.tsv
```

The left margin records `ON a.Id = b.Id`. The right records `ON a.Id = b.Id AND 1 = 1`. Each trace passes through one of 49 trials down the centre. Equal results meet the margins at the same height. Sixteen traces change height.

Press **Space** four times to compare integer `1` with string `'1'`.

![PAIR in Vi. The highlighted trace connects an empty result in A with ValueKindMismatch in B. Both readings come from line 19 of Weave.tsv.](docs/images/pair.png)

A returns zero rows. B reports `ValueKindMismatch`. Press **Enter** to inspect [line 19](docs/sc-003/Weave.tsv#L19). Use `:corr` to return to the same trace.

[SC-003](docs/sc-003/README.md) repeats the comparison with the hash join disabled. Across 306 trials, the number of disagreements falls from 68 to zero.

### CARRY · remaining uses

Adding `AND 1 = 1` changed the result of a join. Can importing **zero items** change the result of another import?

Press `q` to leave PAIR. Switch back to the manual and run CARRY on the [same Meta-BI checkout](#boundary-history).

```text
:b VI.md
:carry ../meta-bi-fbea67c0/MetaTransform/Script/Sql
```

Select row 4, `ImportSqlCodeBatch`. Read from left to right. The parser and builder are both in place when the loop asks for its first request.

![CARRY showing the parser and builder crossing the request loop at line 77. The builder reaches the checkpoint, the parser call and the rollback.](docs/images/flow-ribbon.png)

The bright column marks line 77. Each strand ends at a use of the variable. Follow `builder` to the checkpoint at line 82. Between those two lines the caller can run code while supplying the first request.

In [SC-004](docs/sc-004/README.md), that code imports a view into a second model. Renaming the second model’s view changes the SQL exported from the first. [SC-005](docs/sc-005/README.md) removes the view altogether and imports an empty batch.

Run the empty import while reading the first request and the outer import [fails](docs/sc-005/Original.tsv#L12). Move it to the check for a second request and the same import [succeeds](docs/sc-005/Original.tsv#L15).

Press `q` to leave CARRY and **Ctrl+Shift+E** to return to PowerShell.

## Observation commands

Load [`:runtime vi-observe`](OBSERVATIONS.md) for source and history queries and [`:runtime vi-flow`](OBSERVATIONS.md#local-flow) for FORK, CARRY and PAIR.

| Question | Instrument |
| --- | --- |
| Where do two revisions diverge? | [`:corr`](VI.md#structural-correlator) compares directories or recorded traces. Use `:corr!` to scan while editing. |
| Which calls occur in only one procedure? | [`:steps`](OBSERVATIONS.md#structural-asymmetry) aligns two call sequences. |
| Which handlers surround a call? | [`:failures`](OBSERVATIONS.md#failure-paths) lists enclosing catch and explicit finally regions. |
| Where does a predicate recur? | [`:decisions`](OBSERVATIONS.md#repeated-decisions) groups repeated decisions after renaming local variables. |
| Which scopes mention a name or perform an operation? | [`:mentions` and `:boundaries`](OBSERVATIONS.md#contract-mentions-and-ownership-boundaries) compare supplied names or rules. |
| Which files tend to change together? | [`:companions`](OBSERVATIONS.md#change-propagation) finds historical co-edits. [`:coupling`](OBSERVATIONS.md#change-across-a-boundary) compares edits with and without a selected file. |
| Which consumers use a declaration at each revision? | [`:boundary`](OBSERVATIONS.md#boundary-history) follows direct bindings through local Git history. |
| Who already called this method? | [`:semantic`](OBSERVATIONS.md#semantic) connects it to earlier calls in the same file and retained calls in untouched files. |
| Which inputs reach both paths? | [`:fork`](OBSERVATIONS.md#local-flow) traces a guard and its continuation. |
| Which values cross an enumeration? | [`:carry`](OBSERVATIONS.md#local-flow) follows locals into the loop body. |
| Which trials returned different results? | [`:pair`](OBSERVATIONS.md#paired-results) compares two recorded outcomes per input. |
| Which changes were outside the plan? | [`:runtime expect`](OBSERVATIONS.md#expect) checks a receiver inventory against permitted changes and required results. |

## Common Lisp

T80’s built-in Common Lisp graphing library draws [live networks](LISP.md#live-networks), [sampled traces](GRAPH.md) and [36 chart types](BI.md#gallery). In a [linked dashboard](BI.md#linked-charts), select a row in one chart to follow it through the others, even when the sort order changes.

### NETWORK · exchange circuits

At the T80 prompt, connect 1,949 stations across [17 exchanges](samples/network.lisp).

```powershell
lisp .\samples\network.lisp
```

<a href="https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/07a5c4c0b631fa29ffbad371d67b3a38b4aef204/docs/images/network-views.webm" title="Download the 60 fps WebM">
  <picture>
    <source media="(prefers-reduced-motion: no-preference)" type="image/avif" srcset="docs/images/network-views.avif">
    <img src="docs/images/network.png" alt="Selecting station 01.000 reveals its links across the network. HOPS traces a three-hop route from that station to 04.035.">
  </picture>
</a>

The [recording](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/07a5c4c0b631fa29ffbad371d67b3a38b4aef204/docs/images/network-views.webm) starts in [FORCE](docs/images/network.png) at +6 dB. Press `]` twice to match it. **B** switches between curved and straight links. Press **R** to restore 0 dB.

In [FAN](docs/images/network-fan.png) (**2**), press **Right** once to select [station `01.000`](docs/images/network-links.png). The status line reads `38 LINKS` and `25 SPOKES`. Follow the long diagonal from the lower left to `15.000` in the upper right. Those stations are one hop apart. Press **R** to clear the selection.

Switch to [BUNDLE](docs/images/network-bundle.png) (**3**) and press **X**. Of the 5,121 circuits, 281 run between exchanges. Press **G**. The 1,949 stations collapse to 17 points. The counter still reads 281.

Press **G** and **X** again to restore the full network. In [HOPS](docs/images/network-hops.png) (**4**), `01.000` is now at the centre. Each ring adds one hop. Click a station to trace its route. The recording follows [three hops to `04.035`](docs/images/network-route.png). Press **H** to make the selected station the new centre.

Press **1** to return to FORCE. **A** adds an exchange. **D** withdraws it. **Esc** returns to the prompt with the network still running in the transcript.

## Programming instruments

Type `lisp` at PowerShell for a [Common Lisp prompt](LISP.md#console), or press **Alt+V** to open it with the clipboard ready to edit. Press **Enter** to evaluate. The prompt, Vi and the Lisp editor share one Lisp image per window.

Press **Ctrl+Shift+L** at the prompt for the Lisp editor. The PowerShell command `lisp path` runs a file in the same window. In Vi, **Space** then `e` evaluates the enclosing form, **Ctrl+Enter** evaluates the selection or current line and **F5** evaluates a Lisp buffer. In a [live Markdown document](VI.md#live-documents), **F5** runs the current Lisp block and places its result in the preview. Use `-Lisp` to open a file as text or `-Run` to evaluate it with your account's permissions.

| Interface | Operation |
| --- | --- |
| [Panels](LISP.md#instruments-as-values) | `text` and `dim` produce VGA lines. `row` divides the width. `stack` reserves text rows and distributes the remaining height. |
| [Drawing](LISP.md#vector-scope) | `plot` supplies a raster for `dot` and `line`. `scope` draws vector layers with independent intensity, transformations and rotation. Paths, curves and point clouds scale with the display. |
| [Charts](BI.md) | In Vi, `:runtime vi-bi` opens the gallery. Press **Space** for the index. Use `:runtime dashboard` to follow one selection across four charts. |
| Live input | `(live paint receive)` retains a display function and a receiver for `(key x y part)`. A click supplies the panel name and logical coordinates. `operate` delivers an event from Lisp. `snapshot` captures the display. |
| [Correlation](samples/vi-correlator.lisp) | Supply a comparison function in Lisp. Run a [background search](VI.md#ranked-investigations) to rank differences between similar passages. |
| [Editor commands](VI.md#interactive-lisp-commands) | `vi-bind` assigns a key sequence. `vi-command` installs a command. Interactive commands can read the selection, replace text and update the status line. |

For a working extension, enter `:runtime vi-tasks` in Vi. In a Markdown checklist, `]t` visits the next open item and `gt` changes its state. Read the [extension](samples/vi-tasks.lisp) to see how it binds the keys and updates the status line.

### Run without a window

From the repository root, replay the [empty batch experiment](docs/sc-005/README.md#replay) against both sets of recorded results.

```powershell
.\out\lisp\t80-lisp.exe --run .\docs\sc-005\pulse.lisp
```

The [Lisp runner](LISP.md#operate-without-a-window) prints two readings of 21 schedules each. Under `:DEPARTURES`, the original records three exceptions and the repair records zero.

Add [`--session NAME`](LISP.md#keep-a-headless-image-warm) to retain definitions, datasets, controls and search references across shell commands.

## Terminal and transcript

At the T80 prompt, open a still frame from the network recording.

```powershell
view .\docs\images\network.png
```

Double-click the image to switch between fit and 1:1. The wheel magnifies about the source pixel under the pointer. Press **Enter** to fill the window, then **Q** or **Esc** to bring the shell caret back into view.

| Content | Operation |
| --- | --- |
| Shell text | Drag to select. **Ctrl+C** copies the selection or interrupts the shell when nothing is selected. |
| Text and Markdown | Scroll a focused file. **Alt+Z** toggles wrap. **M** switches a Markdown result between source and formatted text. |
| PNG, JPEG, BMP, GIF | Drag to pan. **R** restores fit. The viewer uses nearest-neighbor sampling. |
| ASCII and binary STL | Drag to rotate, right-drag to pan and use the wheel to zoom. |

`view` accepts paths, wildcards and file objects from a pipeline. `inspect file` starts at window size. **Tab** and **Shift+Tab** move between files during inspection.

`Get-ChildItem . -File -Recurse | inspect` opens the [data inspector](TERMINAL.md#data-inspector). Press **G** to group by directory, **A** to sum file sizes and **T** for a treemap. **L** opens the Lisp expression in Vi. **M** embeds the capture in a live Markdown document.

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

[Terminal](TERMINAL.md) · [Vi](VI.md) · [Common Lisp](LISP.md) · [Numerical methods](MATH.md) · [Graphs](GRAPH.md) · [Charts](BI.md) · [Networks](LISP.md#live-networks) · [Structural Correlator](VI.md#structural-correlator) · [Source observations](OBSERVATIONS.md) · [Shell link](LINK.md)
