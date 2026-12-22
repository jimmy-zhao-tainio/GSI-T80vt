# Paired room measurements

At a T80 PowerShell prompt in the output directory, run the [three-seat example](samples/compare-room.lisp).

```powershell
lisp .\samples\compare-room.lisp
```

The example is silent and synthetic. A combines two sources. B adds 4 ms delay to the second source and cuts the combined response at 42 Hz. The 42 Hz tail falls at the left seat. The lower plot shows a new disparity between seats near 58 Hz. Move to that frequency and step through the seats.

| Control | Operation |
| --- | --- |
| Left, Right, wheel | Move the frequency cursor by 1 Hz |
| Click a trace | Read the nearest 1 Hz band |
| Up, Down | Select the previous or next microphone position |
| M | Switch B between matched and recorded levels |
| Q, Esc | Return to the prompt |

## Remeasure both settings

At one listening position, leave the microphone in place and record fresh sums on each input. A second position held out of the fit checks how far the result extends. At each position, measure the same complete signal path with A and B applied in turn. Keep the microphone fixed within a pair. Keep sweep level, routing, gain, calibration, impulse window, timing reference and file export settings fixed. Preserve the relative levels of the files. A separate peak normalization on each export discards part of the evidence. Repeat A at the end to estimate measurement variation.

Supply [mono impulse WAVs](LISP.md#pulse) in pairs, A first. From the output directory the headless driver accepts 48 kHz files and an optional sequence of controls before the argument separator.

```powershell
.\lisp\t80-lisp.exe --run .\samples\compare-room.lisp DOWN M -- .\A1.wav .\B1.wav .\A2.wav .\B2.wav
```

At `CL>`, use filenames or sample vectors. Use the same target and level as the design run. For example, with a reference of −18 dB at 160 Hz, rising 1 dB per octave towards 20 Hz, use

```lisp
(defparameter *ab*
  (audition:compare '(("Centre" "A1.wav" "B1.wav")
                      ("Left"   "A2.wav" "B2.wav"))
                    :rate 48000 :target (room:target 3) :reference -18
                    :low 20 :high 160 :probe 42 :tail-ms 200))
(audition:display *ab*)
```

Replace −18 with the chosen ROOM reference on the same measurement scale. A reference of 0 sets the target directly in dB relative to unit impulse gain. The sample uses the default flat target with its overall power set to A's across the band. Supply any function of integer Hz returning dB to `:target`, or a constant. Without `:reference`, the target's shape is retained and the entire curve is shifted to match A's total band power once.

`compare-room` accepts the same arguments and opens the instrument directly. For automation, read the property list returned by `audition:compare` before displaying anything.

```lisp
(loop for site in (getf *ab* :sites)
      collect (list (getf site :site) (getf site :rms-a)
                    (getf site :rms-b) (getf site :rms-matched)))
```

## Readings

A is dim and B is bright. The upper curves give signed error from one common target. Positive values are above target. Moving the cursor changes the local readings. Switching seats or pressing **M** keeps the target fixed.

| Field | Interpretation |
| --- | --- |
| `MATCH`, `:offset` | Trim applied to every B trace in dB. The trim is 10 log10 of the ratio of summed A power to summed B power across all sites and bands. |
| `RAW` | B trim is zero. A always retains its recorded level. |
| `TARGET`, `:target` | Shared response in dB at the cursor. The report stores a vector from `:low` through `:high` inclusive. |
| `ERROR`, `:a`, `:b`, `:matched` | Per-seat error vectors for A, raw B and matched B, respectively. |
| `RMS`, `:rms-a`, `:rms-b`, `:rms-matched` | Root mean square of each error vector, in dB. Each 1 Hz band has equal weight here. ROOM gives each octave equal weight in its search. |
| `SPREAD`, `:spread-a`, `:spread-b` | Highest minus lowest level across seats in each band. A common trim leaves this unchanged. With a single seat the lower plot shows B minus A instead. |
| `TAIL`, `:tail-a`, `:tail-b` | [PULSE](LISP.md#pulse) ratio in dB of energy after a four-cycle burst to energy during it. The probe stays at `:probe` Hz as the cursor moves. A constant gain cancels in this ratio. NIL or `--` means no drive energy. |

Each row takes a distinct name and two impulses. Optional fourth and fifth fields give zero-based timing origins for A and B. For example, `("Left" "A.wav" "B.wav" 480 480)` fixes both gates to sample 480. Otherwise each gate starts at its impulse's first absolute peak. The report records both indices as `:origin-a` and `:origin-b`. Use a shared timing origin to retain a latency difference. Capture enough of the response to cover the burst and tail. The input check requires at least the tail duration after the origin. PULSE treats any unrecorded remainder as zero.

The [Lisp implementation](src/T80.Lisp/audition.lisp) accepts 1–32 positions at one rate from 8 to 192 kHz. The band and probe must lie within 15–160 Hz. The tail interval is 25–500 ms. Each impulse is zero-padded to the next power of two covering the record and at least one second. All traces must land on the same FFT grid. Each integer frequency represents mean squared transfer magnitude over bins from half a hertz below to half a hertz above, excluding the upper edge. Per-band readings have a −160 dB floor. A match across the measured bass band does not establish equal perceived loudness.
