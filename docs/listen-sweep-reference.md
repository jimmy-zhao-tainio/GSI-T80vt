# LISTEN sweep reference

Investigation closed. The Git tag `listen-sweep-reference-v1` identifies the implementation, measurement settings and regression fixtures as one reproducible baseline. The [operator's manual](../TERMINAL.md) describes the controls.

## Measurement

[LISTEN](../src/T80/Audio/ListenSweep.cs) recovers pressure by dividing the recorded spectrum by the [six-second logarithmic sweep](../src/T80/Audio/SweepSignal.cs) within the analysis band. The full impulse has a raised-cosine taper at each end. The lower transition is 20–25 Hz for the default 20 Hz start and 10–18 Hz for the optional 10 Hz start. Both display from 20 Hz. The separate bass-tail measurement keeps its original filter.

A waterfall row labeled *T* rises from zero at *T* minus 60 ms to full weight at *T*. The final 60 ms taper ends at 500 ms or the end of the available tail. The plotted level uses the change in band power relative to the first row, anchored to the measured response. `InspectRow` exposes the signed windowed pressure and complex spectrum before this reduction.

## The 60 ms control

At 48 kHz, add a decaying 20 Hz mode to a unit direct arrival. Reverse the mode alone for the second take. For sample time `t = n / 48000` and `n >= 0` the reference pressure is

```text
h[n] = delta[n] ± (20/48000) exp(-10 t) sin(40 pi t)
```

The first displayed band overlaps a single Fourier bin at 20.5078125 Hz. The 10–18 Hz taper passes that bin at unity. Filtering still spreads the direct impulse into the window, which gives the direct arrival itself zero weight. At 60 ms the two signed errors from the direct path and the positive mode reinforce each other.

| Mode polarity | Gain error | Phase error | Complex coefficient error | Windowed pressure error |
| --- | ---: | ---: | ---: | ---: |
| Positive | +0.036 dB | +8.90° | 15.56% | 49.45% |
| Negative | +0.063 dB | −5.18° | 9.10% | 29.06% |

These errors compare the recovered signal with the same window applied to the unfiltered reference. Coefficient error is the magnitude of the complex difference divided by the reference magnitude. Pressure error uses the L2 norm over all windowed samples. In the positive case the absolute error norm falls from 0.00934 to 0.00496 between 55 and 60 ms. The reference norm falls faster, from 0.02003 to 0.01002.

The [regression fixture](../tests/T80.Tests/ListenSweepGateTests.cs) separately verifies the implementation against a time-domain calculation of the **filtered** pressure. Passing that check establishes reproducibility. The table records the residual error against the known field for this synthetic case. An identity trace cannot be subtracted in decibels to remove coherent interference.

## Offline replay

From the repository root on Windows with .NET 9, run

```powershell
dotnet test tests/T80.Tests -c Release --filter "FullyQualifiedName~ListenSweepGateTests|FullyQualifiedName~ListenSweepGuardTests|FullyQualifiedName~StudioReferenceTests" --logger "console;verbosity=detailed"
```

The fixtures generate their own inputs. The [single-wall experiment](../samples/mist-plane.lisp) checks propagation and mono recording separately from sweep analysis.
