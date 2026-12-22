# ROOM · Crossover

A high-pass corner of 80 Hz and a slope of 24 dB per octave specify two different things. The corner places the transition. The slope describes the eventual fall below it. A modelled LR24 high-pass at 80 Hz is down 6.02 dB at 80 Hz, 24.61 dB at 40 Hz and 48.20 dB at 20 Hz. These are electrical levels. The loudspeaker and room contribute their own response.

## One listening position

1. Open `room -Setup .\living-room`. Leave one microphone at ear height. Check the programme inputs, physical outputs and mutes on the processor. Save a copy of the active preset.
2. On **System**, press **X**. The first graph previews LR24 at 80 Hz on both legs. Check the actual high-pass on both mains before playing the sweep. T80 neither reads nor programs the processor. The sweep extends below the crossover.
3. Leave **Stage** on **Unconfirmed** if the filter details are unknown. This keeps both corners fixed. The subs can still be aligned and equalized. Selecting a stage asserts that the displayed settings match the preset used to record the paths.
4. Keep **Mains** on **Locked**. Press **Use settings**, then **Continue**. Follow [Setup](SETUP.md) for each input in turn. Measure the main alone, each sub alone, their sum and a repeat of the sum. Four subs require seven takes per input. Leave the mic fixed. Each programme gets its own timing reference. The calculation sums the paths within each programme and fits all programmes together.
5. In **Results**, inspect the measured sum against the sum of the isolated paths and the repeat. Check both rows. If the discrepancy is much larger than repeat variation, investigate the capture first.
6. Press **X** and set **Search** to **Keep corners** for the first fit. Record both errors. Then allow a search with the same target and level. Compare the rows and inspect the phasors near the handoff. **D** compares settling. **P** lists processor changes relative to the measured preset.
7. Apply a candidate manually to a spare preset. Record fresh sums and repeats on L and R, using separate folders for the original and trial. Use [A/B](AUDITION.md) at a common reference. Repeating the original at the end checks measurement variation. This verifies the result at that microphone position. An optional TEST position checks elsewhere.

## Which filters?

The [Flex HT bass management panel](https://docs.minidsp.com/product-manuals/flex-ht/signal-flow/bass-management.html) high-passes a programme channel and sends its low-passed contribution to the bass mix. The [output crossovers](https://docs.minidsp.com/product-manuals/flex-ht/dsp-reference/crossover.html) act on physical outputs. A change to a sub output can also affect other material routed there. The stereo experiment tests redirected L and R bass.

Select only the stage that will change. Each main must use the declared high-pass, and every sub path must contain the declared low-pass. Retain all other processing. For asymmetric filters, bypassed legs, custom coefficients, Bessel filters or mixed parallel paths, leave **Unconfirmed** selected. If the existing main corner is below 80 Hz, establish the desired protection on the processor first, then measure that configuration.

The slope selector supports Linkwitz-Riley 12, 24 and 48 dB/octave and Butterworth 6 through 48 in steps of 6. It describes the measured filter. Changing slope on the processor calls for fresh measurements.

## What may change?

| Control | Effect |
| --- | --- |
| Mains · Locked | The main path remains exactly as measured. No added delay, polarity change, level change, EQ or high-pass change. |
| Mains · XO only | The high-pass corner may rise. The measured slope and family stay fixed. From **Fit through** upwards the model permits at most 0.25 dB and 5 degrees of electrical change on the main. Choose Locked for zero change. |
| Fit through | Last frequency in the objective and highest permitted new filter centre. The plot still shows the response through 160 Hz. Sub filters have skirts, so the total sound above this frequency can change. |
| Search | The default interval is ±20 Hz about each measured corner, in 1 Hz steps. The high-pass cannot fall. Low-pass changes stay within 0.5 to 1.5 times the main corner. An upward shift may increase the electrical low-pass response by at most 3 dB at any frequency. |
| Response | Minimize the sum of squared dB errors with equal weight per input and approximately equal weight per octave. |
| Crossover | Double the weight of the octave centred on the measured main corner, or the 80 Hz floor if unconfirmed. The displayed RMS stays comparable with Response. |
| Settling | After the response fit, try small sub delay changes to reduce the worst late/early energy ratio. Each input must stay within 0.15 dB RMS of its own response fit or improve. |
| Summation | Start with Response. Reduce the worst input’s [mean cancellation](ROOM.md#reading-pressure-loss) while retaining the main settings and shared EQ of that fit. |
| Bass rise | Target level at 20 Hz relative to 160 Hz. The default +3 dB gives 1 dB per octave. |

The default search can add up to 12 ms of delay per sub. To permit reductions and constrain the final setting, supply one existing delay in milliseconds per sub, in capture order. For example, `(room:crossover :delays '(2 0 3 1))` allows S1 to move up to 2 ms earlier, while S2 can only move later. The same settings apply to all programme inputs. Check the actual [output delay range](https://docs.minidsp.com/product-manuals/flex-ht/signal-flow/output-channels.html) and headroom before applying changes. A shared cut affects every sub. Keep existing protective filters and EQ in place.

### Summation limits

Choose **Summation** in Priority or pass `:focus :summation` to `room:crossover`. ROOM tests permitted sub low-pass corners and a trim change of up to 1 dB per sub, then delay adjustments in 0.2 and 0.04 ms steps. For a pair it tests all combinations on each local grid. For larger arrays it tries moving all subs together, then adjusting one at a time.

Every FIT input must retain or improve its predicted RMS error, late/early energy ratio and average cancellation. Its deepest dip and highest peak may each worsen by at most 0.15 dB. These limits are relative to the Response fit and apply to the modelled band. The search keeps the original response solution if no candidate qualifies. Check fresh recordings independently.

With two subs, ROOM then tests an all-pass section on either output, followed by a separate peaking cut on either output. An all-pass section rotates phase without changing the level of that sub. Its effect on the combined level depends on the other speakers. Each all-pass trial also searches delay and polarity. The order of the sub outputs does not decide which trial goes first. ROOM keeps the better qualifying change before testing the other output again.

A section must recover at least 0.05 dB of mean cancellation on the worst FIT input. Each input must also hold or improve its RMS error, late/early ratio and mean cancellation relative to the preceding settings. For a known high-pass, this includes a separate RMS check within half an octave either side of the main corner, clipped to the fit band. The peak and dip limits stay relative to Response throughout. These checks cover the sampled frequencies at the measured positions.

## Calculation

At the crossover, a small time offset changes the angle between main and sub pressures. At 80 Hz, 1 ms means 28.8 degrees. [Linkwitz's analysis of offset](https://www.linkwitzlab.com/frontiers_5.htm) and [Bharitkar's crossover study](https://aes.org/publications/elibrary/elibrary-page/?id=12929) explain why a pair of individually smooth magnitude curves can sum poorly.

[ROOM](src/T80.Lisp/room-design.lisp) starts from measured complex pressures. To replace a known stage, it multiplies the affected pressure by the new electrical response divided by the old one at each frequency. This retains the recorded acoustic phase and avoids applying the crossover twice. The 48 kHz prototype uses prewarped Butterworth sections. Linkwitz-Riley uses two identical half-order sections. See [active crossover filters](https://www.linkwitzlab.com/filters.htm). With a fixed prototype shifted upwards, the magnitude and phase differences above the new high-pass corner are largest at the lower end of that interval. ROOM checks the limit there, unwrapping phase as it moves the corner.

The [search](ROOM.md#search) compares independent and joint sub alignment, fits shared cuts and revisits timing after EQ. It solves the fixed-corner case before considering a retuned alternative. Only FIT rows contribute. An improvement in total error can still cost one input, so inspect both.

**Settling** uses the positive-frequency bins from 20 Hz to the fit limit, with 10 Hz cosine tapers. A 1024-point inverse transform gives a periodic, one-second envelope. The measured peak fixes time zero for both curves. The reported value is 10 log10 of energy from 80 to 300 ms divided by energy from −30 to 80 ms. A more negative value means less late energy relative to early energy. Compare at the same bandwidth. This is a relative bass measurement, distinct from an RT60 estimate. Inspect the [impulse response](https://www.roomeqwizard.com/help/help_en-GB/html/graph_impulse.html) and remeasure before drawing conclusions about the room.

## Reproduce

For a confirmed LR24 bass-management pair at 80 Hz, enter at `CL>`

```lisp
(defparameter *design*
  (room:crossover :stage :bass :high '(:lr24 80) :low '(:lr24 80)
                  :mains :lock :ceiling 120 :focus :decay))
(defparameter *lab*
  (room:prepare (room:read-sites "living-room") :upper 120))
(defparameter *trial* (room:fit *lab* :design *design*))
(room:settings *trial*)
(room:display *lab* :initial *trial*)
```

The [independent reference](tests/room-reference.py) creates ten synthetic impulse files at one listening position. It calls the installed Lisp worker, then filters the original unfiltered paths in SciPy and compares complex pressures, RMS and settling. Run from the repository root with NumPy and SciPy installed.

```powershell
python tests/room-reference.py
```

| Synthetic run | Main HP | Sub LP | L RMS | R RMS | L late/early | R late/early |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Measured baseline | 80 Hz | 80 Hz | 4.283 dB | 4.379 dB | −26.63 dB | −26.53 dB |
| Fixed corners | 80 Hz | 80 Hz | 2.355 dB | 2.363 dB | −32.15 dB | −32.77 dB |
| Response | 80 Hz | 87 Hz | 2.309 dB | 2.346 dB | −32.11 dB | −32.83 dB |
| Settling | 80 Hz | 87 Hz | 2.371 dB | 2.467 dB | −33.03 dB | −33.60 dB |
| Summation | 80 Hz | 87 Hz | 2.308 dB | 2.333 dB | −32.14 dB | −32.86 dB |

The fixture uses the default 160 Hz upper limit. The adjustable fits cut 41 Hz by 4 dB at Q 9. Settling reduces the added delays from 9.36 and 4.06 ms to 8.36 and 3.06 ms. The resulting difference in the tail is small. A real comparison needs repeat measurements precise enough to resolve it. These values belong to the fixture alone.

The [displaced microphone check](tests/room-robustness.py) fits a single position in three synthetic rooms. It applies the settings at two further positions 18 cm to either side and 10 cm forward or back. Only the centre measurements reach the optimizer. Run `python tests/room-robustness.py` from the repository root with NumPy installed.
