# MIST / Stereo recording

[Original placement](../images/mist-empty-room-original.mp4) | [Asymmetric placement](../images/mist-empty-room.mp4) | [Coordinates and modes](../../TERMINAL.md#empty-room)

From the repository root with the .NET 9 SDK, calculate the first 125 ms of arrivals. This writes a new 192 kHz stereo float WAV. No audio devices are opened.

```powershell
dotnet run -c Release --project docs/mist-voice -- original impulse original-ir.wav 125
dotnet run -c Release --project docs/mist-voice -- asymmetric impulse asymmetric-ir.wav 125
```

| Placement | Left paths | Right paths | Left direct (ms) | Right direct (ms) |
| --- | ---: | ---: | ---: | ---: |
| Original | 4,820 | 4,818 | 6.316581 | 6.681475 |
| Asymmetric | 4,820 | 4,817 | 7.242190 | 7.546045 |

Replace `impulse` with a dry WAV to record a signal. Omit the final argument for the three-second impulse response used in the videos.

```powershell
dotnet run -c Release --project docs/mist-voice -- asymmetric .\voice.wav .\room.wav
```

The first channel drives one point source. The output follows the input sample rate (8 to 192 kHz) and includes the convolution tail. Output paths must be new. The WAV holds signed pressure and can exceed digital full scale. Check levels before auditioning.

## From path to sample

This example and the regression tests use an independent rectangular image lattice. T80 itself takes explicit polygons. The lattice is absent from both T80 and its Lisp worker. The reference shares MIST’s fractional-delay basis and WAV routines.

1. [Record](Program.cs) calls [ChamberReference.Images](ChamberReference.cs) for each capsule. Each image represents one path of length `r` metres.
2. Travel time is `r / 343` seconds. Uniform damping multiplies the spherical spreading factor `1/r` by `10^(-3 * time / 1.2)`. The time limit applies to each path independently of the duration of the voice.
3. `StudioField.Deposit` distributes the weight across four samples for a fractional delay. The cubic basis adds two samples of common latency. The printed direct times exclude that latency.
4. [StudioAudio.Convolve](../../src/T80/Acoustics/StudioAudio.cs) sums delayed copies of the input. `StudioAudio.Save` interleaves left and right pressure. The display is independent.

For the asymmetric recording the full kernels contain 66,490,525 and 66,490,567 paths. The published take uses a prepared 192 kHz source, a 9.5-second observation window, 48 kHz delivery and a common playback gain. The example accepts your own signal and writes the unscaled result.

## Interactive recording

In T80 run `mist -Scene Pulse` or `mist -Scene Geometry`. [StudioScene.Capture](../../src/T80/Acoustics/StudioScene.cs) compiles both receivers and renders the source signals. [StudioView](../../src/T80/Acoustics/StudioView.cs) saves the take with **R**. The uniform damping above belongs to the offline voice experiment.
