# GSI-T80vt

A monochrome PowerShell terminal for Windows with a Vi editor, a Common Lisp image and a 256-character VGA display. A command can leave a working instrument in the scrollback.

```powershell
Get-ChildItem .\samples\*.stl | view
```

![PowerShell prompt, three shaded STL models and the next prompt in the same transcript](docs/images/gallery.png)

Drag the trefoil to turn it. Press **Enter** to fill the window, then **Esc** to return to the prompt. Narrow the window and the three models rearrange themselves. Each retains its orientation.

## First run

Use Windows x64 and the .NET 9 SDK. From the repository root in PowerShell, publish the terminal and start the three-model demonstration.

```powershell
dotnet publish src/T80/T80.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o out
.\out\t80.exe -NoLink -Demo
```

The demonstration starts in `out` with a live PowerShell prompt. Press **Q** or **Esc** to release a focused model. Run `cd ..` to return to the repository root for the examples below.

A regular launch with `.\out\t80.exe` enables the [shell link](LINK.md). A process in the same Windows logon that can run the companion can read the screen and enter commands with the shell's permissions. Put `-NoLink` first to start with access disabled. **Ctrl+Shift+F8** disconnects an operator and toggles access.

## Vi · Markdown source and live preview

```powershell
vi .\VI.md
```

In Vi, enter `:set wrap`, then `:mdsplit`. The two panes show the same buffer. Click the source pane and edit a heading. The reading pane updates before you save. Return to normal mode and press `u` to watch both panes undo the edit.

![Vi editing its own manual. The left pane contains the Markdown table for pane commands. The right pane renders that table from the same buffer.](docs/images/editor.png)

Type `:e` followed by a space and press **Tab** to browse files. Use `:split` or `:vsplit` to divide a pane. Each pane has its own cursor and scroll position. **Ctrl+Shift+E** switches between the editor and the running shell, preserving unsaved work.

The editor accepts new commands while it runs. Load [vi-tasks.lisp](samples/vi-tasks.lisp) with `:runtime vi-tasks`. In a Markdown checklist, `]t` visits the next open item and `gt` changes its state. See [interactive Lisp commands](VI.md#interactive-lisp-commands) for the interface.

## Common Lisp · three traces

At the prompt, press **Ctrl+Shift+L**. Paste this form into a blank Lisp buffer and press **F5**. Each trace is the sum of two vectors rotating in opposite directions.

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

**F6** returns to the source. Change `(dial 8)` to `(dial 9)` and press **F5**. The new traces replace the previous ones in the same transcript block.

The next two commands start separate T80 windows from the repository root. `-Run` evaluates the file with the current Windows account's permissions. Use `-Lisp` to read it first.

### Elapsed time

```powershell
.\out\t80.exe -NoLink -Run .\samples\scope.lisp
```

![Vector chronograph with minutes, seconds and hundredths of a second](docs/images/scope.png)

The [chronograph](samples/scope.lisp) starts at the first displayed frame. Read minutes, seconds and hundredths from left to right. Lisp builds the scales and hands once. The [vector scope](LISP.md#vector-scope) advances each hand independently between evaluations.

### Orbital transfer

```powershell
.\out\t80.exe -NoLink -Run .\samples\orbit.lisp
```

![Two-body transfer in inertial and station-relative coordinates, with a range trace below the station](docs/images/orbit.png)

Press **Space** to solve for departure time and velocity change. Click the range trace at lower right. Both plots show the vehicle at the selected instant. The [program](samples/orbit.lisp) integrates motion between circular orbits of radius 6,900 and 10,100 km.

## Structural Correlator

In Vi, with `VI.md` open, enter `:corr src`. Both axes follow the same files in line order. The white diagonal compares every location with itself. A parallel streak indicates a sequence repeated elsewhere. Point at the streak to read both passages.

![The correlator examining T80's own command handlers. The selected pair scores 46.9 percent at +12 dB.](docs/images/correlator.png)

| Control | Operation |
| --- | --- |
| Wheel, drag | Magnify about the pointer, pan |
| `[`, `]` | Lower or raise gain in 3 dB steps |
| `g`, `0` | Reset gain, fit both axes |
| `n`, `N` | Visit the next or previous candidate omission |
| **Enter** | Open the two locations in adjacent Vi panes |
| `:corr` | Return to the same selection, magnification and gain |

Gain is applied after scoring. The pair above measures 46.9% at any gain setting.

Use `:corr before | after` to compare two directories or two recorded text traces. Use `:corr! src` to search while editing. A [background search](VI.md#ranked-investigations) can locate an omitted step and show the passages where that step normally occurs. The [comparison function](samples/vi-correlator.lisp) can be supplied in Lisp.

## Boundary history

Load `:runtime vi-observe` from a Vi buffer in the repository root. With Git available, follow calls to the editor's rope implementation over four commits.

```text
:boundary . | src/T80/Vi/Rope.cs#Rope.Replace | HEAD | 4
```

The following [calibration](OBSERVATIONS.md#calibration) uses a longer reading from Meta-BI. Both displays select the same call on line 303 of the extractor at `fbea67c0`. Press `f` for FIELD or `s` for SPECTRUM. The selection, zoom and gain stay in place.

### FIELD · persistence

![FIELD showing nine commit columns and the selected call to TryGetPivotedTableReference](docs/images/boundary-field.png)

Read across the top band. All 14 uses in `BusinessRuleSql.cs` persist through the nine displayed comparisons. In the third row, three uses appear in `OutputKeys.cs` in column three and remain through column nine. Each column compares a commit with its parent.

### SPECTRUM · distribution

![SPECTRUM showing the same commits, extractor line 303 and declaration line 90, with marks spread by source location](docs/images/boundary.png)

Within each column, source lines run from left to right. The extractor gains 19 uses in the final column. Fourteen fall between lines 26 and 112. The other five occupy just seven lines, 301 through 307. A faint band behind the traces records continuing relationships.

Use `.` and `,` to step through individual uses. **Enter** opens the historical call and declaration in Vi. The working tree stays in place. `:corr` recalls the display.

## Repeated decisions

With the same [observation commands](samples/vi-observe.lisp) loaded, enter `:decisions src`. Each arc connects occurrences of a decision. Select a pair and press **Enter** to inspect the two implementations.

![Two uses of the same 6,561-entry lookup table check in the renderer and search code](docs/images/decisions.png)

The [observation instruments](OBSERVATIONS.md) also run without a window. From the repository root, compare file operations and control flow in the terminal and its Lisp worker.

```powershell
.\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- boundaries .\src\T80 .\src\T80.Lisp
```

## Operating notes

- **Directory listings.** Click a folder for `cd`, the parent entry for `cd ..` or a file for `view`. The command waits at the prompt for **Enter**.
- **Images.** The wheel magnifies about the pixel under the pointer up to 4096×. Double-click switches between fit and 1:1.
- **Character generator.** Each VGA cell is 8 × 16 pixels. Characters outside the repertoire select a slot by their low byte. U+2601 displays as a smiling face. Copying the cell returns U+2601.
- **Operator access.** The [shell link](LINK.md) shares the running shell and foreground process. In Vi, [`:ai`](VI.md#ai-in-the-editor) sends the request and editor context, including selected text or buffer contents, to Codex through a local installation. It can execute editor commands, write files and evaluate Lisp with the user's permissions.

## Installation and tests

Keep the contents of `out` together. The target machine needs the .NET 9 Desktop Runtime. The integration tests run local PowerShell scripts and use PSReadLine. Run the suite from the repository root.

```powershell
dotnet test GSI-T80vt.sln -c Release -- xUnit.MaxParallelThreads=4
```

## Manuals

[Terminal](TERMINAL.md) · [Vi](VI.md) · [Common Lisp](LISP.md) · [Structural Correlator](VI.md#structural-correlator) · [Source observations](OBSERVATIONS.md) · [Shell link](LINK.md)
