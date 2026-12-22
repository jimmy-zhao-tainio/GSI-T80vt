# Importing room measurements from REW

For direct measurement in T80, use [ROOM setup](SETUP.md).

Measure one input at one seat per set. Check the predicted sum against the measured sum before tuning.

## Set up once

- [ ] Mark the listening position at ear height. For an optional spatial check, exclude another position from both calibrations. Mount the UMIK-1 upright and load its [90-degree calibration file](https://www.minidsp.com/applications/acoustic-measurements/umik-1-setup-with-rew/).
- [ ] Back up the [Flex HT presets](https://docs.minidsp.com/product-manuals/flex-ht/device-console.html) and Dirac project. Log input, volume, mute and Dirac state separately. Work on a copy with Dirac off. Preserve crossovers, bass routing, protective filters, limiters, EQ, polarity, trims and delays.
- [ ] **A [20–160 Hz REW sweep](https://www.roomeqwizard.com/help/help_en-GB/html/makingmeasurements.html) can drive 10–320 Hz.** Check driver and enclosure limits first. Narrow the band if necessary. Start with volume down and run **Check Levels** conservatively with all paths active. Stop on clipping, limiting or excessive excursion.

## Capture each set

1. Set REW to 48 kHz, one sweep per measurement. In [Analysis preferences](https://www.roomeqwizard.com/help/help_en-GB/html/analysis.html), clear **Decimate IR** and enable **Adjust clock with acoustic ref**. The second timing signal measures USB mic clock drift relative to playback.
2. Drive the **left** input throughout. Use a separate [acoustic timing reference](https://www.roomeqwizard.com/help/help_en-GB/html/makingmeasurements.html) with a tweeter. Use the opposite main if it receives only the timing signal. Keep the reference active with fixed delay, trim and offset even during sub measurements.
3. Change only the [output mutes](https://docs.minidsp.com/product-manuals/flex-ht/signal-flow/output-channels.html). Hold mic position, gain, volume and sweep level constant. Avoid switching to the LFE input.

| WAV file | Outputs reproducing the sweep |
| --- | --- |
| `main.wav` | Left main |
| `sub1.wav` through `subN.wav` | Each sub alone, in the same order for every set |
| `sum.wav` | Left main and all subs together |

Measure the sum twice. Keep both in the REW session. Export the second take as `repeat.wav` alongside `sum.wav` for a repeatability reading in [ROOM](ROOM.md). Repeat with the **right** input and right main before moving the mic. Give each set a directory, e.g. `fit-centre-L`, `fit-centre-R`, `check-side-L`, `check-side-R`.

## Preserve timing and level

- [ ] Skip peak alignment, delay removal and individual gain adjustments. REW excludes [mic calibration](https://www.roomeqwizard.com/help/help_en-GB/html/graph_impulse.html) from ordinary impulses. Use **Merge cal data to IR** on copies of all measurements for calibrated exports.
- [ ] Under [File → Export → Impulse response as WAV](https://roomeqwizard.com/help/help_en-GB/html/file.html), choose measured IR, mono, 32-bit float, 48 kHz. Disable peak normalization and IR windowing. Set **t=0 at sample 4800** throughout. Export equal lengths, e.g. 48,000 samples (100 ms before zero, 900 ms after). Check that the entire response fits.
- [ ] In [REW trace arithmetic](https://www.roomeqwizard.com/help/help_en-GB/html/graph_allspl.html), add the timed responses using `A + B` twice. Compare magnitude and phase against the measured sum over 20–160 Hz, above the noise floor. If errors exceed repeat variation, check routing, timing, clipping and levels before fitting.

## Compare the two corrections

Freeze both presets. Measure each input's sum with Dirac and the T80 candidate in turn at every marked position, including any reserved seat. Verify the Dirac switch each time. Match target, crossover, reference and playback level. A change to the reference speaker's delay shifts the timing of the entire set. Compare [fresh measurements](AUDITION.md) and preserve the original files. Restore the original settings.
