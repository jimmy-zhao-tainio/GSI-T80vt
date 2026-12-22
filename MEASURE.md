# Offline sweep bench

For the UMIK-1 and Flex HT, use [ROOM setup](SETUP.md) or [import REW measurements](CAPTURE.md). The [Lisp bench](samples/measure.lisp) works with synchronous files for a known signal path. It neither plays audio nor opens a microphone. Its full-band stimulus extends down to 8 Hz. Keep it offline for simulation and digital loopback. A file's digital level says nothing about cone excursion or listening level.

## Timing pilot

The timing pilot contains two 200 ms chirps at approximately −36 dBFS peak. One rises from 450 Hz to 2150 Hz and the other falls. This checks a full-range path, separate from the bass sweeps. It cannot certify subwoofer timing or sound pressure.

```powershell
.\out\lisp\t80-lisp.exe --run samples\measure.lisp -- pilot markers.wav
.\out\lisp\t80-lisp.exe --run samples\measure.lisp -- timing recorded-markers.wav
```

The second command takes a mono 48 kHz recording containing both complete markers. It independently locates each by matched filtering and reports the interval in samples. Expect 19,200 samples (400 ms). `:correlation` gives the absolute normalized match at each arrival. `:crest-db` compares the peak correlation to its RMS over all complete placements. The report flags an interval error over 24 samples (0.5 ms), either match below 0.15 or a peak at or above 0.99 full scale. These are inspection thresholds. In Lisp, set `:tolerance` in samples and `:min-match` to change the first two. Treat weak matches or inconsistent intervals as a reason to check noise, processing and clocks. Do not use the reported interval to shift individual IR files.

In [LISTEN](LISP.md#listen), select both chirps. Press **F6**, then **F5** to copy the selection into Lisp. Return with **Q**, enter `lisp` in the output directory and evaluate `(load "samples/measure.lisp")`. Run `(measure:timing (ear:samples) (ear:rate))` to check the interval without playing the passage.

## One transfer function

From the repository root, generate a mono 48 kHz float32 reference.

```powershell
.\out\lisp\t80-lisp.exe --run samples\measure.lisp -- sweep drive.wav
```

Pass the file through the system under test. Save the response as a mono 48 kHz WAV with at least one second of decay following the four-second sweep. In this example the beginning of the reference corresponds to sample 1337 in the recording. Count from zero. Use the timing reference, leaving propagation delay in the response.

```powershell
.\out\lisp\t80-lisp.exe --run samples\measure.lisp -- extract drive.wav capture.wav 1337 ir.wav
```

Both commands require fresh output filenames. Extraction checks the reference against the generated samples. It rejects a silent recording or a peak at or above 0.99 in the analysis interval. This check cannot detect upstream clipping or compression.

**Sample 12000 is time zero in every extracted impulse.** Output contains 250 ms of pre-roll and one second after zero, 60,000 samples in total. The pre-roll retains the negative-time skirt of the analysis filter. This differs from the example REW exports at sample 4800 in [Room measurements](CAPTURE.md). Keep one convention across main, subs, sum and comparison files. Preserve their shared gain, reference and sample clock. In PULSE, use `(pulse :file "ir.wav" :origin 12000)`.

## Processing

`(measure:excitation)` produces a 4 s logarithmic sweep from 8 Hz to 21.6 kHz at −30 dBFS peak with 50 ms and 10 ms fades. `(measure:extract drive recording 48000 start)` estimates the linear response by dividing the cross spectrum by reference power plus a floor of 10⁻⁹ times its maximum. The passband is 15 Hz to 20 kHz with cosine skirts. Extraction preserves polarity and gain. It applies no calibration, drift correction or peak alignment.

## Timing check

Run the [offline regression](tests/measure.lisp) from the repository root.

```powershell
.\out\lisp\t80-lisp.exe --run tests\measure.lisp
```

Expected output is `(12178 12681)`. Two inverted arrivals retain their 503-sample separation. Each carries an echo 1260 samples later at one quarter of the direct amplitude and opposite polarity.
