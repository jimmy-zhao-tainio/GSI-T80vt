# LISTEN waterfall

The recorded sweep determines which frequencies are available. The inverse determines how much of that information enters the recovered impulse. The plot begins at 20 Hz. These three limits can differ.

## Standard measurement

- **Excitation** — A six-second sweep from 20 Hz by default. The operator can select 10 Hz before playback. The upper limit is the lesser of 20 kHz and 45% of the sample rate. Peak drive stays at −36 dBFS per active channel.
- **Inverse** — Recover signed pressure with `Y conj(X) / (|X|² + λ)`, with X the emitted signal and Y the recording. Set λ to one millionth of the peak excitation power in the analysis spectrum. This limits inverse gain where the excitation fades. Apply a raised cosine from 10 to 18 Hz and another over the top 4% of the sweep range. A finite 20 Hz chirp contains some usable pressure below 20 Hz. The separately acquired 10 Hz sweep excites that region much more strongly.
- **Display** — The first band starts at 20 Hz. The trailing spectra retain the [reference windows](listen-sweep-reference.md), including the fixed right edge. Each band follows the change from its first row and starts at the measured response level. The uppermost bands also include the effect of the upper taper.

The same inverse supplies relative decay. The response curves, grading, arrival check and bass-tail filter retain their own calculations. [INFERENCE](listen-inference.md) fits the signed recording independently.

## Low margin

Compare recorded power in 10–20 Hz against the background estimated from the first 450 ms. Weight both by the squared magnitude of the inverse including its taper. Apply the same Hann energy correction and 10 dB threshold as the ordinary response check. Where the microphone calibration starts above 10 Hz, hold its first correction down to the guard edge.

If that check fails, exclude the guard, taper up at 20–25 Hz and show decay from 50 Hz. The response still uses its ordinary per-band checks. The 50 Hz reporting limit is a conservative LISTEN setting. On the 48 kHz direct impulse, the residual at 100 ms above 50 Hz is below the plot floor of −48 dB with this fallback. A quiet lead-in cannot predict disturbances during the sweep.

## Controls

In the MIST recordings below the source starts at 20 Hz. The first two cases use a 48 kHz clock. The single echo uses 50 kHz so the 17.54 ms delay is exactly 877 samples. Each entry gives the change in the first band at 200 ms, in dB relative to its own initial level.

| Pressure | [Reference v1](listen-sweep-reference.md) | Standard | Windowed FIELD |
| --- | ---: | ---: | ---: |
| Direct arrival | −21.04 | −51.41 | Silent |
| Direct plus 20 Hz mode, 100 ms time constant | −31.69 | −16.72 | −16.82 |
| Direct plus one echo at 0.6 amplitude | −18.79 | −47.14 | Silent |

The direct and echo cases retain some instrument ringing. The two silent entries mean zero pressure anywhere in the analysis window. The standard waterfall still displays the recovered signal, including any residual. No level is subtracted from the plot.

In a separate numerical comparison using the same regularization and upper taper, changing only the lower raised cosine from 14.14–20 Hz to 10–18 Hz reduced the 200 ms complex error on the mode from 16.8% to 2.3%. At 60 ms the wider transition still left **15.6% complex error and 49.4% waveform error**. This compares against the unfiltered analytical pressure under the same window. It tests the choice of transition on this fixture, without ranking libraries.

Run the [waterfall controls](../tests/T80.Tests/ListenWaterfallTests.cs) and the [signed reference fixture](../tests/T80.Tests/ListenSweepGateTests.cs) with `dotnet test tests/T80.Tests --filter "FullyQualifiedName~ListenWaterfall|FullyQualifiedName~ListenSweepGate"`. The original inverse is selected by `ListenSweep.Inversion.ReferenceV1`. Its complete historical implementation is tagged `listen-sweep-reference-v1`.

## Method references

[pyfar spectral inversion](https://pyfar.readthedocs.io/en/stable/_modules/pyfar/dsp/dsp.html#regularized_spectrum_inversion) and [dsptoolbox spectral deconvolution](https://dsptoolbox.readthedocs.io/en/latest/modules/dsptoolbox.transfer_functions.html#dsptoolbox.transfer_functions.spectral_deconvolve) put regularization transitions outside a supplied two-frequency passband. The half-octave endpoints define a change in the penalty. The effective pressure response also depends on excitation power. LISTEN uses an explicit taper and a relative penalty. Neither library is required at runtime.

[REW measurement range](https://www.roomeqwizard.com/help/help_en-GB/html/makingmeasurements.html) extends excitation below the displayed range. [REW waterfall and CSD](https://www.roomeqwizard.com/help/help_en-GB/html/graph_waterfall.html) distinguish sliding and fixed-end windows. LISTEN uses the latter, so later rows have less frequency resolution. [dsptoolbox waterfall](https://dsptoolbox.readthedocs.io/en/latest/modules/dsptoolbox.transforms.html#dsptoolbox.transforms.plot_waterfall) uses a short-time Fourier transform. [Reverberation time estimation](https://dsptoolbox.readthedocs.io/en/latest/modules/dsptoolbox.room_acoustics.html#dsptoolbox.room_acoustics.reverb_time) integrates energy and fits decay separately. Reading a ridge gives a spectral level at a window position, without estimating RT60.
