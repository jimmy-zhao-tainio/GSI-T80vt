# GSI-T80vt

GSI-T80vt is a Windows terminal for PowerShell. A command can place text, images and interactive views in the same scrollback. The next prompt appears below the result.

![A PowerShell pipeline displaying three independently rotatable STL models above the next prompt](docs/images/gallery.png)

```powershell
Get-ChildItem .\samples\*.stl | view
```

Each model has its own camera. Drag to rotate a model, press Enter to inspect it at window size, then press Q or Esc to return to the prompt. Changing the width of the window rearranges the models and preserves their orientations.

## Build and test

Use Windows x64 with the .NET 9 SDK. Run the following in PowerShell from the repository root.

```powershell
dotnet test GSI-T80vt.sln -c Release -- xUnit.MaxParallelThreads=4
dotnet publish src/T80/T80.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o out
.\out\t80.exe -NoLink -Demo
```

Publishing builds the terminal, the Lisp worker and the shell link. Keep the contents of `out` together. The target machine needs the .NET 9 Desktop Runtime. The integration tests run local PowerShell scripts and use PSReadLine.

**Local operator access.** A standard launch enables the [shell link](LINK.md). A process in the same Windows logon that can run the companion can read the screen and enter commands with the shell's permissions. Put `-NoLink` first to start with access disabled. Ctrl+Shift+F8 disconnects an attached operator and toggles access.

## Terminal operation

Run `.\out\t80.exe` for a PowerShell prompt. The terminal loads its commands into that session. Profiles on disk stay unchanged.

| Input | Result |
| --- | --- |
| `dir`, `ls` | Click a folder for `cd`, `..` for `cd ..` or a file for `view`. Press Enter to run the command. |
| `view .\VI.md` | Read a formatted document in the transcript. |
| `inspect .\samples\Trefoil.stl` | Open a model at window size. |
| `vi .\VI.md` | Edit the file with the shell still running. |
| `lisp .\samples\scope.lisp` | Run the chronograph in this window. |
| Ctrl+Shift+L | Enter the Common Lisp editor. |

Images open fitted to the available space. The wheel changes magnification about the pixel under the pointer. Double-click switches between fit and 1:1. The upper magnification setting is 4096×.

The monochrome character generator has 256 slots, each 8 × 16 pixels. Characters outside the VGA repertoire select a slot by their low byte. U+2601 therefore displays as a smiling face. Copying the cell returns U+2601.

## Editor

Type `:e ` and press Tab to browse files. Use `:split` and `:vsplit` to divide a pane. Each pane has an independent cursor and scroll position. Panes on the same buffer share text and undo history.

![Vi showing the source of its editor manual on the left and the typeset command table on the right](docs/images/editor.png)

`:mdsplit` opens a formatted view beside the Markdown source. The formatted pane follows edits before the file is written. Ctrl+Shift+E returns to the shell and resumes the editor with its buffers intact.

Commands and key bindings can be defined at run time in [Common Lisp](VI.md#interactive-lisp-commands). For example, `:runtime vi-tasks` loads [a checklist extension](samples/vi-tasks.lisp). Press `]t` to visit the next open item and `gt` to change its state.

## Structural Correlator

Open `VI.md` from the repository root and run `:corr src`. The two axes follow the same source tree in file and line order. Brightness indicates structural similarity. The diagonal compares each location with itself.

![Structural comparison of the terminal source at +12 dB. The selected locations are the handlers for the correlate and center commands.](docs/images/correlator.png)

The display above compares two command handlers in the editor. The selected pair scores 46.9%. Display gain is +12 dB.

| Control | Function |
| --- | --- |
| Wheel, drag | Magnify about the pointer, pan |
| `[`, `]`, Ctrl+wheel | Adjust gain from −24 to +36 dB |
| `g`, `0` | Reset gain, fit both axes |
| `n`, `N` | Visit the next or previous candidate omission |
| Enter | Open the two selected locations in adjacent editor panes |
| `:corr` in the editor | Return to the same position and magnification |

Gain is applied after scoring. It changes neither the reported correlation nor the set of matches.

Use `:corr before | after` to compare two directories or two recorded text traces. The search can run in the background with `:corr! .`. It identifies places where a step normally found between two neighbors is absent. The operator can inspect the supporting examples in the source.

The [comparison function](samples/vi-correlator.lisp) can be supplied in Lisp. The native index records token, expression, context and name features. OpenGL evaluates the visible portion of the matrix.

[Ranked investigations](VI.md#ranked-investigations) run in the background. Vi Lisp and the Codex bridge can inspect the same evidence, set aside repeated passages and open a selected pair in the editor.

## Source observations

From the project directory, start Vi with `.\out\t80.exe -Vi`. Load [the observation commands](samples/vi-observe.lisp) with `:runtime vi-observe` and run `:decisions src`. Tab changes the plot while retaining the selected pair. Enter opens both source locations. Use `:corr` to return.

![Repeated decisions in T80. The selected curve joins the key translations in the correlator and the editor.](docs/images/decisions.png)

The [six instruments](OBSERVATIONS.md) compare procedures, repeated decisions, contract mentions, failure paths, ownership boundaries and Git history. The same Lisp functions run without a window. The following command compares file operations and control flow in the terminal and the Lisp worker.

```powershell
.\out\lisp\t80-lisp.exe --observe .\out\samples\vi-observe.lisp -- boundaries .\src\T80 .\src\T80.Lisp
```

## Common Lisp

Each terminal window maintains a Lisp image. An evaluated form can return an interactive display. F6 switches between the display and its source. F5 in the source restarts the instrument in the same transcript block.

```powershell
.\out\t80.exe -Run .\out\samples\orbit.lisp
```

![Two-body transfer with an inertial plot, a station-relative plot and a 90-minute range trace](docs/images/orbit.png)

The [orbital transfer program](samples/orbit.lisp) integrates motion between circular orbits of radius 6,900 and 10,100 km. Space solves for departure time and velocity change. Select a point on the range trace to inspect both coordinate frames at that instant.

The [vector scope](LISP.md#vector-scope) draws paths at the resolution of the display. The [chronograph](samples/scope.lisp) uses one fixed scale layer and three independently driven hands. The registers indicate minutes, seconds and hundredths of a second, from left to right.

```powershell
.\out\t80.exe -Run .\out\samples\scope.lisp
```

![Three registers of the elapsed-time chronograph](docs/images/scope.png)

`-Lisp` opens a file as text. `-Run` evaluates it with the current Windows account's permissions. Run trusted source only.

## Operator interfaces

The [shell link](LINK.md) attaches to a running session. The operator and the local keyboard share the same shell, working directory and foreground process.

In Vi, [`:ai`](VI.md#ai-in-the-editor) uses a local Codex installation. It sends the request and editor context, including selected text or buffer contents, to Codex. The operator can execute editor commands, write files and evaluate Lisp with the user's permissions. For example, open [Calibration.md](samples/Calibration.md) and enter the following.

```text
:ai plot the relative deviations of these three receivers
```

## Manuals

[Terminal](TERMINAL.md) · [Editor](VI.md) · [Structural Correlator](VI.md#structural-correlator) · [Common Lisp](LISP.md) · [Shell link](LINK.md)
