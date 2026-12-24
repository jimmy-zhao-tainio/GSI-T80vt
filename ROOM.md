# ROOM

ROOM measures each input separately. Every subwoofer gets its own delay, trim and polarity. The same settings and shared EQ apply across the programme inputs and listening positions.

From a new T80 PowerShell window, enter `room`. The built-in experiment calculates a candidate for three synthetic positions. Two more positions, marked TEST, are excluded from both the search and the reference level calculation. Select one with **Up**. Move through the crossover with the arrow keys or click the graph. The circle on the right shows how each path contributes to the sum.

## Flex HT

Enter `room -Flex .\stereo` for the [single-seat stereo survey](FLEX.md). ROOM reads the routing from a preset, holds both main paths and the crossover fixed and writes a candidate for the two subwoofer outputs. The final sweep measures the result at the microphone.

## Virtual playback

Enter `room -Simulate` in T80. The [Lisp experiment](samples/room-replay.lisp) runs 29 silent sweeps with two mains and two subs. For a different array, use `room -Simulate -Subs 4`. The simulator accepts one to six subs. Allow about a minute for the initial calculation. Switching between the recorded results is immediate.

| Key | Replay |
| --- | --- |
| 1 | Fixed. Optimize the subs with both corners held at 80 Hz. |
| 2 | Fit. Minimize target error from 20 to 160 Hz. |
| 3 | Tail. Try small delay changes after the response fit. |
| 4 | XO. Give the octave around 80 Hz double weight. |
| 5 | Sum. Look for less cancellation after the response fit. Open the loss graph. |
| F | Follow the [signal paths](#signal-paths) or return to the overview. |
| V | Switch between the isolated outputs and the cancellation graph. |
| Up, Down | Left, right or both inputs |
| Left, Right, wheel | Move the frequency cursor |
| Click | Read a frequency, choose an input or select a replay |

The upper graph shows error relative to a single target. Grey is the original preset and white is a fresh replay. Zero means the measured pressure has the requested magnitude. The initial lower graph shows the original isolated outputs in dB relative to REF. The upper and lower plots have different vertical scales. **Largest error** retains the sign of the largest departure from target. **Late / early** uses the [same time windows](CROSSOVER.md#calculation) in both recordings.

The bench uses synthetic linear drivers, distinct propagation delays, three early reflections per driver and different coupling to four common resonances. The virtual mic has a flat response, with repeatable noise and small gain variations. There is one listening position. It models neither a specific loudspeaker nor a particular room.

1. The setup schedule supplies ten takes for the default pair. Each additional sub adds two takes. Each input drives its main, each sub, their sum, then a repeat. The opposite main carries the timing markers.
2. ROOM fits the recovered impulse responses with both main paths locked. The virtual processor receives only the resulting filter, delay, trim and polarity settings. It builds time-domain responses from the original drivers and replays the probe through them.
3. Each of six presets gets fresh L, R and simultaneous L+R recordings. For **Both**, each input carries half of the same sweep. Each sub therefore receives a unity feed. All pressures add at the microphone before recovery. This stimulus is excluded from fitting. The right main carries the reference. A final repeat of the original L+R sweep checks variation.

**Fixed** holds only the corners fixed. The other fits may select different delays, levels, polarity and EQ as well as a different sub corner. A difference between presets cannot be attributed to the corner alone.

### Signal paths

Press **F** or click **Paths**. Start at 34 Hz on **2 Fit** with **Both** selected. Read down the cursor. Click any graph to move it, or step by 1 Hz with the arrows or wheel. Click a trace name to follow that speaker through its correction. Click again to restore the other traces. In the simulation, selecting a trace leaves the preset unchanged. In a measurement project, selecting a sub also directs manual adjustments to that output.

1. **Isolated** shows the original response of each speaker at the seat, including the room and any filters already in use. Each main is shown at full input level. Small solid dots distinguish the sub curves. The sub traces come from the selected input, or the left survey for **Both**.
2. **Correction** shows the proposed change on each output. Gain includes trim, EQ and the change in crossover response. A locked main stays at 0 dB. The phase column includes delay, filter phase and polarity. An inversion alone changes phase by 180 degrees while leaving the gain curve flat.
3. **Sum** compares the original all-on recording with the projected result and the dotted target. ROOM applies the changes to each complex response and adds pressures before converting to dB. The first and last graphs use the same REF. Check each graph's vertical scale.

In the simulator, rings mark the fresh replay. Use **1** to **5** to compare settings without moving the cursor. For **Both**, the virtual recorder starts every take on a common sample clock. ROOM uses the measured marker offsets to express both mains relative to the right marker, then adds half of each main and every sub at full level. The simultaneous recording stays out of the fit.

In a measurement directory, press **A** to fit. Before fitting, the correction is flat and the projection is the original complex sum. **Up** and **Down** select the input and seat. The adjacent main traces are for comparison. Each projected sum uses one input's captures with a common timing reference. Use [A/B](AUDITION.md) for a fresh physical measurement.

### Cancellation

Select **5**, then **2** to compare Summation and Response at the same frequency. The upper curves are fresh recordings. The lower graph shows cancellation calculated from the individual simulated output paths at the selected settings. The white curve shows total loss in dB. The bands below it show contributions from the subs, the two mains when **Both** is selected, and the interaction between the combined mains and subs. The cursor table compares the original preset with the trial. **AVG** is the mean in dB weighted by 1/f.

For example, near 105 Hz in the default two-sub room, most of the roughly 13 dB loss comes from the main and sub groups opposing each other. In **Both**, the full-band average falls from 3.52 dB originally to 1.48 dB with Response and 0.76 dB with Summation. The measured RMS errors for those presets are 5.425, 1.208 and 1.107 dB respectively. Press **5** and **F**. S1 has an all-pass section at 113 Hz. S2 has a 3 dB cut at 127 Hz. Both mains retain the original 80 Hz high-pass.

The simulation uses a common clock for all speaker paths for this diagnostic. The optimizer only sees the separate left and right surveys. Their timing references differ, so ROOM never adds the two recovered inputs directly.

### Reading a dip

In the default simulation, select **Fit**, **Both** and move to 44 Hz. The simulated original sits 3.53 dB above target. The replay is 1.32 dB below. The 34 Hz peak falls from +12.51 to +2.18 dB in the same run. All-speaker RMS error falls from 5.43 to 1.21 dB. The largest remaining positive error is near 151 Hz. The deepest dip is near 47 Hz.

The two subwoofers can both have substantial output at a frequency and still sum poorly. Check their relative phase in the [ROOM phasor plot](#fit-the-outputs) before adding EQ. In this example the whole-band fit uses an 87 Hz sub low-pass. **Fixed** retains 80 Hz and achieves 1.27 dB RMS. Both keep the main high-pass at 80 Hz. These are results for the virtual paths in the sample.

With `room -Simulate -Subs 6`, compare **Fit** and **Cancellation** on **Both**. Target error falls from 8.59 to 0.98 dB RMS while average cancellation rises from 4.81 to 5.78 dB. A flatter response can cost more headroom.

### Retain the recordings

From the repository root, supply a **new** directory. The interactive command runs in memory.

```powershell
.\out\lisp\t80-lisp.exe --run .\samples\room-replay.lisp -- .\out\virtual-room 6
python .\tests\room-replay.py .\out\virtual-room 6
```

Omit the final count from both commands to run the default pair. In `report.txt`, **max gap** gives the largest absolute difference in dB between projection and replay at the 141 frequencies. The first command writes this report, the design impulses for each input, eighteen replay impulses in `playback` and six raw all-speaker microphone recordings in `mic`. The [optional NumPy check](tests/room-replay.py) derives magnitudes directly from the raw sweeps and compares them with the recovered impulses. Inspect the two fitted channels separately. A simultaneous recording tests coherent mono bass at the original seat.

## Measurements

Enter `room -Setup .\living-room` for the [visual layout and measurement sequence](SETUP.md), or [import REW measurements](CAPTURE.md). Leave the current crossovers, bass routing and protective filters in place. Verify the high-pass on the mains before playback. Setup has eight outputs. With two, three or five mains, up to six, five or three subs respectively can be measured separately. For each programme input, measure the main alone, each sub alone, their sum and a repeat of that sum. Keep the microphone fixed at ear height throughout. Additional seats are optional. A directory beginning with `check-` is read for inspection only.

```text
living-room/
  fit-M1-L/
    main.wav
    sub1.wav
    sub2.wav
    sum.wav
    repeat.wav
  fit-M1-R/
    ...
```

Number the isolated subs from `sub1.wav` upwards, without gaps. Keep the same number and order for all inputs and seats. `sum.wav` is a fresh measurement of the main and all subs playing together. `repeat.wav` is an optional second take of that sum. Each group needs equal-length 48 kHz mono impulses with a common time origin and gain. Use the same sweep level across positions. Allow room for the full decay, up to 21 seconds per file. The [offline sweep bench](MEASURE.md) provides a separate check on synchronous file processing.

```powershell
room .\living-room
```

### Check the sum

A measurement directory opens in **SUM**. Grey is the complex addition of the isolated responses. White is the measured sum. **RES** gives the RMS magnitude of their complex difference relative to the measured sum across 20 to 160 Hz, in dB. More negative values mean closer agreement. **REP** measures a repeated take against the first sum in the same units. If RES is large compared with repeat variation, check routing, timing and signal level before fitting. Inspect the individual traces at the crossover too. A single residual can conceal a local error.

### Fit the outputs

Press **X** to inspect the [crossover and main protection](CROSSOVER.md). **Unconfirmed** retains the measured filters. **Locked** leaves both mains entirely alone. Choose **Optimize** to run with these controls, or **A** from the main graph to run with the current settings. In **PLAN**, grey shows the measured baseline and white the prediction. The sloping line is the target. The vertical scale is relative to REF. The circle shows the main followed by each sub in measurement order as successive vectors at the cursor. The measured main points right. The ring marks the resulting pressure. The radius rescales to the longest partial sum at each frequency. In SUM, the white vector points directly to the measured total.

The small traces follow the same frequency axis. Each is centred on the target and clipped to ±12 dB. The numbers at right compare RMS deviations before and after the fit in dB. In SUM they show the residual. Only FIT rows enter the search.

| Control | Operation |
| --- | --- |
| Left, Right, wheel | Move by 1 Hz |
| Up, Down | Select a measurement |
| Click a trace | Set frequency and, in the lower rows, select a measurement |
| F | Open or close [signal paths](#signal-paths) |
| C | Check the measured sum or return to the prediction |
| X | Inspect the crossover, main lock, fit range and priority |
| A | Fit again from the original measurements |
| D | Compare measured and predicted settling, or return to the response |
| V | Compare the cancellation at the cursor with the original preset. Up and Down change inputs. |
| 1 through 6 | Select a subwoofer by measurement number |
| Page Up, Page Down | Increase or decrease its relative delay by 0.1 ms |
| G, H | Increase or decrease its trim by 1 dB |
| I | Reverse its polarity |
| R | Clear the trial settings |
| P | Read the output settings or return to the graph |
| F6, F5 | Edit the Lisp recipe and rerun |
| Q, Esc | Return to the prompt |

## Reproduce the calculation

At `CL>` enter

```lisp
(defparameter *lab*
  (room:prepare (room:read-sites "living-room") :rise 3))
(defparameter *trial* (room:fit *lab* :sections 3))
(room:settings *trial*)
(room:display *lab* :initial *trial*)
```

`(room:model)` supplies the simulated data. For vectors or individually named files use `(room:site-set name :fit main (list sub1 sub2 sub3 sub4) sum)` and pass a list of sites to `room:prepare`. The optional last argument is the repeat. Use `:check` for a held-out position. A hand-set trial is also a value.

```lisp
(room:retune (room:plan :subs '((2.40d0 -1 1) (0 0 1) (1.2d0 -2 -1) (0 -3 1))
                        :cuts '((45 -3 4)))
             (room:crossover))
```

Supply one triple per sub in measurement order. Each gives relative delay in milliseconds, trim in dB and polarity multiplier. Read the corresponding output list with `(getf (room:settings *trial*) :subs)`. For separate output filters, supply one bank per sub, for example `(room:plan :filters '(((:ap 113 2)) ((:peak 127 -3 1))))`. The first bank contains an all-pass section specified by frequency and Q. The second contains a peaking cut specified by frequency, gain and Q. Use `nil` for an unused bank. The two-sub forms `room:site` and `room:plan` with `:a` and `:b` remain available. Each shared cut specifies frequency in Hz, gain in dB and Q. `room:predict` takes one site and a plan. It returns 141 complex pressures at integer frequencies from 20 to 160 Hz, relative to the original main timing. `room:report` takes the prepared room and plan and returns the predictions with per-position error measurements.

From the standalone output directory, print the same fit and coefficient bank with

```powershell
.\lisp\t80-lisp.exe --run .\samples\room.lisp -- .\living-room
```

The driver reads the crossover choices saved by Setup. The short Lisp example above keeps both corners fixed. MIC, ADD and PLAN give the target errors of the measured baseline, the unmodified model sum and the predicted result. LOSS gives the predicted mean cancellation for that input. Unlike the UI, this command always fits its input. Review RES and REP before using the proposal.

### Reading pressure loss

At a given frequency let M be the complex pressure of the main and B1 through Bn the sub pressures, including filter phase, polarity, level and delay. The aligned pressure ceiling is the sum of their individual magnitudes. Group the subs first, then combine their resultant with the main.

```text
C = |M| + |B1| + ... + |Bn|
S = |M| + |B1 + ... + Bn|
P = |M + B1 + ... + Bn|

Between subs = 20 log10(C / S)
Mains / subs = 20 log10(S / P)
Total        = 20 log10(C / P)
```

With two simultaneous mains in the simulator, the first two sums start with |L| + |R| in place of |M|. A middle step replaces this with |L + R|. That drop is the L/R band. The allocation depends on grouping order. The total is independent of order.

This is a pressure comparison at the microphone. It cannot measure electrical efficiency, cone travel or amplifier headroom. The aligned ceiling is a reference. A single physical delay cannot generally line up every frequency. Fully silent bins have no vote in the average. Total cancellation is capped at 120 dB.

`(room:cancellation site plan :upper 160)` and the `:cancellation` entry in each report row return `:subs`, `:mains`, `:cross` and `:total` vectors for 20 through 160 Hz, plus `:mean-db` over the fit range. In a single-input survey the between-mains term is zero.

### Search

[The Lisp program](src/T80.Lisp/room.lisp) measures transfer functions by zero-padding to whole seconds and taking complex FFT bins. Each site has equal weight. The objective is squared error in dB weighted by 1/f, giving approximately equal weight to each octave. Default target rise is 3 dB from 160 down to 20 Hz. REF is the mean of the FIT sums in dB after subtracting the target shape, from 11/16 of the fit limit through the limit (normally 110–160 Hz). Supply `:reference-db` to hold an externally chosen level at 160 Hz.

ROOM compares two starting points. One adjusts each sub in turn. The other tries pairs of settings together, including changes that would be unfavourable on either output alone. The paired search uses both polarities, 2 ms delay steps and trims of 0, −3 and −6 dB. With zero existing sub delay this gives 42 settings per output. A single sub uses one grid. Two subs use all 1,764 pairs. Larger arrays step through adjacent pairs in capture order, ending with the last and first. Each trial includes the other speakers at their current settings. Six subs take 10,584 paired trials. The search permits delay changes of up to 12 ms and refines them down to 0.02 ms.

By default, each candidate gets up to three shared cuts. ROOM tests up to four local peaks above the target with gains of −2, −4 and −6 dB at Q 2, 5 and 9. For two subs, [Summation](CROSSOVER.md#summation-limits) can also add one all-pass section and one independent cut per output. `:sections 0` disables both shared and independent sections. After shared EQ, ROOM revisits alignment and each cut for up to three passes. The comparison retains the fixed-corner solution when an adjustable crossover gives no improvement. **Settling** can trade up to 0.15 dB of target error per FIT row for less predicted late energy. The search is local. Check distortion, clipping and listening preference separately.

## Test a preset

Press **P** for changes relative to the measured preset. ROOM keeps the added main delay at zero. Delays on the subs can increase. To allow reductions, supply one existing delay per sub in Lisp, for example `(room:crossover :delays '(2 3))` in milliseconds. Preserve the existing sub polarity for + and reverse it for −. Only a bare `room:plan` supplied without a design can convert a negative relative delay to a common timing offset.

`(room:flex-text *trial* :sub 1)` returns the first sub’s [48 kHz filter bank](https://docs.minidsp.com/product-manuals/flex-ht/dsp-reference/peq.html). Repeat for each output in measurement order. Shared cuts come first, followed by that output’s own sections. Each bank starts at section 1 and has room for ten sections. You can omit `:sub` when all filters are shared. Check available slots, existing EQ, [total output delay](https://docs.minidsp.com/product-manuals/flex-ht/signal-flow/output-channels.html) and headroom on a spare preset. Importing over existing sections changes the model. T80 sends no settings to the device.

Measure the candidate again at the listening position and any reserved positions. Compare fresh sums with [A/B](AUDITION.md) at the same target and reference. Keep the unadjusted readings and the level-matched comparison. Use [PULSE](LISP.md#pulse) to investigate lingering energy. A prediction is only as good as the acoustic sum it reproduces.
