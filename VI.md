# Type 80 editor

At a T80 PowerShell prompt, type `vi file` or `vi` for a scratch buffer. `vim` works too. Existing commands keep their names. `Edit-T80` is always available in the built-in PowerShell session. Paths are literal, relative to the shell's working directory. Opening a file never evaluates it.

From another shell, run `.\out\t80.exe -Vi [file]`. It starts a no-profile PowerShell session behind the editor. Ctrl+Shift+E hides or resumes the editor, including unsaved work. While editing, the [shell link](LINK.md) reports `vi` and rejects remote input.

The last `:q` closes the window when T80 started with a file path, `-Vi` or `-Vim`. If you typed `vi` at a T80 prompt, the last `:q` returns to that prompt. With multiple panes, `:q` closes only the active pane.

The block cursor means normal mode. A two-pixel vertical bar means insert mode. Type `i`, enter text, press Esc, then type `:wq` and press Enter. In a scratch buffer, supply a name after `:wq`. Esc also cancels a prefix, a selection or the command line. Use Ctrl+V, Ctrl+Shift+V or Shift+Insert to paste text literally.

The bright status line belongs to the active pane. Click a dim one to focus its pane without moving that cursor. A plus marks an unsaved change. The right edge shows the cursor's file line, VGA column and percentage through the file. Recording a macro shows its register. Commands and messages borrow the bottom row. `:set nostatusline` hides the bars, `:set statusline` restores them and `:set statusline!` toggles them.

## Windows Open with

Run `.\out\t80.exe -RegisterEditor` from the project directory to list **GSI-T80vt** for `.txt`, `.log`, `.ini`, `.md` and `.lisp` in this Windows account. The command leaves the choice of default editor to you.

Right-click a file in Explorer and select **Open with → GSI-T80vt**. To make the choice stick for that extension, use **Open with → Choose another app**, select **GSI-T80vt** and click **Always**. For other file types you can browse to `out\t80.exe` in the same dialog.

Explorer passes one literal path. The file opens in Vi with a no-profile PowerShell session behind it. This also applies to `t80.exe "notes from Monday.txt"`. Opening a Lisp file this way does not evaluate it.

The registration points to the exact executable. If you move the build, run `-RegisterEditor` from the new location. Run `.\out\t80.exe -UnregisterEditor` to remove its registration.

## First flight

From the repository root, run `.\out\t80.exe -Vi .\out\samples\vi-tools.lisp`. Inspect the file first. **F5 runs the buffer with your account's permissions.** This sample defines commands in the current window's Lisp image.

1. Press F5 and wait for `"gu"`. Type `:vnew` and press Enter.
2. Type `i` and paste these lines.

```text
pitch=12
roll    = -5
yaw=  37
```

3. Press Esc, type `:%align` and press Enter. The equals signs now share a column.
4. Type `u` to undo. Type `ggVGga` to do it again through the selection binding.
5. Press Ctrl+W then `h` to return to the source. Change the Lisp function, press Esc and F5, then try it again at the right. `:qa!` discards unsaved work in every pane and buffer.

## Movement and editing

Keys are case sensitive. Counts go before a motion or an operator. `2d3w` deletes six words. `:set jkl;` puts left, down, up and right under `j k l ;`, including directional pane focus. `:set hjkl` restores the default.

| Keys | Effect |
| --- | --- |
| `h j k l` | Left, down, up, right. `j` and `k` move by file lines and keep the desired VGA column. |
| `gj gk`, Down and Up | Move by displayed rows, including continuations of a wrapped line |
| Alt+Z, `:set wrap!` | Toggle word wrap in this pane |
| `0 ^ $` | Start, first nonblank, end of line |
| `w b e`, `W B E` | Next word, preceding word, word end. Capitals use whitespace boundaries. |
| `gg G 42G :42` | First line, last line, line 42 |
| `%` | Match the current or next delimiter on this line. `50%` goes halfway down the buffer. |
| `fx Fx tx Tx` | Find or stop short of x, forward or backward on this line |
| `Ctrl+D/U`, `Ctrl+F/B`, `zz` | Half page, page, center current line |
| `i a I A o O` | Insert, append, insert at first nonblank, append at end, open below or above |
| `d c y` | Delete, change, yank. Follow with a motion or repeat the key for whole lines. |
| `diw ciW daw` | Inner or surrounding word. Use `ci(`, `da[`, `di{` or `ci"` for delimited text. |
| `x X s rX ~ J` | Delete here or before, substitute, replace with X, swap case, join lines |
| `D C S Y` | Delete to end, change to end, change line, yank line |
| `v V` | Select characters or whole lines. Move the other end or choose an object such as `viw` or `va(`, then apply an operator. |
| `p P` | Put after or before. Prefix an operation with `"a` for register a, `"+` for the clipboard, `"_` to discard. |
| `u Ctrl+R .` | Undo, redo, repeat a change. Insert sessions undo as a unit. |
| `qa … q`, `@a`, `@@` | Record into a, stop, replay a, replay the last macro. Macros run synchronous commands. |

Click to focus a pane and position the cursor. Drag across text to enter Visual mode. Both endpoint characters belong to the selection. Shift+click extends it. Double-click selects a word and dragging from a double-click selects whole words. Release the button to keep the selection, then use motions, `y`, `d`, `c` or any other Visual command. Plain yanks such as `y` on a selection, `yiw` and `yy` also copy to the Windows clipboard.

Use `"0p` to put the last plain yank after a delete. For example, `yiw` copies a word, `dd` deletes its line, and `"0p` puts the word. Plain `p` still puts the deleted line.

T80 applies `:set clipboard=unnamedplus` to plain yanks in this window. It starts enabled. Plain deletes, changes and named yanks leave Windows alone. Use `:set clipboard=` for local yanks only and `:set clipboard?` to check the setting. Explicit `"+y` and `"+p` always address Windows.

Hold the pointer beyond a pane edge while dragging to scroll. Moving farther out increases the speed. The wheel and trackpad also extend a drag. The selection stays in the original pane, even across a split.

Outside a drag, a two-finger swipe or wheel scrolls the pane under the pointer without moving the cursor or changing focus. Swipe sideways or hold Shift while turning the wheel to pan across long lines. Typing brings the cursor back into view.

Panes start with wrapping off. Use `:set wrap` to fit text to the pane and `:set nowrap` to pan sideways again. A new split inherits the setting and can then change it independently. Long words can break across rows. Wrapping leaves file contents and line numbers intact. Tabs keep eight-cell stops measured from the start of the file line.

The card still has 256 glyphs. Characters outside its repertoire retain their original file contents.

## Markdown reading mode

The editor opens files as source. In normal mode, press Space then `m` or run `:md` (`:markdown`) to switch the current pane between source and a formatted page. The status line shows `MD`. This works even on an unnamed buffer.

Use `:mdsplit` to read beside the source. Click in the source pane to edit. The reading pane follows unsaved changes and undo, including checklist edits with [`gt`](#interactive-lisp-commands). Each pane keeps its own scroll position. Saving writes the source.

| While reading | Action |
| --- | --- |
| Click, drag, Shift+click | Place the block cursor, select text or extend the selection. Hold a drag beyond the pane to scroll. |
| `h`, `j`, `k`, `l`, arrows | Move across rendered characters and rows. The wheel scrolls independently. |
| `w`, `b`, `e`, `0`, `$` | Move by word or to the first or last character of a displayed row |
| `v`, `V`, `viw` | Select characters, displayed rows or the word under the cursor |
| `y` | Yank the rendered selection into Vi and, by default, copy it to Windows. |
| Ctrl+C, `"+y` | Copy the rendered selection to Windows even when automatic copying is off. |
| Page Up, Page Down, `gg`, `G` | Page through the document or jump to either end |
| `/`, `?`, `n`, `N` | Search the original text, including hidden markup |
| Click a link | Show its destination on the status line |
| Double-click a word | Return to source at the character under the pointer |
| `q` or Esc | Clear a selection. With no selection, return this pane to source. |
| `:q` | Close the pane |

The reading pane copies rendered text. A link contributes its label. A table separates fields with tabs. Paragraphs and code retain their line breaks when a narrow pane wraps them. To copy the Markdown markup, switch to source first.

Headings, quotes, lists, task boxes, code, emphasis and pipe tables use the VGA character grid. Narrow tables stack the fields of each record. Images show their label or destination. T80 displays HTML as text and never follows links or loads images while reading. Buffers above 2,097,152 UTF-16 units and pages too large to lay out stay in source mode.

In the shell, `view` opens `.md` and `.markdown` files formatted. Focus the result and press `m` to switch views. Both the shell and editor use [Markdig](src/T80/Markdown/Markdig.LICENSE.txt) to parse Markdown.

### Live documents

Open [Beats.md](samples/Beats.md) in Vi. Search for `/(graph` and press **Enter**, then **F5**. The source stays on the left. The preview places the instrument between the two paragraphs. Press **F6** to take control of it.

![Beats.md in Vi with the Lisp source on the left and the 15 Hz trace selected at half a second on the right.](docs/images/live-document.png)

Press **Up** or **Down** to change frequency. **Left** and **Right** move the sample cursor. **Space** overlays all 25 traces. Press **q** to return to the source. Change `:selected 12` to `:selected 24` and press **F5**. At the same instant, the reading rises from zero to one.

| Control | Operation |
| --- | --- |
| **F5** or `:cell` | Evaluate the Lisp block under the caret. Reuse an existing preview or open one beside the source. |
| **F6** | Transfer control between the current block and its result |
| Click a result, or **Enter** on it in the preview | Operate the result in place. The status line reads `LIVE`. |
| **q** or **Esc** while live | Return control to Vi |
| `:cell!` | Remove the result and show the code again |

Use a top-level fenced block marked `lisp`, `common-lisp` or `cl`. Both backticks and tildes work. In a `.md` or `.markdown` file, F5 runs only the block at the caret. In a scratch buffer, use `:cell` for the same operation. For example, paste these three lines into a new buffer.

````markdown
```lisp
(graph '(12 17 9 23 14 19))
```
````

Blocks share the window's [Common Lisp image](LISP.md#console). A block can define data or functions for later blocks. Relative paths start in the document's directory. Ordinary return values appear as text. Graphs, networks and other instruments retain their controls.

Opening, editing, scrolling and resizing never run a block. Run only trusted code. It has your account's permissions. Editing a block removes its result. Editing surrounding prose moves the result with the block. Saving writes just the Markdown source. Resetting the Lisp image clears the results.

## AI in the editor

Open [Calibration.md](samples/Calibration.md) and press Space then `m`. In that reading pane, enter

```plaintext
:ai plot the relative deviations of these three receivers
```

For a layout change, try `:ai could you please split and enter md mode` in a source pane. Codex runs `:mdsplit` and sees the resulting pane layout. The source and formatted view stay on screen. Enter `:ai` without a question to read its reply.

Codex can inspect pane state and mappings, focus a pane, run an Ex command and send editor keys. Each action reports the updated state. Lisp calls track the newly focused pane. For example, `:ai go back to the source pane, turn off wrap there and move to West` keeps the preview open.

T80 sends the question with the active buffer, including unsaved edits. A visual selection or a line range such as `:5,9ai compare these rows` narrows the initial text. T80 sends a labelled excerpt around the cursor for input longer than 131,072 UTF-16 units. Questions can contain up to 8,192 units. The request also includes the pane layout, filenames, cursor positions, status fields, modified state, display modes and names of loaded interactive commands.

**Use this with trusted material.** Codex can operate the editor, including opening and saving files, and call Common Lisp in the running image. Lisp can read the entire buffer, including text outside a selection, and runs with your account's permissions. Its return values go back to Codex. The editor asks Codex to treat the document as data. That instruction does not sandbox Lisp.

Each question starts a fresh, ephemeral Codex thread. The Lisp image persists across calls and questions. T80 uses the locally signed-in Codex desktop executable, then looks for `codex.exe` on PATH. Set `T80_CODEX` to an absolute executable path before starting T80 to override discovery. The executable needs app-server support for dynamic tools. The [PowerShell command](LINK.md#call-a-codex-thread-from-powershell) keeps its separate conversation binding.

| Command | Effect |
| --- | --- |
| `:ai question` | Start a request in the background. A spinner turns beside `AI` in the active status line. |
| `:ai` | Retrieve the last answer or an instrument that finished while you were editing. |
| `:aicode` | Open the successful Lisp forms from the last completed request as source. |
| `:aistop` | Cancel the request and interrupt its active Lisp evaluation. |
| `q` or Esc | Close a clean, unnamed Markdown answer pane. |
| `:w report.md` | Save the answer as Markdown, including chart data. |

Short comparisons can use a fenced `t80-bars` block. Put the units above it and write one signed decimal followed by a label per line. The Markdown renderer draws up to 128 bars around a shared zero line. For interactive plots the Lisp image can return a [live instrument](LISP.md#source-and-results). Press F6 to return to the editor.

From a source pane, ask for a change or an operation on a loaded extension. For example, load `:runtime vi-tasks` and ask `:ai use next-task and task to mark the first unfinished item done`. The Lisp call `(vi-run-command "task")` invokes that command in the same editor transaction.

Native editor commands take effect immediately and follow the usual undo rules. Consecutive Lisp calls share staged edits. T80 applies these together before the next native action or when the request succeeds. One `u` undoes that group. Markdown reading mode rejects source edits.

If you type or switch panes while waiting, T80 rejects further operations on the old state and discards any pending edits. Look for `AI READY` and use `:ai` to see the response. Cancellation leaves completed actions, saved files, Lisp definitions and bindings in place.

## Search and substitution

`/needle` searches forward and `?needle` searches backward. Enter accepts the search. `n` repeats it and `N` reverses it. Both wrap. `*` and `#` search for the whole word under the cursor, forward or backward. `:set ic` ignores case and `:set noic` restores case sensitivity.

A search leaves the cursor on the first character in Normal mode. After `/document` and **Enter**, use `ygn` to yank exactly `document`, even inside `documentary`. Use `yiw` for the whole word or `yy` for the line.

`gn` selects the match under the cursor or the next match. `gN` searches backward. In Visual mode these extend the selection. Use `dgn` to delete a match or `cgn` to change it. After **Esc**, `.` repeats the change.

In `:`, `/` and `?`, edit with Left, Right, Home, End, Backspace and Delete. Ctrl+W erases the preceding word and Ctrl+U erases back to the prompt.

Patterns and replacements are literal. `:s/old/new/` changes the first match on the line. `:2,8s/old/new/g` changes every match on lines 2 through 8. `:%s|a/b|c/d|gi` replaces every occurrence of `a/b` with `c/d` throughout the buffer, ignoring case. With a selection, `:s` works inside it. Escape the delimiter with a backslash or choose a different delimiter.

## Command completion

Type `:runt`, press **Tab**, then type a space and `vi-`. The line above the prompt lists matching runtimes. **Tab** and **Shift+Tab** cycle in either direction. A click fills the command line. **Enter** runs it. **Ctrl+E** restores the text entered before cycling. **Esc** cancels the command.

![Runtime names above the Vi prompt with vi-correlator selected](docs/images/vi-completion.png)

Command names follow the live Lisp bindings. After `:runtime vi-tasks`, try `:next-t` and press **Tab**. Completion also reads `:set` options, buffer names and history selectors. Use **Tab** for paths after `:source`, `:write`, `:wq`, `:x` and `:corr`. The [file explorer](#file-explorer) handles `:e`, `:sp` and `:vs`.

## Command history

Type `:set` and press **Up** to recall the last command beginning with `set`. Press **Down** past the newest match to return to your draft. Up and Down match the text before the caret in `:`, `/` and `?`.

| Normal mode | Operation |
| --- | --- |
| `@:` | Repeat the last Ex command entered in this window. A count repeats it that many times. |
| `q:` or `:history` | Edit command history in a split |
| `q/` or `q?` | Open the same search history for a forward or backward search |
| `:history : set` | List commands beginning with `set` |
| `:history / error` | List searches beginning with `error` |

The caret starts on the newest entry. Move with `k` or `gg`, search with `/` and edit the line as usual. In Normal mode, **Enter** runs that line in the original pane. **Esc** or `q` discards the split. Only the submitted line enters history. For example, after `:set wrap`, type `q:`, then `A!`, **Esc**, **Enter** to run `:set wrap!`.

Each new window reads the last 100 distinct commands and 100 distinct searches from `%LOCALAPPDATA%\GSI-T80vt\vi-history`. T80 stores them as plain UTF-8 text. Put a space after the colon (`: set wrap`) to keep a command in this window only. Entries longer than 4,096 UTF-16 units are skipped.

Use `:history! :` to clear commands, `:history! /` to clear searches or `:history!` to clear both. This clears the current window and the saved record. Other open windows retain their own lists.

Common Lisp supplies the rows of the split. See [programming the history window](LISP.md#vi-history).

## Panes, files and buffers

| Command | Effect |
| --- | --- |
| `:split` or `:sp`, `:vsplit` or `:vs` | Divide the current box horizontally or vertically. An optional path opens a different file. |
| `:new :vnew :enew` | Scratch buffer below, to the right, or in this pane |
| Ctrl+W then `h j k l`, `w W` | Focus a neighbor, cycle forward or backward |
| Ctrl+W then `s v c o` | Split, vertical split, close, keep only the current pane |
| `:only` | Close other panes. Their buffers stay available. |
| `:ls :b 2 :bn :bp` | List buffers, visit buffer 2, next, previous. `%` marks the active buffer, `+` an edit. |
| `:e [path]` | Open a file or reload the current file. `:e!` discards local changes on reload. |
| `:w [path] :wa` | Write to the current or supplied name, write changed buffers |
| `:wq :x ZZ` | Write and close. `:x` and `ZZ` skip an unchanged file. |
| `:q :qa :wqa` | Close this pane, close all, write changed buffers and close all |
| `:q! ZQ :qa!` | Force close, or discard all unsaved buffers with `:qa!` |

Panes share edits and undo history when they show the same buffer. They have independent cursors and scroll positions. Commands resolve relative filenames against the active file's directory. Scratch buffers inherit a directory. Spaces inside a filename are literal. `:w name` adopts the new name. The editor checks the original file for external changes before writing. `:w!` explicitly permits replacement. A write failure leaves the editor open.

New files use UTF-8 without a BOM and LF. The editor also reads UTF-8, UTF-16 and UTF-32 with a BOM. It preserves existing encodings and line endings, including mixed endings. New line breaks use the first style found in the file. A file can end without a newline.

## File explorer

Type `:e ` and press Tab. The explorer starts in the active buffer's directory. Start with `:e ..\src\View` and press Tab to filter that directory for names containing `View`. The same picker works with `:edit`, `:sp`, `:split`, `:vs` and `:vsplit`.

Type to narrow the list. Matching ignores case and treats punctuation literally. The directory strip shows the current path and selection count. The other columns show bytes and local modification time when space permits.

| Key or gesture | Action |
| --- | --- |
| Up, Down, Tab, Shift+Tab, wheel | Move the highlight |
| Home, End, Page Up, Page Down | Jump through the list |
| Right, Left | Enter a directory or visit its parent |
| Backspace, Ctrl+U | Remove a character or clear the filter. Backspace on an empty filter goes up. |
| Click, double-click | Select, open |
| Enter, Esc | Open, cancel |

Opening uses the original command and records its quoted path in history. Normal checks for unsaved changes apply. Take care with `:e!`, which explicitly permits discarding edits.

## Source observations

Load `:runtime vi-observe` in a C# buffer. Use `:steps A | B` to align direct calls in methods A and B, `:failures A` for the enclosing handlers and `:decisions .` for [repeated decisions](OBSERVATIONS.md#repeated-decisions). Left and Right select evidence within a finding. Enter opens the selected source pair. Use `:corr` to return or to display a completed query marked `CORR READY`. The [instrument manual](OBSERVATIONS.md) covers the other observations and headless operation.

For [change across a boundary](OBSERVATIONS.md#change-across-a-boundary), run `:coupling . | src/T80/Vi/ViDesk.cs | src/T80/Vi` from the T80 project directory. Each row compares edits outside Vi during changes to ViDesk and during other work in Vi. Use Up and Down to choose a file, Left and Right to select a commit, Space for the log and `n` for coverage. Press `q` to leave and `:corr` to return. Append `| full-commit-id` to repeat a reading at a fixed revision.

Use `:boundary . | src/T80/Vi/Rope.cs#Rope.Replace | HEAD | 4` to inspect [boundary history](OBSERVATIONS.md#boundary-history). Each column represents one commit. Press `f` for FIELD to follow a relationship across commits or `s` for SPECTRUM to locate clusters within a file. Select a mark to read a use and its declaration, Space to compare revisions and Enter to open their historical source in Vi. Use `:corr` to return to the same display.

On an added call in FIELD or SPECTRUM, run `:runtime vi-semantic` and then `:semantic`. [SEMANTIC](OBSERVATIONS.md#semantic) connects the call to earlier uses in the same file and retained uses in untouched files. Page Down selects an earlier use. Right selects a retained use. Enter opens the historical pair.

## Structural Correlator

Run `:corr .` in a source directory. Both axes follow the same files and lines in the same order. The white diagonal pairs each location with itself. A parallel streak means a run of similar expressions occurs elsewhere. Move over it to read the two excerpts. The line numbers refer to the original files.

| Command | Operation |
| --- | --- |
| `:corr .` | Index the active buffer's directory again. An explicit path may name one file or a directory. |
| `:corr old \| new` | Compare two folders, for example two checked-out revisions. X is the reference and Y is the comparison. |
| `:corr before.trace \| after.trace` | Compare two line-oriented text recordings in their original order. |
| `:corr! .` | Scan in the background. Keep editing. A qualifying result leaves a gap count on the active status line. |
| `:corr` | Recall the last map with its zoom, selection and gain. With no previous map, scan the current directory. |
| `:corrstop` | Cancel indexing and release the map. |

`:correlate` is the long form. If you type during a foreground scan T80 leaves you in the editor. Each map is a snapshot of files on disk. Save and rescan to include edits.

| Control | Operation |
| --- | --- |
| Pointer, arrows, `h j k l` | Inspect an X,Y pair. Arrow keys move one indexed line. The `jkl;` setting applies. |
| Wheel, drag | Magnify around the pointer, pan |
| `+`, `-`, `0` | Zoom at the selected point, zoom out, fit the axes |
| `[`, `]`, Ctrl+wheel, `g` | Lower or raise display gain by 3 dB, adjust continuously with a trackpad, reset to 0 dB |
| Tab | Cycle the requested comparison, structure, tokens, shape, context and names |
| `n`, `N` | Next or previous candidate gap |
| Enter, double-click | Open X on the left and Y on the right in ordinary Vi panes |
| `q`, Esc | Return to the editor |

### Gain

*Increasing the gain may reveal additional defects in the source material. It does not introduce them.*

The range is -24 to +36 dB. At +12 dB faint structures are nearly four times as bright. Strong responses saturate at white. Gain follows scoring and the display curve, before conversion to eight-bit intensity. It leaves the score, search results and source coordinates unchanged.

### Reading a gap

Suppose sixteen routines call `Begin`, `Validate`, `Commit` while a seventeenth goes straight from `Begin` to `Commit`. The search looks for the same two neighbors with one intervening step in the reference. That step must have a strict majority over alternatives and direct adjacencies, with at least three examples by default. Press `n` to put X on the step and Y on the first line after its possible omission. The status shows the number of supporting examples. Press Enter to inspect both locations. A changed target line stops the jump.

These are leads for inspection. Different code can be intentional. The search uses normalized line sequences within each file, independent of display gain and the selected similarity function.

### Vi Lisp

Run this form in Vi with Space then `e`, or use `:lisp` for one line.

```lisp
(correlate (source-tree ".")
           :normalize '(whitespace comments local-identifiers)
           :compare 'expression-structure)
```

Add `:against (source-tree "../previous")` for a second axis, `:support 8` for eight witnesses, `:background t` for a background scan or `:gain 12` to start at +12 dB. Add `literals` to the normalization list to abstract numbers and strings. Use `:normalize nil` to keep spellings, spacing and comments.

The four channels compare normalized tokens, operator and expression shape, nearby lines, and original names. Each uses Dice similarity of compact binary feature sets. Use a preset such as `'tokens`, `'shape`, `'context` or `'names`, or pass four nonnegative integer weights in that order. The default mix is `'(3 4 5 0)`. A channel empty on both sides drops out of the weighted mean.

A four-argument Lisp function can instead return a score between zero and one. The worker samples the function at nine values per channel, including both endpoints. A pair of empty sets scores one on that channel. The renderer looks up the nearest sample, keeping Lisp off the drawing path. For example, suppress the self-diagonal and look for changes surrounded by similar code.

```lisp
(correlate (source-tree ".") :gain 12
  :compare (lambda (tokens shape context names)
             (declare (ignore names))
             (* context context (- 1.0d0 (* tokens shape)))))
```

Review [vi-correlator.lisp](samples/vi-correlator.lisp) and load it with `:runtime vi-correlator`. It adds `:divergence [path]` for this comparison and `:omissions [path]` for a background search with eight witnesses.

### Ranked investigations

Load `:runtime vi-correlator` and issue `:departures .` in the directory to examine. The command returns a search reference and stores it in `*departures*`. Continue editing. Use `:finding 1` for progress or the strongest remaining result, `:finding 2` for the next. The message gives an occurrence reference, score, pair count and coverage. Use `:corrvisit S0123456789.F1.M1` with the returned reference to open the two lines. Use `:corr` to see the same point on the map.

For example, if sixteen receivers call `Validate` and one calls `Record` between the same steps, the omission count can be zero. The sample ranks differing expressions in similar surroundings. All sixteen comparisons with the exception can occupy one place.

```lisp
(setf *departures*
      (corr-search "." :compare #'context-disagreement :minimum 0.7d0 :count 20))
(corr-status *departures*)
```

The comparison, normalization and source paths are fixed at submission. The background job reads each file from disk once during indexing. It keeps those indexed lines and the original comparison even if the buffer, Lisp definition or displayed map changes. Use `:against "other"` for a second tree. The score threshold is inclusive and defaults to 0.8. The default page holds 20 families. The map and the search use the same individual line scores. A custom function uses the nearest eighth on each channel, rounding ties up, followed by the stored eight-bit score divided by 255.

After completion, evaluate these forms individually. Keep the occurrence reference when sharing a pair.

```lisp
(defparameter *family* (first (getf (corr-page *departures*) :families)))
(defparameter *pair* (getf *family* :representative))
(corr-inspect *pair*)
(corr-members (getf *family* :ref) :offset 0 :count 16)
(corr-dismiss *pair*)
(corr-page *departures*)
(corr-undo *pair*)
(corr-visit *pair*)
```

#### References and operations

Vi Lisp returns keyword property lists, lists and scalar values. State and coverage values are strings. On the Codex bridge, start with `t80_lisp` and the same `corr-search` form. Later turns can recover search references from `t80_editor` state. Use its `search` operation with the following values for JSON results. Substitute the returned references for S, F and M.

| Vi Lisp | Bridge value | Result |
| --- | --- | --- |
| `(corr-status s)` | `status S` | Phase, counts, coverage and elapsed milliseconds |
| `(corr-page s :offset 0 :count 20)` | `page S 0 20` | Ranked families with source ranges, representative, score, counts and reason |
| `(corr-members f :offset 0 :count 20)` | `members F 0 20` | All occurrences in original score order, including dismissed ones, paged |
| `(corr-inspect m)` | `inspect M` | Exact occurrence reference, four raw channels, score and numbered excerpts |
| `(corr-dismiss f)` | `dismiss F` | Set aside a family. Supply M instead for one occurrence |
| `(corr-undo f)` | `undo F` | Restore that decision. Individual decisions survive a family dismissal |
| `(corr-visit m)` | `visit M` | Open both sources and retain the map for recall |
| `(corr-cancel s)` | `cancel S` | Stop a running search and retain its cancelled status |
| `(corr-release s)` | `release S` | Stop work and expire the search and its references |

A family reference such as `S0123456789.F1` follows the strongest active occurrence. Its suffix is permanent even when its rank changes. A member such as `S0123456789.F1.M3` always selects the same coordinates, including after dismissal. Re-read the same page after a dismissal to fill the vacancy. Offsets start at zero. Counts are limited to 256 per page. Page count zero uses the original search count.

Only a visit moves the crosshair or opens panes. Both target lines must still match on disk and in any open buffers. Inspection reads the frozen source, with up to two indexed neighbors on either side. Each excerpt line carries its original line number, length in UTF-16 units and a truncation flag. The text field holds up to 1,024 units. A search-only AI turn leaves its reply available through `:ai`. Searches belong to the window. Release them when finished. A recalled map remains available until replaced or closed with `:corrstop`.

#### Ranking and coverage

A streak joins consecutive qualifying pairs one indexed line down and across within the same two files. Repeated streaks of the same length join when one location is shared and the other normalized passage repeats, or when both normalized passages and their immediate flanks repeat. These links are transitive. Grouping uses ordered line fingerprints. Each family's strongest active pair sets its rank. Ties use ascending X and then Y in index order. A self-comparison uses X less than Y. Distinct axes retain both directions and equal coordinates.

While the job is `running`, order is provisional. The full ranked list becomes available together after grouping, before pagination. A `complete` search with zero families is distinct from `cancelled`, `expired` and `failed`. Check `:error` on failure. The `:gaps` count comes from the independent omission detector.

Compare `:visited` with `:total` for the indexed axes. Coverage is `pending` before indexing finishes, `partial` during work, `exact` for all eligible pairs or `sample` for a completed subset. The search walks diagonals in a fixed dispersed order, starting at equal coordinates across trees or one line apart within a tree. It stops at 256,000,000 comparisons or 1,048,576 qualifying pairs. The last diagonal may be partial. Unvisited pairs may change ranks, extend streaks or supply more witnesses. `:matched` counts pairs before grouping, `:found` counts families and `:remaining` counts visible families. Check `:skipped` separately. `:skipped-inputs` gives paths and reasons for up to eight skipped entries per axis.

For a [full pass](OBSERVATIONS.md#full-correlation-pass), add `:exhaustive t` to `corr-search` or specify a worker count from 1 through 16. The complete pair space becomes the budget. The pass fails if more than 1,048,576 pairs qualify. All workers contribute to the same grouping and ranking. Check `:coverage`, `:workers`, `:error` and `:skipped` in the status.

### Scope

The index uses lexical patterns. It approximates local identifiers without resolving bindings. Blank and delimiter-only lines drop out. At overview scale each pixel compares groups of lines using locally prominent features. Zooming in reaches individual lines. The displayed percentage always uses the selected line pair. OpenGL computes the visible matrix. A software path supplies the same display on machines without a suitable driver.

Tree scans use ordinal depth-first order across common code, log, trace and text extensions, excluding links and common build, dependency and VCS directories. Each axis is limited to 1,000,000 indexed lines, 32,768 candidate files, 64 directory levels and 128 MiB of input, with up to 8 MiB per file. An explicit file may use any extension and up to 32 MiB. Use UTF-8 or BOM-marked UTF-16 or UTF-32. The skipped count covers unreadable, invalid or over-limit inputs.

## Lisp at the keyboard

The [Lisp editor](LISP.md) and this editor share one image. Opening a buffer and ordinary editing require no worker. In normal mode F5 evaluates the Lisp buffer or the current [Markdown block](#live-documents). Ctrl+Enter evaluates the selected text or current line. `:eval (+ 20 22)` prints `42`. `:source path` evaluates a trusted Lisp file. `:eval (text "alive")` opens an instrument.

F6 switches between a focused instrument and this editor while preserving the instrument's state. After an F5 run, press F6, edit the source and press F5 again. The new instrument replaces the previous one in the same transcript block.

In normal mode, tap **Space** then **e** or use `:evalform` to evaluate the top-level Lisp form containing the cursor, including its reader prefixes. A visual selection takes precedence. This uses the Lisp editor's structural scanner with the standard readtable to identify a complete form. Only run code you trust. Evaluations have your account's permissions.

The [default bindings](src/T80.Lisp/vi.lisp) use names for native commands. You can redefine them from either editor.

```lisp
(vi-bind "J" "down")
(vi-bind "gx" (let ((n 0))
                (lambda (s) (format nil "~d. ~a" (incf n) s))))
(vi-command "upper" #'string-upcase)
```

`gx` now numbers a selection or line. The counter lives in Lisp. `:%upper` uppercases the file as one undoable edit. A function receives the selected text, explicit range or current line as one string and must return a string. The window discards a pending replacement if you continue editing or leave the buffer. `(vi-bind "gx")` reads the binding and `(vi-bind "gx" nil)` removes it. Choose sequences whose first keys have no complete command, since complete commands run immediately.

Ctrl+G interrupts Lisp. Ctrl+Shift+G discards the image and restores the factory bindings. Buffers, panes and undo history remain in the window. No configuration file is automatically executed.

## Interactive Lisp commands

`:runtime` lists the Lisp files in the application’s `samples` directory. Use the filename without `.lisp`. For example, `:runtime dashboard` opens the [linked charts](BI.md) and `:runtime vi-bi` opens the gallery. Use `:runtime network` for the [live exchange network](LISP.md#live-networks). `:runtime vi-tools` loads the alignment tools. `:runtime vi-tasks` loads the [checklist commands](samples/vi-tasks.lisp). Run `:tasks` on a Markdown file with lines such as `- [ ] Adjust bias`. The status field counts completed items out of the total. `]t` and `[t` jump between unfinished items, with counts and wraparound. `gt` toggles the current item. The named commands are `:next-task`, `:previous-task` and `:task`. A regular edit or undo clears the count until the next task command.

An interactive command receives no arguments. It operates on the active buffer, including unsaved edits. Paste the following into a scratch buffer and press F5 in normal mode.

```lisp
(vi-command "bracket"
  (vi-interactive
    (lambda ()
      (vi-goto (vi-region-end))
      (vi-insert "]")
      (vi-goto (vi-region-beginning))
      (vi-insert "[")
      (vi-status "BRACKET"))))
(vi-bind "gb" (vi-command "bracket"))
```

In another buffer, type `viwgb` on a word. Both brackets go in with one undo step. `:bracket` acts on the current line and `:2,5bracket` acts on a range. You can redefine the command and binding while the window is open. Commands can retain state in ordinary Lisp closures.

| Lisp call | Meaning |
| --- | --- |
| `(vi-buffer-id)`, `(vi-file-name)`, `(vi-modified-p)` | Identity shared by splits, full path or NIL, unsaved state |
| `(vi-buffer-string)`, `(vi-substring a b)` | Current working text or a slice |
| `(vi-point)`, `(vi-point-max)`, `(vi-goto p)` | Cursor offset, end of buffer, move to an offset |
| `(vi-line-number)`, `(vi-line-beginning)`, `(vi-line-end)` | One-based file line and its bounds excluding the newline |
| `(vi-region-active-p)`, `(vi-region-beginning)`, `(vi-region-end)`, `(vi-region-string)` | Selection or explicit range. Interactive commands default to the current line. |
| `(vi-select a b)` | Leave the range selected in visual mode |
| `(vi-count)`, `(vi-argument)` | Numeric prefix, default 1, and the text after a named command |
| `(vi-run-command "name")` | Invoke a loaded interactive Lisp command with the current editor context |
| `(vi-insert s)`, `(vi-delete a b)`, `(vi-replace a b s)` | Edit the working buffer. Later calls see earlier changes. |
| `(vi-wrap)`, `(vi-wrap t)`, `(vi-wrap nil)` | Read or set wrapping in this pane |
| `(vi-message "Line ~D" (vi-line-number))` | Display a formatted message |
| `(vi-status "READY")`, `(vi-status nil)` | Set or clear a short field shared by views of this buffer |

Positions are zero-based UTF-16 offsets with LF line breaks and exclusive ends. A surrogate pair occupies one VGA cell. An offset between its halves is invalid. The final normal-mode cursor stays on a character when possible.

Explicit Vi evaluations and interactive commands use a private buffer snapshot. The editor applies the changes together only if the invocation succeeds and the same buffer and input session are still current. Typing before the result arrives discards pending editor changes. Lisp definitions, closure state and external effects are independent of editor undo. No Lisp code runs in the paint path.

## Buffer storage

The native document stores immutable AVL rope roots and edit deltas. Splits use Box.Layout in whole VGA cells. The lexer caches line state per document. It recognizes common Lisp and C-family quoting and comment rules for bracket matching. The window reads the literal default declarations at startup. The worker evaluates the same file and sends binding changes back to the window. A key mapped to a native action runs locally even during a long evaluation.
