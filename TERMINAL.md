# Terminal operation

## First run

Open `out\t80.exe` for the plain prompt. Run `.\out\t80.exe -Demo` to open a live three-model gallery in a no-profile session. The demo starts in the executable directory and leaves PowerShell ready for input.

Use `.\out\t80.exe -Open .\samples\Trefoil.stl` to inspect one file at startup. Q or Esc returns to the PowerShell prompt.

With the working directory set to either the repository root or `out`, try these commands in the terminal.

```powershell
Get-ChildItem .\samples\*.stl | view
inspect .\samples\Trefoil.stl
```

The first command packs three independent models into a wrapping horizontal box. Click a model, drag to turn it, then press Q or Esc. Narrow the window and the models wrap with their cameras intact. The second command opens the knot across the terminal. Q or Esc brings you back to the transcript.

`view` also accepts individual paths, wildcards, lists and file objects. Drop a file on the window to open it without entering a command. `inspect` starts with the first file filling the window. Try passing the same file twice and rotating just one copy.

### Directory listings

Type `dir`, `ls`, `gci` or `Get-ChildItem` at the interactive PowerShell prompt. A plain listing of the current directory starts with `..` wherever a parent exists, even in an empty directory. A trailing `\` marks a subdirectory. Drag across a name to select text.

At an empty prompt, click `..` to insert `cd ..`, a subdirectory for a command such as `cd samples`, or a file for `view '...'`. Clicks in older listings still target the original paths. T80 quotes full paths and uses `-LiteralPath` where necessary.

Edit the command or press Enter to run it. For example, append `-FullScreen` to a preview. A click leaves an existing command line and its cursor alone.

The session uses PSReadLine to recognize simple, standalone listing commands and reserves Ctrl+Shift+F12 for listing clicks. PSReadLine recalls what you typed. PowerShell's `Get-History` includes the added `Out-T80Listing` pipeline stage. Scripts, redirected commands and pipelines such as `dir | Sort-Object Length` keep their usual behavior. Plain text, including `dir -Name`, has no click targets.

### Controls

| Gesture | Result |
| --- | --- |
| Click a result | Give it focus and dim the surrounding transcript |
| Q or Esc while focused | Return to the active prompt and scroll its caret into view. At the prompt Q types normally. |
| Ctrl+Shift+F8 | Turn local operator access off or on. Turning it off disconnects the operator. |
| Enter while focused | Switch between the inline and full-window layout |
| Tab or Shift+Tab while inspecting | Cycle through files in this gallery |
| Wheel over a focused result | Zoom a model or image, or scroll a text file |
| M over a focused Markdown result | Switch between the formatted page and the source |
| Sideways swipe or Shift+wheel | Pan across long lines in the editors, focused text previews and printed Lisp results |
| Alt+Z | Toggle word wrap in the current text view. Vi also accepts `:set wrap` and `:set nowrap`. |
| Double-click an image | Center at 1:1 in the current pane. Double-click again to fit. |
| Left drag | Orbit a model, pan an image, or select shell text |
| Right drag on a model | Pan |
| Right click an image | Toggle fit and actual pixels |
| R while focused | Reset the view |
| Wheel outside focus, Shift+Page Up or Shift+Page Down | Scroll through history |
| Ctrl+C | Copy selected text, otherwise send the interrupt to the shell |
| Ctrl+Shift+C or Ctrl+Shift+V | Copy or paste |
| `lisp` or Alt+V at PowerShell | Open the [Lisp prompt](LISP.md#console) empty or with the clipboard ready to edit |
| Ctrl+plus, Ctrl+minus, Ctrl+0 | Change or reset the integer VGA scale |

Images open centered with the entire image visible. An inline image appears at 1:1 when it fits. Print DPI has no effect on the display. Fit follows the pane as you resize the window or switch to inspection. Manual zoom, pan and 1:1 keep their scale through a resize. Press R to restore fit.

Image zoom keeps the source pixel under the pointer fixed. Each wheel notch changes magnification by about 17.3%. Fractional notches count, and a quick succession of ticks adds up even while the image is moving. Dragging takes over at the current magnification. The viewer uses nearest-neighbor sampling up to 4096×.

## Weather

```powershell
weather
weather Uppsala
weather 'Portland, US'
weather '59.33,18.07'
```

`weather` opens at Stockholm. Set `$env:T80_WEATHER = 'Uppsala, SE'` to change the default. A town name goes to the Open-Meteo geocoder. Coordinates go directly to the forecast service. If the shell already defines `weather`, use `Get-T80Weather`.

Read the selected hour across all four graphs. Time is local to the station. The record starts about a day before the request and extends three days ahead. Dim traces precede the current hour. The forecast service supplies model values on both sides. The cursor moves by elapsed hours, including across daylight saving changes.

The white precipitation bars give the water equivalent for the hour ending at the cursor. The grey field shows cloud cover. The 24-hour total starts at the cursor and covers the next 24 hours. Wind arrows point downwind. The compass bearing names the direction the wind comes from. MSLP is pressure reduced to sea level.

| Control | Reading |
| --- | --- |
| Drag the globe, wheel over it | Rotate or pan, zoom about the pointer. The globe flattens into a local map. |
| Double-click the map | Alternate between the selected town and the globe. `L` centres the town, `0` restores the globe. |
| Point at the map | Read the loaded field on the bottom line. The graphs stay on the selected station. |
| Click a town name, dot or point on the map | Fetch the forecast there. The graphs retain the selected hour and show it in local time. Right-click selects immediately. |
| Click or drag across the graphs | Select an hour. The wheel also steps through time. |
| Left, Right, Page Up, Page Down | Step an hour or a day. On radar, step through the available frames. |
| Home, End | Return to the current hour or visit the last sample. |
| `1`, `2`, `3` | Wind at 10 m, temperature at 2 m with 5 C contours, sea-level pressure with 4 hPa contours. |
| `4` | Centre the station and retrieve recent radar composites. |
| Space | Hold or resume the wind, or play and stop the radar sequence. |
| F5 | Refresh the selected station. |
| F6 | Open this block’s [weather program](LISP.md#weather) in Vi. F5 there applies the program. F6 returns without applying it. |
| Enter, Q or Esc | Enter toggles the full window. Q or Esc returns to the prompt. Click the block to resume. |

For three-hour pressure tendency, press F6 and enter `:%s/trace :pressure/trace (wx:change :pressure 3)/`. Press Enter, then F5. Read `MSLP D3H` in hPa, with a positive value for rising pressure. The station, map and time cursor stay in place.

The map uses the nearest three-hour [NOAA GFS](https://registry.opendata.aws/noaa-gfs-bdp-pds/) field. Its valid time appears in UTC on the bottom line. Tracers follow the wind in that field at an accelerated display speed. On a time change the previous field stays visible until the next arrives, then the wind vectors blend over 0.6 seconds. Zooming preserves the underlying one-degree grid. The station graphs use the [Open-Meteo forecast](https://open-meteo.com/en/docs) and can differ from the global grid.

Radar uses [RainViewer](https://www.rainviewer.com/) composites around the selected station. Brighter echoes indicate stronger returns. Diagonal hatching marks missing coverage or the edge of the requested area. The time in UTC is the composite generation time. The graphs stay hourly. Select a forecast hour on the graphs to leave radar.

The command uses the public [Open-Meteo](https://open-meteo.com/en/terms) and [RainViewer](https://www.rainviewer.com/api.html) services for personal use. Geographic detail comes from [Natural Earth](https://www.naturalearthdata.com/). The [map preparation script](tools/weather-map.py) rebuilds the embedded vectors.

Local place names and coordinates come from [GeoNames](https://www.geonames.org/) ([cities500](https://download.geonames.org/export/dump/cities500.zip), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)). The [settlement index](tools/weather-places.py) filters and ranks the entries, rounds coordinates and uses alternate spellings for names outside the VGA character set. Zooming and panning use the embedded index.

## Data inspector

At the T80 PowerShell prompt, measure the files below the current directory.

```powershell
Get-ChildItem . -File -Recurse | inspect
```

The first column is `DirectoryName`. Press **G** to group by directory, **A** to sum `Length`, **T** to switch to the treemap and **Home** to select the largest directory. Press **Enter** to see its files, then **Enter** on a file to read its properties. **Backspace** retraces the selection.

![T80 source files in the Vi directory, sized by length. The corresponding entry is selected in the list.](docs/images/inspector.png)

| Key | Operation |
| --- | --- |
| Left, Right | Select a column in the table |
| Up, Down, J, K, Page Up, Page Down, Home, End | Move through the rows or scroll a record |
| S | Sort on the selected field or group measure. Press again to reverse. |
| F or `/` | Filter across the captured values. Enter accepts and Esc cancels. An empty filter restores the rows. |
| G | Group by the active field or return to individual rows |
| A | Sum the active numeric field. In a group, cycle through numeric fields and count. |
| T or Space | Switch between the table and treemap with the same selection |
| Click, double-click | Select a row or tile, then descend |
| Enter, Backspace | Open a group or record, return one level |
| L | Open the current [Lisp expression](LISP.md#inspecting-data) in Vi |
| M | Open a new [live Markdown document](VI.md#live-documents) containing the expression and the entire captured table |
| Q or Esc | Return to the prompt |

**L** refers to a capture in this window. Edit its group or measure and press **F5**. **M** copies all rows and columns, including rows hidden by a filter or drill-down. Use `:w report.md` to save a portable copy. Press **F5** in the block and **F6** to operate it. The saved document contains the data as of capture time. Reopening it never repeats the PowerShell command.

Use `-Property` to choose fields and their order. For example, start with the process name and working set.

```powershell
Get-Process | inspect -Property ProcessName,WorkingSet64,Id
```

Files and processes have default projections. Other objects contribute properties in first-seen order. Scalar inputs use `Value`. Missing values and nulls share a cell type. Empty strings, numbers, booleans and text retain distinct identities. Dates use ISO text. Group keys are case-sensitive. Filters match literal substrings without regard to case, before aggregation.

With no measure, each row contributes one. With a measure, missing values contribute zero. Map area represents positive totals. Zero and negative totals remain in the list. Captures admit up to 100,000 rows, 128 columns, two million cells and 32 MiB on the pipe. A portable copy must fit the Markdown source limit. Project or filter in PowerShell before capture to reduce its size.

`inspect file` opens a file directly. To open a gallery of piped files at window size, use `Get-ChildItem *.png | view -FullScreen`.

## How it works

The shell is a real process in a Windows pseudoconsole. A VT parser maintains the text grid, cursor, scrollback and alternate screen. The terminal associates a gallery with the line before the next prompt. The extra pixels never change the row count reported to the program. The alternate screen uses the whole grid.

By default the launcher looks for PowerShell 7 under Program Files and falls back to Windows PowerShell. It adds `view` and `inspect` in the current process only. The commands send resolved file paths or captured pipeline values over a per-session pipe scoped to the current Windows user. A one-use marker in the text grid synchronizes each gallery with its command. The terminal reads paths only from the pipe. Profiles on disk are left alone.

Use `t80.exe -NoProfile` for a clean PowerShell session. Use `t80.exe -- cmd.exe` or `t80.exe -- <executable> [arguments]` for a different program, without the PowerShell functions. Closing the terminal ends processes in its Windows job.

The character generator has exactly 256 slots. It draws [o-VT's](https://github.com/jimmy-zhao-tainio/o-VT) IBM VGA 8 × 16 bitmap at integer scales. Characters in the CP437 repertoire use their assigned slots. Everything else wraps to the low eight bits of the character value. A cloud (U+2601) becomes the smiley in slot 01 hex. A hollow triangle (U+25B3) becomes the vertical line in slot B3 hex. The mapping applies only to the display. The terminal keeps the original text for copying and the original paths for opening files.

`src/Box.Layout` contains the [Box Layout](https://github.com/jimmy-zhao-tainio/box-layout) engine used by the terminal. Each gallery reserves two terminal rows for the command and prompt. An inline image requests the height it needs at the assigned width, up to its native height. Text requests its line count and a single model uses the available height. Wrapped rows share the space and overflow into scrollback. Resizing recomputes positions without recreating the viewers.

The STL viewer keeps geometry on the GPU using OpenGL 3.3 and 4× multisampling. It caches the last frame for each viewport and can render in software if OpenGL is unavailable. It uses o-VT's flat, double-sided lighting with ambient 0.62, diffuse 0.32, light direction (0.2, 0.35, 1), gamma 1.10, gain 1, lift 0 and a 10% vignette.

## Storage and file sizes

Scrollback retains up to 10,000 rows. Galleries retain up to 32 files across the session and evict older galleries as a unit. The 128 MiB STL file limit allows up to 2,684,352 triangles in a standard binary file. ASCII STL shares the same byte limit. PNG, JPEG, BMP and GIF previews allow up to 128 MiB and 32 megapixels. Text previews allow 2 MiB.
