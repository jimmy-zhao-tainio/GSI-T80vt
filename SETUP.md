# ROOM setup

In a new standalone T80 window enter

```powershell
room -Setup .\living-room
```

The directory is optional. T80 uses `living-room` under the current directory by default. Opening setup is silent. **Continue** saves the current page and moves forward. **Back** revisits it. Click a heading or press **1**, **2** or **3** to switch pages directly. **S** saves without moving forward. A plus marks an unsaved change.

## 1  System

Choose the number of speakers, subwoofers and microphone positions. The diagram shows which sources feed the measurement. Placement is symbolic. Timing comes from the recording.

Click a speaker or a microphone to find its row. Click **IN** or **OUT** to change the channel. Click **Fit** or **Test** to include a position in the fit or reserve it for verification. The keyboard controls are equivalent.

| Control | Operation |
| --- | --- |
| Up, Down, wheel | Select a row |
| Page Up, Page Down | Move through long lists of outputs and microphone positions |
| Left, Right | Change its setting, output or position role |
| I | Cycle a selected main's playback input |
| N | Replace a name. Type letters and digits, then Down to accept or Delete to cancel |
| Space | Continue from System or Signal |

Assigning an occupied channel swaps the two assignments. Check all channels again after changing the layout. **IN** is the one-based channel in the Windows playback stream. **OUT** is a physical processor output with its own mute control. Compare the numbers with the actual routing in the [Flex HT output panel](https://docs.minidsp.com/product-manuals/flex-ht/signal-flow/output-channels.html). T80 cannot read back the processor's settings.

The processor has eight independently assignable outputs. Each main loudspeaker uses one. The remaining outputs can each drive a subwoofer.

| Programme speakers | Subwoofers |
| --- | --- |
| Stereo | 0–6 |
| Left, centre, right | 0–5 |
| Five channels | 0–3 |

A new plan starts with two pi60s, two independently driven LaVoce 18s and **one listening position**. Set the subwoofer count to match the available bass channels. Adding a loudspeaker keeps the assignments of the active speakers. Check the output assigned to each new one.

For each input, ROOM measures its main, each subwoofer separately, then the combined response twice. Four subs and two mains require fourteen takes per position. ROOM fits one set of subwoofer settings across the inputs. Keep the microphone fixed throughout each position. Up to nine positions are available. Mark a position **Test** to reserve it for verification.

With no subs, or with **Combined only** selected, ROOM records the sum and repeat for each input. Compare two such recordings with [A/B](AUDITION.md).

### Crossover

Click **Crossover** or press **X**. The first graph previews an 80 Hz Linkwitz-Riley high-pass on the mains and low-pass on the subs, both at 24 dB/octave. The graph describes filters in the processor. T80 sends the sweep through the existing signal path. **Before playback, verify that the high-pass is active on both mains at 80 Hz or above.** A high-pass rolls off below its corner. It still passes some energy there.

Leave **Stage** at **Unconfirmed** to keep the current filters. Once you have checked the preset, choose the [stage and measured filters](CROSSOVER.md) with the arrows. Keep **Mains** on **Locked** for sub-only adjustments. Click **Use settings** and **Continue** to save. The first accepted take fixes the capture plan. Open Crossover in Results to compare proposals without editing that record.

## 2  Signal

Click the playback and microphone rows to select devices. T80 suggests a single matching Flex HT and UMIK when available. Check both choices. Click **Calibration** or press **C** to choose a file. T80 checks it and stores a copy in the project. For a UMIK-1 pointing straight up use its individual [90 degree calibration](https://www.minidsp.com/applications/acoustic-measurements/umik-1-setup-with-rew/). Open **2** again to refresh available devices and files. Left and Right cycle the selected row.

* Choose a playback endpoint, microphone and microphone channel. Both endpoints must have a 48 kHz float mix. T80 uses the Windows shared-mode channel order. Check that the selected playback channels reach the intended programme inputs. Disable processing that changes gain, timing or routing during a measurement.
* Select the calibration file. The [calibration reader](samples/room-cal.lisp) subtracts the microphone's recorded gain in dB, following the [frequency response convention](https://www.roomeqwizard.com/help/help_en-GB/html/calfiles.html). The file must cover 20–160 Hz. T80 interpolates gain over log frequency and uses a centred, symmetric filter. Readings are relative. Sensitivity and phase columns are unused.
* Select the stimulus level. The default is −42 dBFS peak. This is a digital amplitude, not a sound pressure reading. Check volume, amplifier gain, driver limits and protection before playing anything. Keep the existing crossovers, high-pass filters, limiters and protective EQ. Start with low system volume. Stop on excessive movement, distortion or clipping.
* Select individual paths plus sum and repeat for design. Select sum and repeat for a fresh comparison of two presets. Use a separate directory for each configuration. Save with **S**.

## 3  Measure

**Rehearse** or **D** runs the selected take in memory. Fixed synthetic gains and delays feed the same recovery code used for a recording. The simulation omits the microphone correction. The SIM curve is a signal path check. It cannot predict bass response in the room. **D** again returns to the list.

During a take the LISTEN display follows the selected microphone channel before calibration. **MIC** marks a recording and **SIM** a silent rehearsal. The two timing chirps bracket the rising sweep in the spectrogram. The waveform below shares its time axis. Its scale follows the largest sample so far, with a minimum full height of -48 dBFS. **PEAK** reads the actual sample peak in dBFS. The response graph returns automatically after recovery.

Select a take with the arrows, wheel or a square in the progress strip. Check the programme input, reference input and microphone position. The reference is R for measurements of L and L for all others. It must reproduce the timing chirps independently. Keep the programme input and reference fixed across each set. Confirm that bass management sends the programme to every selected subwoofer and that the reference speaker does not reproduce the bass sweep.

| Reading | Processor operation |
| --- | --- |
| Enable outputs | Enable the listed sweep outputs |
| Reference output | Keep this full-range output enabled for the reference |
| Mute outputs | Mute these other modeled outputs |

Set the mutes manually. Silence any unmodeled paths. Hold position, level and routing fixed throughout the series. Back up the processor preset before changing it.

1. Click **Arm** or press **A** to check the saved plan, devices, channels and microphone file. This arms one take for ten seconds.
2. **Play sweep** or **Space** plays the sweep and records the selected microphone. Use **Ctrl+G** to interrupt. Leave volume controls alone during the take.
3. Inspect the response, peak, signal-to-noise estimate, clock difference and reference match. **Keep** or **K** saves the impulse and selects the next open slot. **Discard** or **Delete** leaves this slot open. A failed take also leaves it open.
4. Repeat for each position and input. Reopen the same directory to resume. The first accepted take fixes the plan and calibration in `session.txt`. The project stores readings in `takes.log` and the corrected impulse in a WAV file. Raw microphone recordings stay in memory. Existing takes are never overwritten.

The [Lisp measurement program](samples/room-signal.lisp) brackets a four-second 16–210 Hz sweep with two opposite-polarity 450–2150 Hz reference chirps. A stream lasts 6.8 seconds plus capture margins. The two arrivals establish a common reference and estimate microphone clock drift. The recovered impulse preserves propagation time relative to that reference and absolute digital gain. Each file has 60,000 mono float samples with zero at sample 12,000.

The signal checks reject weak references, a drift estimate beyond ±500 ppm, near-full-scale input, a sweep less than 15 dB above the pre-sweep noise estimate and responses with at most 60% of the recovered energy in the retained interval. Compare repeat takes even after these checks.

## Read the results

After completing **Individual + combined** with at least one subwoofer, click **Results** or press **R** to open ROOM. Backspace returns to the sequence. To reopen the results directly, enter

```powershell
room .\living-room
```

Inspect **RES** against **REP** on each input before fitting with **A**. A large residual relative to repeat variation calls for checking mutes, timing and noise. The [ROOM manual](ROOM.md) covers the fit and the [comparison manual](AUDITION.md) covers measurements of two independent presets. For captures made in other software see [REW import](CAPTURE.md).
