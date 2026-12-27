# LISTEN · INFERENCE

Press **I** on a completed sweep to estimate a direct arrival and up to two damped oscillations. Press **I** again to return to the same waterfall. **1**, **2** and **3** select the left, right and combined recordings when available. Fits run once per pass in the background.

For a silent trial, open a sweep recording from [MIST](../TERMINAL.md#stereo-mist) with `listen -SweepFile .\Virtual.wav`. LISTEN uses the first capsule. The WAV identifies the sweep start frequency. Earlier untagged files use 20 Hz. A recording made with a different excitation is unsuitable.

## Read the display

The upper plot shows transfer magnitude in dB. The second plot shows phase in degrees after removal of the fitted delay. Both use a logarithmic frequency axis. Point at either plot for the complex comparison at the nearest retained frequency.

- Grey traces show the observation. White traces show the prediction. They coincide on an exact fit.
- The dim curve shows the magnitude of the fitted oscillations after removal of the direct component. The fill shows the magnitude of the complex residual. Small errors can fall below the plot.
- When there is room, the lower trace shows the predicted signed decay after removing the direct impulse. Time is in milliseconds from the arrival. Its vertical scale is the sum of the fitted amplitudes. The two bounding curves sum the exponential envelopes.
- **ONSET** includes the recording lead, device latency and propagation. **DIRECT** is a signed gain. **RESIDUAL** gives the model error relative to recorded energy over the fitted frequencies.
- **ALPHA** is the decay constant in inverse seconds. **TAU** is its reciprocal. **RATE** is the amplitude slope in dB/s. **T60** extrapolates that individual exponential to a 60 dB drop. It describes one mode and does not establish a room reverberation time.
- **SUBSET SPREAD** gives the absolute differences in frequency and damping between two fits on disjoint frequency blocks. Both fits use the same recording. Their agreement measures sensitivity to the choice of frequencies. It supplies no statistical confidence interval.

**0 MODES** means the direct model accounts for the observation within the detection limits. **INCONCLUSIVE** withholds all modal parameters. In that case the plots and residual refer to the direct fit alone, when available. An unresolved pair is a warning about the fit. It does not establish that the room contains exactly two resonances.

## What the estimator knows

| Reading | Source |
| --- | --- |
| FIELD | The test generator retains the physical response and its parameters for scoring. |
| INSTRUMENT | The excitation samples, clock and optional microphone magnitude calibration. |
| MEASURED | The signed recording and the impulse recovered by the [reference method](listen-sweep-reference.md). |
| ANALYSIS | LISTEN applies the waterfall windows and display settings to the recovered impulse. |
| INFERENCE | The [estimator](../src/T80/Audio/ModeInference.cs) takes the signed recording and INSTRUMENT inputs directly. |

The estimator never reads the scene, the nominal flight time, the mode count or the recovered impulse. Both the display and [Common Lisp](../LISP.md#listen) use the same estimator. The [waterfall](listen-waterfall.md) and its regularized inverse run separately from the fit.

For sample clock `fs` and `t = n/fs`, the assumed impulse before delay is zero for negative time. For nonnegative samples it is

```text
h[n] = D delta[n] + sum (A/fs) exp(-alpha t) sin(2 pi f t + phase)
```

All components share one delay. Each oscillator uses the exact sampled geometric series for each of its two conjugate poles. For a pole `p = exp((-alpha + i 2 pi f)/fs)`, the series at frequency `v` is `1 / (1 - p exp(-i 2 pi v/fs))`. The fitted sine and cosine weights give amplitude and phase. The fit assumes that truncation of the recorded tail is negligible.

The excitation spectrum is X and the recorded pressure spectrum is Y. The predicted pressure is X times the delayed response H. The fit minimizes the sum of squared complex pressure errors. The equivalent transfer calculation keeps the drive power as a weight.

```text
|Y - X H|² = |X|² |Y/X - H|²
RESIDUAL = 10 log10(sum |Y - X H|² / sum |Y|²)
```

The solver estimates the coarse arrival from broadband correlation above 300 Hz, then refines the delay within 1.5 samples. The fit covers excited bins from 10 to 240 Hz within 40 dB of peak drive power in that band. At least 150 Hz of coverage is required. The search reports frequencies from 15 to 200 Hz and decay constants strictly between 1 and 100 per second. A 1 Hz search grid initializes the quadratures at three damping values. Damped least squares jointly refines all parameters off the grid.

## Acceptance

The following thresholds are empirical controls for the synthetic trials.

1. Reject silence, clipping, poor timing or estimated in-band noise power above one percent of recorded power. Estimate stationary noise from up to half a second before arrival. With less than 200 ms of usable lead, only the clean numerical tolerance applies.
2. Allow relative squared error up to three times the estimated noise fraction, with a minimum allowance of 1e-10. A direct fit within that minimum can stop immediately.
3. Search independently on alternating 1 Hz blocks. Each added mode must reduce prediction error on the other blocks by at least 20% in both directions. A direct fit inside the noise budget is accepted when adding a mode improves neither prediction by more than 1%.
4. Require the held-out errors and joint fit to meet the budget. Require local excitation in both subsets, frequency disagreement at most 0.2 Hz and damping disagreement at most 15% of the joint estimate.
5. For a single mode above the numerical error floor, split it locally and refit two poles. A reduction in held-out error above 1% in both directions vetoes the single-mode answer. Two resolved modes must be separated by at least the sum of their half-widths, `(alpha1 + alpha2)/(2 pi)` Hz.

Discrete reflections, clock drift, other filters and additional modes can leave substantial residuals. The model cannot identify whether a fitted pole belongs to a loudspeaker, a microphone, electronics or an acoustic space. Establishing that origin requires additional experiments.

## Replay

The [independent recurrence tests](../tests/T80.Tests/ModeInferenceTests.cs) construct the signed recording in time with a real second-order filter. The 20 Hz control recovers one mode at both sweep starts and both polarities. Its decay constant of 10 per second gives 100 ms, −86.86 dB/s and an extrapolated 690.78 ms. The [MIST control](../tests/T80.Tests/InferenceLispTests.cs) sends a wall-free recording through the WAV reader and the Lisp binding.

The [randomized trials](../tests/T80.Tests/ModeInferenceTrials.cs) use a separate complex recurrence. A normal test run checks one example per class and clock. To score all 448 synthetic recordings from the repository root in PowerShell, run

```powershell
$env:T80_INFERENCE_TRIALS = 'full'
try {
    dotnet test tests/T80.Tests -c Release --filter "FullyQualifiedName~Inference" --logger "console;verbosity=detailed"
} finally {
    Remove-Item Env:T80_INFERENCE_TRIALS
}
```

The 8 kHz set informed the split check. A single-pole fit had passed the overall noise budget on 11 of its 40 overlapping pairs. The 16 kHz set uses a separate seed. The trials score count and compare each accepted frequency and damping with the hidden values. Separate fixtures check phase, amplitude, delay and gain.

| Trial | 8 kHz | 16 kHz | Expected reading |
| --- | ---: | ---: | --- |
| Direct with noise | 40 | 24 | 0 modes |
| Direct and a discrete echo | 40 | 24 | Inconclusive |
| Single mode, clean | 40 | 24 | 1 mode |
| Single mode with noise | 40 | 24 | 1 mode |
| Two modes at least 20 Hz apart | 40 | 24 | 2 modes |
| Two modes 0.5–1.3 Hz apart | 40 | 24 | Inconclusive |
| Three separated modes | 40 | 24 | Inconclusive |
