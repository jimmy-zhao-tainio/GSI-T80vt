# ROOM · Flex HT

```powershell
room -Flex .\stereo
```

Open a new project in standalone T80. Running the command again resumes the survey or opens the saved results. The default folder is `room-flex`. Opening a project is silent.

Use one listening position, stereo USB at 48 kHz and a calibrated microphone at 48 kHz. Each input must feed one main and its own sub through the output mixer. ROOM reads single-preset Device Console exports with definition 2.0 and DSP 115. It checks direct stereo routing, unlinked outputs, bypassed output compressors and BW24 or LR24 output crossovers with the main high-pass at 80–160 Hz. For other layouts use [ROOM setup](SETUP.md).

## Survey

1. **System.** Pause other playback and lower the master. With all four outputs enabled, export the original preset and open the XML in ROOM. Reserve a different preset for the experiment. Check the output numbers, select the two Windows devices and choose the upright microphone's calibration file with **C**. Use **Check left** to identify the first main. If it sounds on the right, **Swap L/R** exchanges the two complete paths in the survey.
2. **Original.** Put the microphone upright at ear height. **Test level** runs a short sweep. Return to **Sound** to adjust the level before recording. **Play sweeps** measures left, right and both together, with half the signal on each input for the combined take. Keep the same mic position and volume from here on.
3. **Measure.** Mute the master, select the spare preset and import `bypass.xml`. This disables all ten PEQ slots on each sub. Check that the system can operate without those filters. Export the spare preset under a new name and open that export in ROOM. Mute just the two sub outputs indicated on screen, then unmute the master to measure both mains. Restore the subs for the three pair measurements.
4. **Correct.** Select the bass rise and maximum boost. Rise is the target at 20 Hz above the reference at 160 Hz, linear per octave. Zero boost permits cuts and phase rotation. **Optimize** calculates both banks together. Inspect the proposal, then **Save preset** writes `correction.xml`. The two sub PEQ banks are the only fields ROOM edits.
5. **Transfer.** Mute the master, import the correction into the spare preset, then export it to another file. ROOM compares that export with the saved plan, including the DSP coefficient words. Check the live input, volume and mutes in Device Console. ROOM has no live connection to the processor.
6. **Verify.** With all four outputs enabled and the master back at measurement level, run the final check and three sweeps. ROOM measures both sides together first, then each separately.

Each group starts with a short level check. A second action starts the full sweeps. ROOM checks timing, microphone overload, signal quality and clock drift. If a take fails, the next check starts at the missing take. If the combined recording disagrees with the separate measurements, **Set aside** keeps the rejected files and prepares a fresh group. Use a new folder for a different preset, calibration or listening position.

## Readings

| Key | Display |
| --- | --- |
| R | Response relative to the target. The vector diagram shows addition at the cursor. |
| S | Main and pair at the microphone, with the sub contribution recovered by complex subtraction. |
| F | Both EQ curves and the selected sub's filters. APF denotes an all-pass section. |
| D | Energy envelope and spectrum of the late sound. |
| P | Compare with the original preset or with sub EQ bypassed. |
| A | Remove or restore the modeled all-pass sections. The measured result belongs to the saved plan. |
| Up, Down | Left, right or both. Paths and Filters select one side at a time. |
| Left, Right, wheel | Move the frequency cursor in 1 Hz steps. |
| T | Check left in System, repeat a level check during the survey, select rise or boost in Correct. |
| +, − | Change the selected correction setting, then optimize again. |
| Space | Perform the highlighted action. |
| Q, Esc | Leave the instrument. |

Every take uses the same left timing speaker. The complex average of left and right must agree with the independent half-drive measurement to within −18 dB residual relative to the latter. The fitter considers each side and their sum, including a ±0.25 ms timing perturbation. It tries PEQ alone and two starting arrangements of all-pass filters. The gain limit applies to the combined filter response on each sub, checked after rounding. It does not measure amplifier or driver headroom.

**Saved plan vs mic** is RMS prediction error in dB over 141 frequencies, equally spaced from 20 to 160 Hz. **Response** reports RMS error against the target over the same frequencies.

**Decay** uses the peak of the bypassed response as time zero for every trace on that channel. The upper reading compares energy from 80 to 300 ms with energy from −30 to 80 ms. The lower graph shows the frequency content of that late window relative to each trace's early energy. The analysis uses a 20–160 Hz band with 10 Hz cosine tapers. It describes the loudspeakers and room together at the microphone. A lower late ratio can result from exciting a room mode less strongly. It does not establish a change in the room's reverberation time.
