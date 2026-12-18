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
dotnet publish src/Dml/Dml.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o out
.\out\t80.exe -NoLink -Demo
```

The first publish builds the terminal, the Lisp worker and the shell link. The second builds the DML command-line tools. Keep the contents of `out` together. The target machine needs the .NET 9 Desktop Runtime. The integration tests run local PowerShell scripts and use PSReadLine.

**Local operator access.** A standard launch enables the [shell link](LINK.md). A process in the same Windows logon that can run the companion can read the screen and enter commands with the shell's permissions. Put `-NoLink` first to start with access disabled. Ctrl+Shift+F8 disconnects an attached operator and toggles access.

## Terminal operation

Run `.\out\t80.exe` for a PowerShell prompt. The terminal loads its commands into that session. Profiles on disk stay unchanged.

| Input | Result |
| --- | --- |
| `dir` | Click a directory to enter it or a file to preview it. |
| `view .\VI.md` | Read a formatted document in the transcript. |
| `inspect .\samples\Trefoil.stl` | Open a model at window size. |
| `vi .\VI.md` | Edit the file with the shell still running. |
| Ctrl+Shift+L | Enter the Common Lisp editor. |
| Ctrl+Shift+M | Switch between monochrome and ANSI color. |

Images open fitted to the available space. The wheel changes magnification about the pixel under the pointer. Double-click switches between fit and 1:1. The upper magnification setting is 4096×.

The character generator has 256 slots, each 8 × 16 pixels. Characters outside the VGA repertoire select a slot by their low byte. U+2601 therefore displays as a smiling face. Copying the cell returns U+2601.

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

## Common Lisp

Each terminal window maintains a Lisp image. An evaluated form can return an interactive display. F6 switches between the display and its source.

```powershell
.\out\t80.exe -Run .\out\samples\orbit.lisp
```

![Two-body transfer with an inertial plot, a station-relative plot and a 90-minute range trace](docs/images/orbit.png)

The [orbital transfer program](samples/orbit.lisp) integrates motion between circular orbits of radius 6,900 and 10,100 km. Space solves for departure time and velocity change. Select a point on the range trace to inspect both coordinate frames at that instant.

`-Lisp` opens a file as text. `-Run` evaluates it with the current Windows account's permissions. Run trusted source only.

## Warning time analysis

The [DML example](OPERATOR.md) applies two warning rules to the same observations from 10,000 synthetic queues. The verification script creates a workspace and checks the results. Use a fresh directory for each run.

```powershell
.\tools\Qualification\Verify.ps1 -WorkDirectory .\out\trial
Copy-Item .\out\trial\qualification.gsi .\out\qualification.gsi
.\out\t80.exe -Run .\out\samples\warning.lisp
```

![Two warning policies evaluated on the same queues. The selected queue crosses the two thresholds at different times.](docs/images/warning.png)

Each field contains the same 1,429 queues with a recorded backlog. For queue `q06076`, the backlog began at step 56. The rule on the left issued its warning at step 58. The rule on the right issued it at step 50.

The observations can also be inspected by address from PowerShell.

```powershell
.\out\dml.exe why .\out\qualification.gsi 'tight@2/slow/q06076'
.\out\t80.exe -Open .\out\qualification.gsi 'tight@2/slow/q06076'
```

## Operator interfaces

The [shell link](LINK.md) attaches to a running session. The operator and the local keyboard share the same shell, working directory and foreground process.

In Vi, [`:ai`](VI.md#ai-in-the-editor) uses a local Codex installation. It sends the request and editor context, including selected text or buffer contents, to Codex. The operator can execute editor commands, write files and evaluate Lisp with the user's permissions. For example, open [Calibration.md](samples/Calibration.md) and enter the following.

```text
:ai plot the relative deviations of these three receivers
```

## Manuals

[Terminal](TERMINAL.md) · [Editor](VI.md) · [Structural Correlator](VI.md#structural-correlator) · [Common Lisp](LISP.md) · [DML](OPERATOR.md) · [Shell link](LINK.md)
