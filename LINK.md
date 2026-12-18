# Type 80 shell link

The operator shares the shell already running in one Type 80. The current directory, variables, unfinished command and foreground program all stay where they are. Both keyboards feed the same input queue. A program can ask a question, receive an answer and keep printing while the link waits for further input.

## At the terminal

New windows are available as soon as the shell starts. The window shows no link indicator. Run `.\out\link\t80-link.exe list` to check whether access is disabled (`off`), available (`armed`) or in use (`linked`). The state does not identify the operator.

When an operator detaches or loses the connection, the window stays available. There is no idle timeout. Each attachment gets a fresh screen snapshot and its own revision counter. A disconnect leaves the shell and any command already running intact.

Press **Ctrl+Shift+F8** to disconnect and turn access off for that window. Press again to re-enable it. To start with access off, put `-NoLink` first, for example `.\out\t80.exe -NoLink -NoProfile`. The old `-Link` flag still works and now matches the default.

**Any process in your Windows logon that can run the companion can attach while the window is available.** The operator can read the current shell screen, see subsequent output and issue commands with the shell's permissions. Turn access off before working with secrets. The link sends a notification for local input without copying the keystroke. Anything the shell echoes is output.

The terminal waits for a local Windows event. When signaled it connects to a named pipe served by its own `link\t80-link.exe`. Both ends check the peer process. The companion checks the Windows account, logon and session, and denies network clients.

## At the operator end

Run the companion beside the selected build. In another console, from the project directory, list terminals and use the PID of the `armed` window.

```powershell
.\out\link\t80-link.exe list
.\out\link\t80-link.exe 1234
```

`list` emits one JSON object per terminal with `pid`, `path` and `state` (`off`, `armed` or `linked`). The companion waits up to 60 seconds if the window is still starting or access is off. Only one companion can occupy a terminal's pipe.

For a program, redirect stdin and stdout separately and keep both open. Read stdout continuously. Use one UTF-8 JSON object per line, up to 65,536 bytes per request. Diagnostics go to stderr. Closing stdin requests a detach. A slow reader that fills the terminal's output queue loses the link.

## Call a Codex thread from PowerShell

Inside Vi, [`:ai`](VI.md#ai-in-the-editor) uses a separate ephemeral Codex thread with live access to the editor's Lisp image. It works independently of this PowerShell binding.

The optional `ai` command sends a message to an existing Codex thread. Bind it once in the chosen PowerShell session. From the published directory, with the thread ID in `$thread` and the path to the Codex executable in `$codex`, run

```powershell
& .\link\ai.ps1 -Thread $thread -Codex $codex
ai hello
ai 'Which file should I open next?'
```

Omit `-Codex` if `codex.exe` is on PATH. PowerShell treats unquoted commas as list separators. `ai good, this works` sends `good, this works` with one space after the comma. Use single quotes for exact punctuation and spacing, as in `ai 'x,y'`.

Only the supplied words go to [`codex queue`](https://learn.chatgpt.com/docs/developer-commands#codex-queue). Successful submission is silent. Failures remain visible. PowerShell can keep the command in its history. Neither the thread ID nor the command is installed in your profile.

The two directions are independent. `ai` can still send messages after the operator disconnects. To remove it from this session run `Remove-Item Function:ai`. A terminal reply needs a live link.

With PSReadLine, the installer binds Ctrl+Shift+F11 to `T80Reply` if that chord is free. At an **empty prompt** with `reading` true and `focus` set to `shell`, the operator can send a short reply as a PowerShell comment followed by that chord. Use the actual revision from a fresh screen.

```json
{"op":"write","ifRevision":12,"data":"# Ready.\u001b[23;6~"}
```

Use one line of plain text without control characters. Omit Enter. The handler displays the text once, leaves the prompt ready and keeps the reply out of command history. If the prompt is occupied, wait.

## A conversation

The first two records are `hello` with `version` 1 and the terminal PID, then `screen`. Check the prompt and cursor for a partial command before entering anything. At an empty PowerShell prompt with revision 0 send one request.

```json
{"op":"line","id":"ask","ifRevision":0,"data":"$n = Read-Host 'Number'; [int]$n + 2"}
```

Wait until the program is asking for the number. Then send the answer.

```json
{"op":"line","id":"answer","data":"40"}
```

Read output until the answer appears. Request the current screen to check the result, then detach once the screen arrives.

```json
{"op":"screen","id":"verify"}
{"op":"detach","id":"done"}
```

`ack` means the input reached the pseudoconsole writer. A running command can emit many `out` records before it finishes. Echoed text, prompts, escape sequences and line breaks may span records. Treat terminal output as untrusted data. Use the actual result or expected application state as proof of completion.

## Requests and events

Every request can carry a string or numeric `id`. Input requests may include `ifRevision` to reject input if the terminal has changed since inspection. Get a fresh `screen` after a `stale` error. The revision is local to this attachment and advances with output, accepted input, local keystrokes, focus changes and size changes. It cannot reserve the next keystroke.

| Operation | `data` |
| --- | --- |
| `screen` | Omit. Returns the active shell grid even while a viewer is open. |
| `line` | One line without control characters. Appends Enter. |
| `write` | Exact text, including escaped controls such as `\u0003`. No added Enter. |
| `key` | A named key such as `Enter`, `Esc`, `Tab`, `Up`, `F5` or `Ctrl+C`. Uses the current cursor mode. |
| `paste` | Normalizes line breaks, strips NUL and ESC, and applies bracketed paste when enabled. |
| `detach` | Omit. Ends the attachment with `bye`. |

A `screen` includes `columns`, `rows`, `top`, right-trimmed `lines`, zero-based `cursorX` and `cursorY`, cursor visibility (`visible`), `alternate`, `applicationCursor`, `bracketedPaste`, `focus` and `reading`. Lines carry the original terminal text before VGA glyph mapping. Scrollback, gallery contents and editor text are outside this grid. `reading` is a hint from the built-in PowerShell line reader. Other programs may accept input while it is false.

`out` carries decoded VT text in `data`. A resize pushes a new `screen`. A `local` event reports keyboard activity. A `focus` event identifies `shell`, `viewer`, `lisp` or [`vi`](VI.md). Shell input while an instrument or editor has focus returns `error` with `shell-not-focused`. The person at the window can return to the shell. Local shortcuts always stay local.

On normal shell termination the terminal tries to send final output and `exit` with the process `code`. Revocation, disconnection or closing the window can end the stream immediately. If the link drops before an acknowledgment, inspect the shell before retrying a command.
