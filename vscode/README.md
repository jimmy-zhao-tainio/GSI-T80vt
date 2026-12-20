# GSI-T80vt for VS Code

Open a local file in a T80 editor tab. The tab runs the Windows terminal, Vi, the Markdown renderer and the Lisp worker from the same build. VS Code supplies the tab and forwards input. T80 draws the display in physical pixels.

## Operation

Choose **Open in T80** from the Explorer or the terminal icon in the editor toolbar. Markdown opens at the current source position in reading mode. Double-click to return to the source. Text files open in Vi. Images and STL models open in the inspector. Use **Reopen Editor With… → GSI-T80vt** to switch editors in place.

| Command Palette | Operation |
| --- | --- |
| T80: Open in T80 | Open the active file |
| T80: Edit in Vi | Start in the source at the VS Code caret |
| T80: Open Markdown Split | Open source and live preview side by side |
| T80: New Terminal | Start PowerShell in the workspace or a selected Explorer folder |

Use `:md` to toggle reading mode and `:mdsplit` to add a preview. **Ctrl+Shift+E** switches between Vi and PowerShell. **F5** evaluates a Lisp buffer. In Markdown, place the caret in a fenced `lisp` block and press **F5** to run that block in the preview. **F6** switches between the instrument and its source. Opening a file never runs a block. Only evaluate code you trust.

## Files and sessions

T80 reads files from disk. Save changes in VS Code before opening a file. Use `:w` or **Ctrl+S** in T80 to write it. Vi checks for external changes before saving. Close the last pane with `:q`. Closing a tab with unsaved edits keeps the session open in a standalone T80 window.

Each tab starts its own PowerShell session without a profile or shell link. Opening a Lisp file displays its source. Evaluation runs with the operator's permissions.

## Installation

Use desktop VS Code on Windows x64, the .NET 9 Desktop Runtime and a trusted local workspace. From the GSI-T80vt source tree with the .NET 9 SDK, Node.js 22 or later, npm and the VS Code CLI on PATH, run the following in PowerShell.

```powershell
.\vscode\build.ps1 -Install
```

Omit `-Install` to create `out\gsi-t80vt.vsix` for **Extensions: Install from VSIX…**.
