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

`weather` reopens at the last selected town or coordinates and zoom level. The first run starts at Stockholm. A location on the command line overrides `$env:T80_WEATHER`, which in turn overrides the saved location. The map centres on the requested station at the saved zoom. A town name goes to the Open-Meteo geocoder. Coordinates go directly to the forecast service. If the shell already defines `weather`, use `Get-T80Weather`.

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

## Listen

```powershell
listen
listen -Mic
listen -Sweep
listen -Demo
```

Start with `listen`. **M** switches between computer playback and the default Windows microphone. **Space** holds the recording for inspection or resumes capture. **T** opens the test selector. **S** goes straight to sweep setup. **Backspace** returns from a test to the previous input, including a held selection and its zoom.

`PLAYBACK LIVE` follows the default multimedia playback device through WASAPI loopback. All programs playing on that device contribute to the mono mix. `listen -Mic` starts on `MIC LIVE`. Each input keeps its own last 60 seconds in memory. If the shell already defines `listen`, use `Start-T80Listen`.

On hold, the lower strip shows the waveform and full-band peak, RMS and crest factor for the take or the selected time interval. **V** saves that interval, or the whole take, as a new mono float32 WAV at the original rate. The saved samples retain the recorded level and polarity. The frequency selection applies during audition.

LISTEN remembers display gain separately for playback, microphone and tests. `[` and `]` adjust it in 3 dB steps. **G** restores 0 dB. Display gain leaves playback, analysis and the WAV unchanged.

`listen -Demo` opens a twelve-second calibration recording generated in memory. Two sweeps cross a sequence of notes and short broadband pulses. It uses no input device. Draw a rectangle around part of the upper sweep, press **P**, then compare with **A** over the same time interval.

Time runs to the right, with zero at the end of the record. Frequency increases upwards in Hz. The two displays share the frequency scale. Brightness on the left and distance to the right measure the level of a Fourier component. The right trace follows live input while capturing. Press Space to hold and inspect earlier spectra with the pointer. During audition it follows the playback cursor. A fading contour retains recent peaks during capture. At 48 kHz a 4,096-sample Hann window spans about 85 ms, with 11.72 Hz between bins.

| Control | Operation |
| --- | --- |
| Space | Hold the record or resume capture. In the demo, play or stop. |
| Drag on the spectrogram | Hold and select a time and frequency interval. Draw horizontally for time alone or vertically for a band across the visible interval. |
| **P**, **A** | Play the selected band, or the same passage at full bandwidth. With no selection, play the visible interval. Press either key during playback to stop. |
| `,`, `.` | Halve or double playback speed between 0.5x and 2x. A phase vocoder preserves pitch. |
| **H** | Mark the estimated fundamental and its harmonics. Click the spectrum at the right to supply a fundamental. |
| `[`, `]`, **G** | Change display gain in 3 dB steps or restore zero gain. Minus and plus also adjust gain. Playback level is independent of gain. |
| Drag vertically on the right spectrum | Expand that band to fill both displays. The status line reads the limits during the drag. |
| **B** | Enter a band in Hz, for example `300-3400` or `300 3.4k`. Press Enter to apply. **B** then Enter restores the full frequency scale. Esc cancels. |
| Wheel over the right spectrum, Shift+wheel over the spectrogram | Zoom frequency about the pointer. Up and Down pan in frequency. |
| Wheel over the spectrogram | Hold and zoom both axes. Ctrl limits zoom to time. |
| Right drag, arrows | Pan the held record. |
| **Z**, **0**, Delete | Magnify the selection, fit the record, clear the selection. |
| **F6** | Hold and open [listen.lisp](LISP.md#listen) in Vi. **F5** sends the selected samples to Lisp and applies the program. |
| Enter, **Q** or Esc | Enter toggles the full window. Q or Esc stops capture and playback and returns to the prompt. |

Wheel up magnifies and wheel down zooms out. When the scale starts at 0 Hz, zoom anywhere in the first 100 Hz to keep zero at the bottom. Frequency adjustments keep live capture running and preserve the time window and any playback selection. Zoom changes the scale. For finer frequency resolution, press F6, increase the FFT `:size` and press F5. The status line shows Hz per bin at high magnification.

A held block remains available in scrollback. Click it to resume inspection. Space appends new samples to the held record, omitting the time spent on hold. Changing sample rate starts a new record. The selected band is resolved to the nearest FFT bins. Short events can extend past a drawn boundary by part of a window.

### Test signals

Press **T**, then click a signal or use Left and Right. Choose the output and microphone with **O** and **M**. **B** cycles both channels, left and right for a single test or switches the sweep pass count. **F** cycles the tone or burst frequency from 63 Hz to 2 kHz. Click a setting to advance or right-click to go back.

**Space** starts the selected test once at −36 dBFS peak per active channel. Check the playback device and amplifier level first. Each test records a quiet lead, the signal and a tail. **Space** on a result repeats the test. **Q** or **Esc** interrupts a run. Use **T** to choose another signal after a single test, **R** from a sweep report or **Backspace** to return to the monitor.

| Signal | Reading |
| --- | --- |
| SWEEP | [System response](#system-response), waterfall and inference |
| PULSE | A 20 ms windowed pulse. The waveform opens on the strongest early event. |
| BURST | Six cycles under a raised cosine. **F** selects frequency. |
| WHITE, PINK | Three seconds of repeatable noise. The right trace averages power over two seconds until you point at a time. The readings give RMS levels in three bands and across the full recording bandwidth. |
| TONE | Two seconds of steady sine with tapered ends. The spectrum shows the captured tone in white and the preceding quiet interval in grey. **S** switches to the raw spectrogram and back. |

Single tests use raw microphone channel 1. **V** saves the take. **0** in the spectrogram fits the complete recording. For a pulse or burst, zero milliseconds marks the largest sample in the first half second after playback was requested. Each RMS reading covers 50 ms from that reference. QUIET measures the preceding half second. A burst can still be playing in the early intervals.

The tone plot marks the one-second analysis interval on the waveform. LISTEN fits the fundamental near the requested frequency and measures harmonics two through five relative to it in dBc. THD is the root sum of their squared amplitudes divided by the fundamental, as a percentage. The spectrum includes the entire playback and recording chain at this level and microphone position. The microphone calibration file applies to sweeps only.

The harmonic check compares each line with the quiet interval, nearby frequencies and disagreement between the two halves of the record. A dash marks an unresolved line. UNRESOLVED withholds THD when the combined harmonic amplitude fails to clear four times the combined uncertainty estimate. Clipping, poor signal margin, insufficient bandwidth or an unstable tone also prevent a reading. The recording remains available for inspection.

### System response

`listen -SweepFile .\Virtual.wav` opens the first capsule of a [MIST](#stereo-mist) sweep recording as **SIM CH1**. The report uses the same sweep reference and waterfall as a live pass. **S** switches to the captured spectrogram. No playback device, microphone or calibration file is used. Supply the sweep recording itself. The impulse response alone is a different signal.

`listen -Sweep` shows playback, microphone and calibration above the live input. Click a device to cycle through connected devices, or right-click to go back. Click the calibration row to select the microphone's text file.

| Key | Operation |
|---|---|
| O, M | Cycle playback or microphone |
| C | Choose a calibration file |
| Delete | Clear the current microphone's calibration in setup |
| R | Return to setup and refresh connected devices |
| L | Switch between a 20 Hz and a 10 Hz sweep start in setup |

On first use LISTEN prefers a unique Flex output and UMIK input, otherwise the Windows multimedia defaults. It remembers the selected endpoints and each microphone's calibration path in `%LOCALAPPDATA%\GSI-T80vt\listen-sweep`. A disconnected device stays selected and reads OFFLINE. Reconnect it and press **R**. A missing or invalid saved calibration blocks the sweep until restored, replaced or cleared. LISTEN captures channel 1 and sends the sweep to playback channels 1 and 2. Other USB playback channels carry zero. The processor's own routing remains in effect.

Choose the same calibration file as ROOM for the same microphone and orientation. For an upright UMIK use its `_90deg.txt` file. LISTEN needs ascending frequency and microphone gain columns spanning 20 Hz through 20 kHz. It subtracts gain interpolated over log frequency before calculating response, decay and bass tail. Sensitivity and phase columns are ignored. When a 10 Hz sweep extends below the first calibration point, LISTEN holds that point’s gain down to 10 Hz. The raw capture is unchanged. With no file selected the report reads UNCALIBRATED.

Place the mic at ear height at the listening position. Stop other playback and start with the amplifier low. The output level in dBFS specifies the digital signal. Room loudness depends on the system gain.

Click **PASSES** or press **B** in setup to switch between three passes (left, right, then both) and a single L+R pass. The latter shows measured response and decay without individual grades or stereo interference estimates. The choice lasts for the current LISTEN block.

Press **Space** once. LISTEN measures the selected passes. Each pass has a quiet lead-in, a six-second logarithmic sweep at −36 dBFS peak per active channel and a capture tail. Keep the volume, preset and microphone fixed throughout. The sweep starts at 20 Hz by default and ends at 20 kHz or 45% of the input sample rate, whichever is lower. **L** in setup selects a 10 Hz start for this block. This sends an additional octave to the active outputs. Check the range in the status line before pressing Space. Both modes display from 20 Hz. Leave the room quiet through the tail. A reported capture gap or suspected playback underrun stops the sequence. The sweep stops automatically and the result stays on screen. Extra Space presses during the run have no effect. **Q** or **Esc** leaves the view and interrupts a running measurement. Space on a result takes a fresh measurement. **S** switches between the report and the captured spectrogram. The recording stays in memory. In the captured spectrogram, **V** saves the current pass or selection.

In a three-pass report press **1** for left, **2** for right or **3** for the stereo comparison. These keys also select the capture in spectrogram view. The default comparison uses a common level reference. Left is solid grey, right dashed and measured L+R white. The waterfall follows the selected pass.

**MIX** compares measured combined power with the sum of separately measured left and right powers. Negative values indicate loss, positive values reinforcement. Rings mark losses of 3 dB or more in third-octave bands. The regional readout flags gains more than 0.5 dB above the coherent limit, then losses, then dips already present on one or both sides. Movement, noise or changing levels can also affect the comparison.

**T** switches the grading envelope between FLAT and a ROOM reference rising 3 dB from 160 Hz to 20 Hz, centered over the graded bands. The measured curves stay fixed. Only individual channels receive grades.

The [waterfall](docs/listen-waterfall.md) shows trailing spectra every 5 ms, with the direct arrival at the back and 300 ms at the front. Each frequency starts at the measured 1/12-octave level. Point at a ridge to read the time and level. The time label marks the end of the opening taper. The 60 ms row gives the signal at 30 ms half weight and reaches full weight at 60 ms. The closing taper covers the last 60 ms of the available tail, up to 500 ms after arrival. Levels are relative. Late ridges can include noise and filter ringing.

Both sweep starts use a 10–18 Hz transition in the analysis when the recording supports it. **LOW MARGIN  DECAY FROM 50 Hz** means the signal below 20 Hz was too weak relative to background. LISTEN then leaves the low end of the decay plots blank. The response curve retains its own readings. BASS TAIL has a separate filter.

**I** switches between the report and [INFERENCE](docs/listen-inference.md). LISTEN fits a direct arrival and up to two damped oscillations to the signed recording. **1**, **2** and **3** select passes. Grey shows the observation, white the fit and the shaded area the unexplained component. Point at either frequency plot for magnitude and phase. A resolved fit shows the predicted decay below. **0 MODES** means the direct path sufficed. **INCONCLUSIVE** withholds the mode count.

**W** switches to the earlier relative decay view. Each ridge is a measurement of the recovered impulse response, 10 ms after the preceding one, through 300 ms. Time starts at the strongest correlated arrival. Each frequency uses its own initial level as 0 dB. Move the pointer onto a ridge to read its time and relative level alongside the response at that frequency.

**F** cycles the lower response curve through 1/3 (default), 1/6, 1/12, 1/24 octave and VAR. VAR widens from 1/12 at 250 Hz to 1/3 at 4 kHz over log frequency. Each curve uses measured spectral power on the same fine frequency axis. Windows stop at missing data. Changing width leaves the waterfall, third-octave readings and grades intact.

**N** switches the waterfall to a measurement check. The upper plot shows recorded power above estimated background in 1/12-octave bands, including rejected readings. The shaded region is at or below the 10 dB acceptance threshold. The scale spans −10 to 60 dB. Move the pointer to read the unclipped margin. The right column gives each pass's coverage, lowest margin from 50 Hz to 16 kHz (or the selected frequency), first missing band and microphone peak. A low margin can come from cancellation as well as background noise. No floor means the lead-in contained no measurable power there. An incomplete channel stays ungraded.

Sweep output remains fixed at −36 dBFS peak per active channel. In the captured sweep spectrogram, replay also has a −36 dBFS digital peak ceiling. Neither control changes system or processor volume.

In the individual views the lower curve shows relative gain on the same frequency axis. Dots show third-octave estimates from the mean power of the fine bands. Shading marks the reference range. A ring marks a band outside it. The readings on the right name the largest departure in each region. Frequencies below 50 Hz remain visible outside the graded range.

The relative decay view uses centered Hann windows of 120 ms below 160 Hz, 60 ms from 160 to 640 Hz and 40 ms above. Adjacent slices overlap. The display spans −64 to +8 dB relative to the initial window. The pointer reads the measured value. Gaps mark unavailable measurements or insufficient separation from background and pre-arrival ringing.

**LEFT** and **RIGHT** rate response at this seat, including the microphone, playback chain, speakers and room. T80 uses the shape of [ITU-R BS.1116-3, Fig. 2](https://www.itu.int/dms_pubrec/itu-r/rec/bs/R-REC-BS.1116-3-201502-I%21%21PDF-E.pdf#page=18). It centers the mean of the third-octave levels at 0 dB. The upper limit is +3 dB. The lower limit is −3 dB from 250 Hz to 2 kHz, falling by 2 dB/octave below 250 Hz and 1.5 dB/octave above 2 kHz.

T80 assigns the highest qualifying grade. Excess is the distance beyond the nearest limit.

| Response | Bands inside limits, 50 Hz–16 kHz | Maximum excess |
|---|---:|---:|
| STUDIO | 26 of 26 | 0 dB |
| EXCELLENT | 24 or more | 3 dB |
| GOOD | 20 or more | 6 dB |
| AVERAGE | 13 or more | 10 dB |
| POOR | Other complete measurements | |
| UNRATED | One or more bands unavailable | |

These are T80 grades. The ITU procedure measures each speaker separately with pink noise. The grade covers response shape only. It carries no studio certification or absolute SPL calibration.

**BASS TAIL** measures the energy remaining at 25–200 Hz, using the impulse response recovered from the same sweep. Time zero is the strongest correlated arrival. The reading compares energy from 100 to 300 ms with energy from −25 to 100 ms. At −10 dB the late interval contains one tenth as much energy. A dash means the bass or tail could not be separated reliably from the background. The tail is reported separately from the grade.

## Mist

```text
mist -Scene Pulse
mist -Scene Cube
mist -Scene Hall
mist -Scene Gable
mist -Scene Geometry
mist -Scene Materials
mist -Scene Vault
mist -Scene Solids
```

Each name opens `samples\mist-<name>.lisp` beside T80. Names ignore case. Typing `mist` alone opens Pulse. Use `Show-T80Mist` if another command owns `mist`. For a trusted file in the current directory, use `mist -Scene .\study.lisp`. To add a name, save an interactive scene as `samples\mist-study.lisp` beside T80 and run `mist -Scene Study`. T80 reads the file again each time you open it. **F6** edits the open block's copy.

The volumes use perspective. Flat sections stay face-on for measurement. The sampling grid varies by experiment, and shorter wavelengths need more samples across the same distance.

### Polygons and wave functions

[Cube](samples/mist-cube.lisp) supplies six independent polygons, a point source and a stereo pair. Each side is 3000 mm. The source emits two cycles at 800 Hz under a 2.5 ms Hann window. The field begins at rest. The same reflection search handles these faces, open panels and angled surfaces. Use **F6** to change the function or remove a face and **F5** to apply the edit.

A wave function returns signed source pressure at one metre as a function of seconds. For example, the following program places one reflector in free space.

```lisp
(let ((scene (mist:scene '(3000 3000 3000)
                         (mist:microphone '(1690 2200 1410))
                         (list (mist:source '(830 710 1180)))
                         :faces (list (mist:face :panel
                                  '((0 0 0) (3000 0 0) (3000 0 3000) (0 0 3000))))
                         :horizon-ms 16))
      (wave (lambda (seconds) (sin (* 2 pi 400d0 seconds)))))
  (mist:preview scene :wave wave :intervals 120))
```

The preview evaluates the function once per source-clock sample from index 0 through `:intervals` inclusive at 48 kHz. All sources receive the same wave with their own delays. MIST uses zero outside that interval and the usual causal cubic reconstruction. Keep the waveform below the clock’s Nyquist frequency. The preview grid controls spatial detail only.

For offline recording, use `(mist:record (mist:compile-scene scene) wave "panel.wav" :intervals 120)` in place of the last form. A function is evaluated at the compiled sample rate. Supply a list of drives in source order for different waves. The default is 120 intervals and the range for a function is 1–24000. The compiled transfer is independent of the drive. The offline WAV includes the convolution tail. **R** saves the live preview through the scene horizon.

## Stereo mist

```powershell
mist -Scene Pulse
```

A single point source emits a finite pressure pulse in an initially silent chamber. The microphone stays 50 mm to the right of the center plane, with its capsules 180 mm apart. The volume and section follow the same sample clock as the three recording traces. The traces show only the elapsed part of the recording. The experiment stops after 20 ms. Press **Space** to repeat or **Home** to inspect the initial state. The simulation opens no audio device on startup.

For a comparison with two mirrored sources, supply a WAV file.

```powershell
mist '.\pulse.wav'
```

A rigid 6 × 4.4 × 2.6 m chamber. Two monopoles read the same file with opposite signs. The circles mark two pressure receivers 180 mm apart. Their midpoint lies on the pressure node. The traces show left, right and their arithmetic mean on a shared pressure scale. Read the instantaneous signed values beneath the traces. The scale expands to accommodate a larger peak and holds its range on the return journey. The status line gives the XYZ coordinates of the microphone midpoint in mm. Press **M** to move both receivers 50 mm in +X. The third trace comes off zero. Press **I** to measure the field at the midpoint itself.

The volume integrates light through the magnitude of the instantaneous pressure. The section cuts through the microphone midpoint at constant height. Crosses and circles are horizontal projections. The plots sample space for display. Each receiver uses its own continuous path delays. The recording and display use independent search budgets. A late frame can exceed the display limit even when both microphone signals are complete. MIST reports the failure and keeps the previous frame.

| Control | Operation |
|---|---|
| Left drag, right drag, wheel on volume | Orbit, pan, magnify |
| 0 or double-click volume | Restore camera |
| Click or drag section, right drag | Position the midpoint, aim the axis towards the right capsule |
| Wheel over section, F | Change spacing in 10 mm steps, restore programmed pair and reset trace scale |
| M, I | Toggle +50 mm displacement, toggle pressure, velocity and energy density at midpoint |
| Space, comma or period | Run or hold the display, halve or double the time step |
| Left, Right, Home, End | Step one sample, seek to start or end |
| Click or drag traces | Scrub the field at the selected instant |
| D | Cycle through 96, 144 and 48 display samples on the longest side. Curved, filtered and diffracting surfaces also offer 32 |
| `[`, `]`, G | Change display gain by 3 dB, reset |
| R | Save a fresh stereo float32 WAV in Documents\ROOM V2 Recordings |
| P | Start or stop one buffered stereo audition at the source rate |
| F6, F5 | Edit the live Lisp program, apply it |
| Q or Esc | Return to the prompt |

The clock in the status line gives the instant displayed. `dt` gives the number of source samples per animation frame. A pending field keeps the preceding frame visible. Audition is independent and uses a common gain of 0.1 divided by the greater of 1 and the peak numerical pressure. The file stores pascals directly. Values can exceed 1. Set playback level accordingly when using an external player.

The shell options `-Start` and `-Gain` select the zero-based start frame and positive integer drive scale. The WAV layout lives in [stereo-input.lisp](samples/stereo-input.lisp). It is a single literal string. T80 fills `{0}` with the WAV path, `{1}` with the start frame and `{2}` with the gain. Opening a WAV does not run Lisp code. The live Lisp program returns these lines. Use decimal points for fractional values.

```text
VIEW 6000 4400 2600 100
MIC 3000 2700 1300 1 0 0 180
POINT 1500 1100 1250 0 1 0 0 1 C:/data/pulse.wav
POINT 4500 1100 1250 0 -1 0 0 1 C:/data/pulse.wav
FACE 0 4400 0 6000 4400 0 6000 0 0 0 0 0
FACE 0 0 2600 6000 0 2600 6000 4400 2600 0 4400 2600
FACE 0 0 0 6000 0 0 6000 0 2600 0 0 2600
FACE 6000 0 0 6000 4400 0 6000 4400 2600 6000 0 2600
FACE 6000 4400 0 0 4400 0 0 4400 2600 6000 4400 2600
FACE 0 4400 0 0 0 0 0 0 2600 0 4400 2600
```

- `VIEW` gives the display extents in mm and observation length in ms (1–500). Only the six `FACE` lines introduce reflecting surfaces. Remove them for free space.
- `MIC` gives the midpoint in mm, three components of a nonzero left-to-right direction and the spacing in mm.
- `WAVE` gives x, y and z in mm, delay in microseconds, then 2–24001 signed drive samples at 48 kHz. `mist:preview` emits this row for a Lisp wave function.
- `PULSE 1500 1100 1250 0 1 120` places the default pulse source. The fields give x, y and z in mm, delay in microseconds, signed gain and duration in sample intervals. A single Hann-windowed cycle spans 120 intervals at 48 kHz. Opposite samples cancel in the time integral. A scene containing `PULSE` uses the 48 kHz clock, starts at rest and reveals the traces as time advances.
- Each `POINT` gives x, y, z in mm, delay in microseconds, signed gain, start frame, channel (0 or 1), comma-separated causal FIR taps and a full path. A single tap of 1 passes the selected channel unchanged. A gain of 0 mutes it. Add a line for each source.
- Use mono or stereo PCM16/24/32 or float32 WAV files at one common rate of 8–192 kHz, up to 16,777,216 frames per file. One unit of drive gives one pascal at one metre in free space. A causal cubic reconstruction adds two samples of common latency. At 48 kHz its worst fractional-delay attenuation is about 0.04 dB at 5 kHz and 8.4 dB at 20 kHz. The default chamber is lossless. The end of the record is a time limit.

### Flat and pitched ceilings

```powershell
mist -Scene Hall
mist -Scene Gable
```

[Hall](samples/mist-hall.lisp) declares six polygons. [Gable](samples/mist-gable.lisp) declares seven. Both cover 15.5 × 24 m and have a mean ceiling height of 9.2 m. The pitched faces meet 12.2 m above the centre aisle, with eaves at 6.2 m. Both scenes use the same stage, seats and 180 mm stereo spacing. The pulse preview spans 85 ms.

From the T80 installation directory, use a dry WAV and new output paths to record both seats and the rear impulse response. The final two outputs are optional.

```powershell
.\lisp\t80-lisp.exe --run .\samples\mist-hall.lisp -- dry.wav flat.wav flat-close.wav flat-ir.wav
.\lisp\t80-lisp.exe --run .\samples\mist-gable.lisp -- dry.wav gable.wav gable-close.wav gable-ir.wav
```

Both programs retain 750 ms of specular arrivals per input sample and use uniform path loss with `:t60 2.2d0`. The impulse ends at the cutoff. The three-second gable exceeds the receiver search limit. No tail is added.

### Voice recording

[MIST](#materials-and-stereo-recording) computes the stereo impulse response or applies it to a dry WAV. The [historical reference program](docs/mist-voice/) uses an independent rectangular image series outside T80. The [path loop](docs/mist-voice/Program.cs) runs once per capsule.

The [voice study](README.md#acoustic-field-simulation) uses the source and microphone positions from `mist -Scene Pulse`. The source plays a synthesized voice. The recording adds uniform damping to the rigid chamber. Each path of length `r` metres contributes the source signal delayed by `r / 343` seconds and scaled by `10^(-3 r / (343 × 1.2)) / r`. The 60 dB decay time is 1.2 seconds.

The three-second recording includes 66,490,602 paths to the left capsule and 66,490,711 to the right. The receiver calculation runs at 192 kHz. Both MP3s use 48 kHz audio, matched in RMS level from 0.30 to 1.70 seconds with one gain per recording.

The display evaluates the chamber modes through 800 Hz. The animation shows instantaneous pressure from 340 to 380 ms. The real-time video shows RMS pressure over 33.3 ms. Both use the full-band recording for the signed traces.

### Empty Room

Both takes use the same synthesized speech, damping, stereo gain and 180 mm capsule spacing. Coordinates are in metres. The stereo axis points from left to right.

| Recording | Source | Microphone midpoint | Stereo axis | Coupled modes |
|---|---|---|---|---:|
| [Original](docs/images/mist-empty-room-original.mp4) | 1.500, 1.100, 1.250 | 3.050, 2.700, 1.300 | 1, 0, 0 | 1,242 |
| [Asymmetric](docs/images/mist-empty-room.mp4) | 1.363, 1.237, 1.523 | 3.343, 2.781, 1.173 | 0.96, -0.28, 0 | 4,117 |

The 6 x 4.4 x 2.6 m chamber has 4,117 nonuniform Cartesian modes through 800 Hz. At each point, multiply the three axis factors. Each factor is `cos(pi * mode index * position / side length)`. Count a mode when the absolute product of its source and capsule values exceeds `1e-12`. Both capsules give the same count. At half height the original microphones miss every odd vertical mode. A nonzero coupling can still be very weak.

Each 9.5-second take uses a three-second stereo impulse response. At the cutoff, propagation loss alone is 150 dB. The section follows the microphone height.

## Materials and stereo recording

```powershell
mist -Scene Materials
```

Six polygons enclose a 6 × 4.4 × 2.6 m chamber. The ceiling has a lining. Press **F6**, change `(treated t)` to `(treated nil)` and press **F5**. The first arrival at each capsule stays put. The two responses first diverge when the ceiling reflection arrives, at 10.232 ms on the left and 10.450 ms on the right, before the common interpolation delay.

The [Lisp program](samples/mist-materials.lisp) uses a 24 ms pulse view. With a dry WAV it records the same geometry twice, once for each ceiling, retaining 360 ms of arrivals per input sample. From the repository root, supply two new output names. The last argument is an optional cache directory.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\mist-materials.lisp -- dry.wav bare.wav lined.wav .\out\mist-cache
```

The two files use the same source level, position, clock and microphone. No gain matching is applied. Output is stereo float32 pressure, in pascals for a calibrated drive. The frame count is the longest input plus the response length minus one. The response horizon cuts off the impulse, including any unfinished filter tail. Extend it to check the influence of late arrivals.

### One reflecting panel

```lisp
(defparameter *studio*
  (mist:scene '(6000 4400 2600)
    (mist:microphone '(3343 2781 1173) :axis '(96 -28 0) :spacing 180)
    (list (mist:source '(1363 1237 1523)))
    :horizon-ms 40
    :faces (list (mist:face :ceiling
                   '((0 0 2600) (6000 0 2600) (6000 4400 2600) (0 4400 2600))))))

(defparameter *before* (mist:compile-scene *studio* :cache "responses"))
(mist:set-material *studio* :ceiling
  (mist:material (lambda (mu rate)
                   (declare (ignore rate))
                   (list (- 0.9d0 (* mu 0.5d0)) (* mu 0.35d0)))))
(defparameter *after* (mist:compile-scene *studio* :cache "responses"))

(mist:record *before* :impulse "panel.wav")
(mist:record *after* :impulse "lining.wav")
(mist:info *after*)
```

- Dimensions and coordinates are in millimetres. Silence surrounds the panel. Add polygons with either winding. A name can select a group of faces. Where coplanar faces overlap or share an edge, the first declared face owns the hit.
- Omit the material or pass `nil` for rigid reflection. A tap list such as `'(0.4d0 -0.2d0)` gives an angle-independent signed pressure response. Zero reflection still blocks the direct path.
- A material function receives the absolute incidence cosine `mu` and sample rate in Hz. It returns 1–256 causal FIR taps. The default knots are 0, ¼, ½, ¾ and 1, from grazing to normal. Supply `:cosines` to change them. MIST interpolates coefficients linearly between knots. The absolute tap sum at each knot may be at most one. This sufficient bound keeps the reflection magnitude at or below unity. The example lining is an illustrative filter.
- A path multiplies its wall responses, delays the result by its total flight time and applies spherical spreading once. These are specular reflections. Filtered surfaces and distributed loss currently require edge diffraction to be off. The material view uses **I** for midpoint pressure. In a raw surface program, place `REFLECT 1 0.4 -0.2` immediately after a `FACE`, or supply 2–65 consecutive rows with strictly increasing cosines from 0 to 1.
- `:horizon-ms` counts from emission time zero and includes source delays and propagation. For the full LISTEN waterfall include 500 ms beyond the direct arrival. For example, a 520 ms horizon leaves 500 ms after an arrival at 20 ms. A longer sweep or extra silence adds no reflections.
- For convex reflecting panels parallel to the coordinate planes, MIST searches continuous ranges of directions from each capsule to all sources. Each edge and crossing order splits the range. MIST folds each distinct candidate path back onto the surfaces and tests its visibility. Different paths with equal travel time add at the capsule. Other planar scenes use the general image search. Both searches stop with an error if they exhaust their budget. Neither adds a statistical tail.
- Before compiling, evaluate `(mist:estimate *studio* :cache "responses" :budget-ms 5000)` on its own. Omit `:cache` for a cold estimate. The probe checks the resolved scene at the requested horizon and rate. It writes no files and starts no recording. The probe budget is a soft time limit in milliseconds. Use `mist:compile-scene` separately to proceed.
- `:cached` means the matching transfer passed verification. `:measured` reports a timed run. `:estimated` projects search time from a sample. `:unknown` withholds the projection if the sample is too small, uneven or suggests an excessive search. `:limit` reports a failure encountered during the probe. `:elapsed-ms` measures the probe. `:search-ms` excludes playback, convolution and file output. Read `:detail` for the timed stages.
- Long axial probes time shuffled angular sectors, using finer subdivisions to sample more directions. General planar probes retain up to 32 randomly selected branches at each reflection depth, weighting each sampled branch by its inverse selection probability. `:completed` and `:total` count probe sectors or rounds of tree sampling. The relative standard error describes sample scatter only. Partition overhead, rare paths, machine load, final visibility checks and material filtering can change the total time. Other engines report a measured time if they finish within the probe. No sampled paths enter the transfer.
- `mist:preview` returns the interactive pulse scene for **F5**. `mist:compile-scene` freezes one pair of impulse responses per source at 48 kHz by default. Use `:rate (mist:wave-rate "dry.wav")` for another clock. All drives must share it. `mist:response` returns a copy of one channel, with `:source 0` and `:capsule :left` as defaults.
- `mist:record` writes stereo by default. Use `(mist:record bank "pulse.wav" "mono.wav" :capsule :left)` or `:right` to record one capsule at its original gain. The [one-wall check](samples/mist-plane.lisp) compares the direct pulse at 10 ms and its rigid reflection at 20 ms with the input, correcting for distance and the common two-sample latency. Run `t80-lisp --run samples/mist-plane.lisp -- wall.wav` for a 44.1 kHz impulse or append a short mono WAV to use its clock.
- Replace `:impulse` with a WAV path for channel zero. For multiple sources supply a list in source order, for example `(list (mist:drive "a.wav" :gain 0.5d0) (mist:drive "b.wav" :channel 1 :gain -1))`. Set `:delay-us` on each source. MIST writes new files only.
- `(mist:sweep bank "Virtual.wav")` drives all sources together with the six-second LISTEN sweep at −36 dBFS per source. It writes a new stereo float WAV at the bank rate, with 0.6 s of lead-in, the full response tail and 1.1 s of trailing silence. The channels retain signed pressure. No audio device opens.
- `(mist:sweep bank "Low.wav" :start-hz 10)` adds the octave below the first displayed band. The default is `:start-hz 20`. `listen -SweepFile .\Low.wav` reads the reference from the WAV’s `T80S` chunk. Keep the original file for analysis. LISTEN treats untagged files, including earlier MIST sweeps, as 20 Hz starts.
- Changing a face leaves earlier compiled responses intact. The optional directory holds one checksummed `.mist` file per numerical scene, with double-precision samples. Compiling again looks up the resolved geometry, clock, horizon, source positions and delays, capsule positions, propagation settings and filter coefficients. The drive is independent. `mist:info` reports the key and `:reused` flag. A damaged entry raises an error naming the file.
- Offline planar specular recordings accept 1–3000 ms. Previews, curved surfaces and diffraction accept 1–500 ms. The horizon sets a time limit. Complex searches can reach the computation limit earlier. To migrate old `:box t` programs, supply explicit polygons in `:faces` as in [Pulse](samples/mist-pulse.lisp). Optional `:t60` in seconds adds uniform pressure loss with distance. The [voice reference](docs/mist-voice/) uses `:t60 1.2d0`.

Run a trusted, self-contained scene with `mist -Scene '.\samples\mist-vault.lisp'`. The last form returns a scene string, usually from `mist:preview`. **F6** opens the evaluated source in Vi. **F5** updates this block. The original file stays unchanged.

## Curved surfaces

```powershell
mist -Scene Vault
```

A point source fires along the axis of an open barrel vault. The display opens at 15.792 ms, as the return crosses the stereo pair. Press **Home**, then **Space** to watch from the start. Press **F6**, change `(dome nil)` to `(dome t)` in the [program](samples/mist-vault.lisp) and press **F5**. The source, microphones and radius stay fixed. Compare the pressure at the same instant.

For an open-ended gallery leave `(dome nil)` and change `(gallery nil)` to `(gallery t)`. A rigid floor joins two 1 m side walls under the arch. The source and stereo midpoint move down to 850 mm to keep the side-wall reflections clear of the joint. To isolate the effect of the panels, keep that height and change `:faces faces` to `:faces (list roof)`. The gallery retains the [single curved return](#reading-curve-1) model.

Drag the volume with the left button to orbit or the right button to pan. The perspective camera keeps the same focal length as it turns. The wheel magnifies about the panned centre. Double-click the volume or press **0** to restore the camera. The [stereo controls](#stereo-mist) still apply to the section and traces. **I** reads signed midpoint pressure.

Use either surface in the `:faces` list of a `mist:scene`.

```lisp
(mist:vault :roof '(3000 2400 1000) 2100 5100 :axis '(1 0 0) :half-angle 90)
(mist:cap   :roof '(3000 2400 1000) 2100 :half-angle 77)
```

The centre is the midpoint of the cylinder axis or the centre of the sphere. Radius and barrel length are in millimetres. The half-angle extends from the crown to the rim, up to 90 degrees. The default `:crown` points up. The component of `:axis` perpendicular to the crown sets the barrel direction. There are no end plates. Both forms take the same `:reflection` laws as [flat faces](#materials-and-stereo-recording).

To record a dry WAV through the same aperture, run from the repository root. The 26 ms impulse response is compiled once per geometry, material, microphone, source and sample rate. The drive can be longer.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\mist-vault.lisp -- dry.wav vault.wav responses
```

### Reading CURVE 1

MIST evaluates the direct wave, visible planar reflection paths and a single return from each smooth aperture. Each leg to and from the aperture must be unobstructed. A curved panel blocks paths even with a zero reflection coefficient. Mixed planar and curved bounces, repeated curved returns and the separate edge diffraction solver are excluded.

The aperture calculation uses the [symmetric Kirchhoff integral, Vercammen, equation 2](https://dael.euracoustics.org/bin/EAA/aaua_dl?document_id=64912#page=2) with approximate boundary data. For source and receiver distances `s` and `r`, absolute normal cosines `a` and `b`, and the drive `g` delayed by the source delay and `(s+r)/c`, the rigid contribution is

```text
dp = ((a/s + b/r) g + (a + b) g' / c) dS / (4 pi s r)
```

The geometry, normals and area element are analytical. Gaussian quadrature evaluates the integral numerically, with local refinement near a source or receiver. For an angle-dependent material the model uses the mean of the two cosines. This is a reciprocal approximation away from the specular direction.

The pitch beside `CURVE 1` is the nominal integration spacing. For a pulse it defaults to the shorter of 36 mm and 1/24 of the distance sound travels during the shortest pulse. WAV and compiled responses use `c / (4 × sample rate)`. To check convergence, set `:pitch-mm` on the scene and repeat at half the spacing. The cache distinguishes both calculations. Sharp shadows deserve particular attention.

**D** changes only the display sampling. On first play, short pulse scenes buffer the pressure at each display point for every source sample when the buffer fits in 128 MiB. Larger displays evaluate each requested time separately. The probe and the stereo recording always evaluate their own positions.

## Finite surfaces

```powershell
mist -Scene Geometry
```

A single pulse travels from a room with two 45° corners, a screen and a shelf into a second room. The first direct paths to the left and right capsules take 10.965 and 11.489 ms. Scrub to 14.792 ms. A section at 1.30 m cuts through the opening. The black wedges on either side are in the shadow of the divider.

Press **F6** to edit the [geometry program](samples/mist-geometry.lisp). Change `(span 1400)` to `(span 0)` and press **F5**. The first room remains active. Neither capsule receives a signal. Restore the opening and move the microphone through it.

Use the [stereo controls](#stereo-mist) to turn the camera, aim the pair, change spacing and record. The section follows the microphone in height. **I** reads signed pressure, particle velocity, instantaneous intensity and energy density at the midpoint. This reading is independent of the arithmetic mean of the capsules. For a single point set spacing to zero.

| Control | Displacement |
|---|---|
| H, L | −1, +1 mm in X |
| J, K | −1, +1 mm in Y |
| Minus, plus | −1, +1 mm in Z |
| Down, Up | −50, +50 mm in Z |
| Page Down, Page Up | −500, +500 mm in Z |

### Surface program

The following Lisp string describes a single upright reflector with open space around its edges. Remove the last line to measure free propagation.

```lisp
"VIEW 6000 4400 2600 24
MIC 4100 2700 1300 1 0 0 180
PULSE 1500 1100 1250 0 1 120
FACE 500 0 0  5500 0 0  5500 0 2600  500 0 2600"
```

- `VIEW` specifies width, depth and height in mm from the origin, followed by duration in ms. Sides range from 200 to 100000 mm and duration from 1 to 500 ms. The view has no implicit walls. Replace legacy `BOX` headers with `VIEW` and describe every reflecting panel with a `FACE` line.
- `MIC` comes second. Keep the midpoint, capsules and sources strictly inside the view and off all surfaces. A receiver must clear the sources.
- Add 1–64 `PULSE` or `POINT` sources and up to 256 `FACE` lines in any order. Each face is a two-sided sheet of zero thickness with rigid reflection by default. Give 3–256 coplanar vertices as X Y Z triples in mm, in perimeter order with either winding. The last edge closes automatically. Concave outlines are valid. Use separate panels around a hole.

### Reading a shadow

For each source MIST unfolds successive mirrors and clips the possible ray directions to the reachable apertures. The time window limits path length. For each receiver it folds the path back, checks every contact against the original polygons and checks every leg for obstruction. A convex envelope used during the search can span a doorway. Only the actual panels can reflect or block a path.

Coplanar seams count once. Distinct paths of equal length add. A hit on a finite rim counts as contact. Simultaneous hits on mutually perpendicular faces use one mirror order. Grazing and simultaneous oblique contacts have no general specular continuation. Geometry comparisons use a distance tolerance of 10⁻⁹ m.

For a path of length `r`, final unit direction `n` and drive `a` with time integral `A` from rest, the contribution in SI units is

```text
u = t - delay - r/c
p = a(u)/r
v = n (p/c + A(u)/r²) / rho
c = 343 m/s      rho = 1.2 kg/m³
```

Sum signed pressures and vector velocities before forming intensity `p v` and energy density `(p²/(rho c²) + rho |v|²)/2`. Rigid reflections preserve pressure polarity. The microphone uses continuous path lengths and the same cubic drive as the probe. Only the display samples a spatial grid.

The default specular field cuts off at a finite rim. Press **E** to hold the displayed instant and recompute the volume, section and stereo recording with **EDGE 1**. Press **E** again to compare. Camera, gain and microphone placement stay fixed. In this mode **I** reads signed pressure. **D** cycles 32, 48, 96 and 144 display samples along the longest side. The two capsules use the same path integrals at every display resolution.

Set `(diffraction 1)` in the Lisp program to open directly at sample 710 or the last sample of a shorter record. A `VIEW` program accepts one `DIFFRACTION 1` or `DIFFRACTION 0` line after `MIC`. Split crossing panels at their intersection. The solver derives the exposed rims and angles from the panels. It traces specular paths to each edge from the source and from the receiver, then integrates the rigid wedge response over the intervals visible from both ends. See [Svensson, Fred and Vanderkooy](https://user.faktiskt.io/svante/JASA106_2331_Svensson.pdf) and the [independent probe checks](tests/T80.Tests/DiffractionFieldTests.cs).

Each additional path in EDGE 1 bends at one edge. The [doorway study](docs/mist-doorway/) includes selected two-edge paths. Their omission in EDGE 1 leaves some discontinuities where an edge itself passes into shadow. Neither mode models transmission, absorption or diffuse scattering.

For one closed convex rigid polyhedron in free space, use `:diffraction-order 2` with `mist:compile-scene` to include successive diffraction at two edges. The [analytical model and limits](docs/mist-double-diffraction.md) and [inclined prism example](samples/mist-double-diffraction.lisp) describe this offline mode. The ordinary live volume retains the specular and EDGE 1 settings.

Run `mist -Scene Solids` for the [interactive pressure volume](docs/mist-solids.md). **B** and **N** switch between free space and the five Platonic solids. **E** compares propagation through zero, one and two edge interactions. **T** changes the drive. **D** switches between 36 × 24 × 24 and 54 × 36 × 36 observations for the active solid. The monochrome view shows the volume at left and a section above the signed traces at right. A zero in deep shadow can indicate missing higher orders.

### Verification and cost

The [six-panel comparison](tests/T80.Tests/PlanarFieldTests.cs) uses a 6 × 4.4 × 2.6 m rigid chamber and repeats the experiment after rotating and translating the entire scene. Against the independent [image series](docs/mist-voice/ChamberReference.cs), the maximum absolute difference over 1,920 stereo frames at 48 kHz was 5.17 × 10⁻¹³ Pa in the aligned case and 2.99 × 10⁻¹³ Pa after rotation. [Path tests](tests/T80.Tests/PlanarPropagationTests.cs) check divider seams, reciprocity and the display cache. The [Lisp test](tests/T80.Tests/PlanarSceneTests.cs) moves the doorway and then closes it.

The 24 ms program generated 1,752 candidate paths through order eight. Of these, 22 reached the left capsule and 17 the right. One Release run on an i7-9750H took 35 ms to build the search and 85 ms for 100 subsequent stereo captures in total. The table gives CPU time for the volume and section together, excluding drawing. Warm timings cover 95 instants at fixed height. Memory is the approximate increase in live managed storage after the first field.

| Volume | Section | First field | Warm median | Warm 95th percentile | Memory |
|---|---|---|---|---|---|
| 96 × 59 × 35 | 576 × 354 | 1.00 s | 5.3 ms | 12.5 ms | 10.8 MB |
| 144 × 88 × 52 | 864 × 528 | 2.60 s | 13.7 ms | 31.3 ms | 23.9 MB |

The search reuses mirror sequences per source position. The display caches visible runs along each row and recomputes uncached rows. With P distinct planes the unpruned search can grow as P to the power of the reflection order. There is no fixed order cutoff. A search exceeding 100,000 candidates or 2,000,000 clipping constraints stops with an error. Shorten the observation window to reduce the search.

## Pulse

```powershell
pulse
pulse '.\left sub.wav'
```

`pulse` opens a silent experiment. `SIM` runs a synthetic box and crossover with two resonances and a reflection. For `IR`, supply a mono impulse response exported as a WAV file. File trials open with zero cut. The experiment runs in the local Lisp image. It leaves the audio devices and processor settings alone.

Press **A** at 42 Hz, then **D**. The first resonance changes considerably. Move to 73 Hz with the cursor and read the second one with the same filter.

| Control | Operation |
| --- | --- |
| Left, Right, wheel | Move the burst in 1 Hz steps |
| Click the lower plot | Select a burst frequency on the logarithmic axis |
| F | Move the filter centre to the burst |
| Up, Down | Raise or lower the filter gain in 1 dB steps from −12 to 0 dB |
| Page Up, Page Down | Increase or decrease Q |
| A | Compare bypass and twenty cuts at the current burst frequency |
| B | Bypass or restore the cut |
| D | Exchange the magnitude plot for a series of burst tests with the cut held fixed |
| F6, F5 | Edit the Lisp experiment, run it again |
| Q, Esc | Return to the prompt |

`DRIVE` is the input burst. `RAW` and `EQ` predict acoustic output before and after the trial filter on one vertical scale. The vertical line marks the end of the burst. `TAIL` compares the energy after that line to the energy during the burst for each trace. `ACTIVE` reports the change in energy during the burst itself.

In `MAG`, the dim line shows the original response relative to its highest plotted bin. White shows the prediction on the same scale. In `TAIL`, each dim point and white point show the two energy ratios at a single test frequency. Editing the filter returns to `MAG`. The short horizontal mark above the plot indicates filter centre.

For gate timing, file formats and repeatable batch experiments see [Pulse in Lisp](LISP.md#pulse).

## Room

```powershell
room
room -Simulate
room -Setup .\living-room
room -Flex .\stereo
room .\living-room
```

[Flex HT](FLEX.md) measures one seat with two mains and two independently driven subs. It reads a Device Console export, fits both subwoofer banks, checks the re-export and compares a new measurement with the prediction.

[Setup](SETUP.md) lets you identify the speakers by ear. Before each recording, **Test sound** checks that the microphone can hear the timing speaker and resolve the bass sweep. **Record** becomes available when the check passes.

`room` opens a silent five-position model. `room -Simulate` runs a [one-seat virtual playback experiment](ROOM.md#virtual-playback) through the sweep recorder and compares five proposed presets. The same [Lisp instrument](ROOM.md) accepts [measured responses](CAPTURE.md) from both mains and two independently driven subs. Measurement folders open in **SUM**, which compares the measured sum with the three paths added using their measured phase and magnitude. **C** switches between SUM and PLAN. **X** opens the [crossover controls](CROSSOVER.md). **A** fits a common plan for both inputs, **D** shows settling, **V** shows cancellation, **P** reads the settings and **Q** leaves the display. The processor remains under manual control.

Run `lisp .\samples\compare-room.lisp` from the output directory to examine a [paired A/B experiment](AUDITION.md). **M** exchanges the recorded levels and a common level match.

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
