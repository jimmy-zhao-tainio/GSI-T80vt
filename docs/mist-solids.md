# MIST · Volumetric pressure around rigid solids

## First comparison

At the usual T80 prompt in `out`, run

```text
mist -Scene Solids
```

![T80 showing the monochrome pressure volume around the cube, the central section and the three signed traces at 1.208 ms.](images/mist-solids.png)

The [sample](../samples/mist-solids.lisp) opens **02 Cube**, paused near the free-field pulse peak at the rear probe. The instrument first shows a complete lower-resolution volume marked **PREVIEW**. You can already orbit, play or scrub. **GL** identifies the OpenGL renderer. **SECTION** marks the final refinement of the selected cut. Wait for **HOLD**, **36x24x24** and **CUT 72** before comparing fine detail. Press **E** three times to compare geometric sound, propagation through one diffraction and propagation through two at this instant. At this particular probe the first two are zero. The two-edge contribution accounts for the entire modeled signal. Go back two scenes with **B** twice to inspect **00 Empty space** at the same time and gain. Press **Home**, then **Space** to watch from launch.

### Controls

| Key or gesture | Action |
|---|---|
| **Enter** | Switch between the full instrument and its place in the T80 transcript. |
| **B** / **N** | Previous / next experiment. Hold time, camera, field, gain, drive index and section positions across the sample. |
| **D** | Compile a denser volume for this experiment. Press again to cancel or restore the standard grid. |
| **T** | Cycle from pulse through the three finite-start sinusoids and back. |
| **C** | Cycle total, incident, scattered, geometric, through one, first edge alone, second edge alone. |
| **E** | Compare the three cumulative orders at the current time. |
| **X**, **Y**, **Z** | Select the section normal. Read the selected section face-on at right. |
| **↑** / **↓** | Move that section by one grid step in its normal direction. The offset is measured from the centre of VIEW. |
| **V** / **F** | Toggle the dotted section outline in 3D / centre all sections and restore the outline. |
| **[** / **]** / **G** | Change display gain by 3 dB / return to 0 dB. |
| **Space**, **Home**, **End**, **←**, **→** | Play or pause, jump to either end, step one sample. Drag any of the three traces to scrub. Comma and period change playback speed, with a minimum advance of one sample per update. |
| Drag, right-drag, wheel, **0** | Orbit, pan, zoom, reset camera. Double-click the 3D view to reset. |
| **P** | Listen to the recording. The example is only 3 ms long. |
| **R** | Save the signed total at the two capsules as a stereo WAV. The example uses coincident capsules. |
| **F6**, **F5** | Edit the Lisp source and apply it to the block. This starts a new study. |

### Reading the display

The solids study requires OpenGL 3.3. If the context or shader fails, the instrument displays **GL ERROR** with the reported reason. Ordinary MIST modes keep their existing fallback.

The left view integrates the pressure display along perspective rays through a three-dimensional grid. All rays meet at one eye. Orbiting preserves focal length and the section remains face-on. Thin lines mark the observation window. The cross and ring locate the source and microphone. The GPU clips rays against the same supporting planes used by the acoustic model. Subpixel coverage blends light at each visible edge after clipping. The dotted rectangle locates the section at upper right. Its pressure comes from an independent set of observations at exactly that offset. Markers in the section appear only when their positions fall on it.

**I**, **S** and **T** are the signed incident, scattered and total pressures at the coincident capsules. For spaced microphones, **L**, **R** and **M** show the two capsules and their mean. The acquisition cursor stops at the current sample. **MID** reports the selected component at the exact midpoint. Changing the grid, camera, field selection or gain leaves the recorded signals intact.

The monochrome volume uses MIST's pressure-magnitude transfer and contour bands. The section uses light contour lines for positive pressure and dark lines for negative. The traces and numeric readings preserve polarity. Gain begins at −12 dB, giving the traces a range of about ±3.98 Pa. It stays fixed across frames and scenes. Trace height and brightness can saturate without clipping the recording. The optical density uses a fixed length unit of 100 mm in this view. Brightness is a projection, so use the traces and readout for pressure in Pa.

The renderer filters signed display samples linearly before evaluating brightness. Along each ray it integrates the optical response of the pressure ramp between neighbouring samples, including narrow bands and zero crossings. This reduces flicker when rotating the view. Zero remains transparent. Unsupported samples inside the solid, on extended face planes or at a point-source singularity are excluded. A filter footprint touching a masked sample is omitted, so a dark margin can appear around a mask. No interpolated display value enters an acoustic calculation. The zero IR count in the status line refers to valid observations in the three base sections with no total response anywhere in the record.

For one source the incident reference is its unobstructed spherical field. Geometric sound includes visible direct sound and specular returns. Each subsequent order adds the signed pressure from that many edge interactions. Scattered pressure is total through second order minus incident, including cancellation of the incident reference in shadow. No velocity or energy density is inferred for the edge terms.

**The model stops at two edges.** A dark region can mean a missing higher-order arrival. There is no separate vertex term. The [analytical calculation and reference checks](mist-double-diffraction.md) document a remaining visibility discontinuity and the limits of the approximation. The display leaves these results intact. Neither exact rigid-boundary satisfaction nor convergence to the full exterior field has been established.

## Geometry and excitation

The experiment origin is the centre of a 480 × 320 × 320 mm observation window. VIEW coordinates add (240,160,160) mm to all relative positions. The window creates no walls. A stationary monopole at (−170,0,0) mm faces a probe at (+170,0,0) mm in homogeneous air at 343 m/s. All five bodies have circumradius 65 mm and perfectly rigid faces. There is no material filter or atmospheric loss.

| ID | Shape | Feature facing the source | Masked volume cells | Masked base section cells |
|---|---|---|---:|---:|
| 00 | Empty space | Free-field reference | 0 | 0 |
| 01 | Tetrahedron | Edge midpoint | 76 | 36 |
| 02 | Cube | Face centre | 216 | 84 |
| 03 | Octahedron | Vertex | 160 | 104 |
| 04 | Dodecahedron | Edge midpoint | 312 | 136 |
| 05 | Icosahedron | Edge midpoint | 328 | 132 |

The pulse is MIST's bipolar Hann-windowed cycle over 24 sample intervals (0.5 ms). It has a finite bandwidth in practice and no strict spectral cutoff. Tones of 1319.23, 2638.46 and 5276.92 Hz give wavelength / circumdiameter ratios of 2, 1 and ½. A tone starts at zero phase at launch and only plays within the 3 ms record. This shows the transient response. It does not establish a steady-state solution. The 48 kHz clock gives 144 samples spaced 20.833 µs apart. The causal cubic basis adds two samples of latency once per path.

The standard 36 × 24 × 24 volume contains 20,736 observations at 13⅓ mm pitch. Its 12 × 8 × 8 preview uses every third centre in every dimension. These are the same observations at both resolutions. The preview has 40 mm pitch and can miss fine structure or alias short wavelengths in the pulse. MIST withholds the coarse cloud for tones at or above the spatial Nyquist frequency, including the 5276.92 Hz drive.

**D** requests 54 × 36 × 36 observations at 8.89 mm pitch. The standard grid stays visible during **VOLUME**. The display switches when all 69,984 positions are ready. Each position uses the same analytical model. The microphone, time cursor and section are unchanged. Changing experiments releases this larger grid.

Compare the [standard cube](images/mist-solids.png) with the [denser cube](images/mist-solids-dense.png) at 1.208 ms. Both recordings give 2.5012 Pa at the probe. The right-hand section and traces match pixel for pixel.

Each orthogonal section starts with 24 × 24 cell-centred observations at 20 mm pitch along X and 13⅓ mm along Y and Z. The selected section refines to 72 × 72, reusing every base observation and evaluating 4,608 additional positions with the same model. The shortest displayed tone spans 9.75 steps along X in the refined section. For **GEOMETRIC** and **INCIDENT**, **CUT 504** gives a denser section. This uses the existing direct and specular path tests with a compact visibility mask. Each position evaluates the signed source at its own retarded time. These two components require no edge integrals. The grid retains the 72 × 72 section centres. Switching back to a field that includes diffraction returns to the 72 × 72 section.

Near edges, fine structure can fall between observations. Increasing the grid samples more points without changing the model or the probe.

## Computation and checks

Only the selected experiment compiles. The compiler builds the nested preview, the selected section, the remaining sections, the full volume and finally the refined section. The visibility mask uses one bit per candidate path plus an unsupported-point flag at each dense observation. Switching axes or moving the selected cut replaces its refinement. The base section remains available while the new detail compiles. An ordinary frame changes the convolution time. A changed drive reuses all impulse responses. Moving a section replaces just that section. The volume stays fixed. Orbit and exposure reuse the displayed pressures.

The volume compiler tests coordinate reflections and permutations that preserve the monopole, window, sampling lattice and exact polygon loops. It also checks mask and visibility decisions before sharing an impulse response. The standard cube needs 2,808 independent volume responses. The icosahedron in the sample has no accepted reduction. All shapes use the same acoustic kernel. The signed responses contain four double-precision arrays per independent observation. The study reserves space for the three base sections per experiment, one active refinement and the largest volume under a 192 MiB estimate. The sample reserves about 171 MiB before symmetry savings. It evicts the least recently used volumes as needed. For **D** the estimate allows up to 512 MiB for the combined banks, about 500 MiB for this study before symmetry savings. Rendering buffers, microphones and transient scratch are additional.

In a six-worker run on an i7-9750H under concurrent load, the first cube volume appeared in 1.45 s. The full cube and all three sections took 33 s. The tetrahedron and octahedron each took about two minutes and the dodecahedron took 231 s. The icosahedron preview took 25 s. Its full volume was not timed. Those volume timings exclude the final section refinement. The time depends on how many edge pairs are visible and how much symmetry can be verified.

For the first five scenes, all 768 preview observations matched the corresponding observations in each finished volume exactly. Independent pressure spot checks differed by at most 2.30 × 10⁻⁷ Pa. These checks test the display against the analytical kernel. They do not measure error against the physical field.

The [scene tests](../tests/T80.Tests/SolidPreviewTests.cs) check the actual Lisp output, topology, edge lengths, radius, orientation, clocks and source conditions. The [resolution tests](../tests/T80.Tests/PressureResolutionTests.cs) compare the denser free field with direct evaluation at every cell centre. The [volume tests](../tests/T80.Tests/PressureVolumeTests.cs) check off-section values, nested observations, exposure at rest, occlusion and sampling limits. The [GL tests](../tests/T80.Tests/PressureGlTests.cs) check fractional-pixel motion of the cube outline, occlusion and light integrated across narrow contour bands. The [section tests](../tests/T80.Tests/PressureDetailTests.cs) check nested samples and the drive and axis controls. The [display tests](../tests/T80.Tests/PressureViewTests.cs) check free-field delay, polarity, spherical spreading, symmetry, masks, and the cube against separately evaluated cumulative orders and capsule samples. They also cover cancellation, editing, gain, scrubbing, camera reset and reuse.

A separate run compiled all six sets of three centred sections. At frame 65 the pulse and each of the three tones gave finite values at all 9,876 unmasked points and six midpoints.

Eight valid observations in **05 Icosahedron** gave an all-zero response (two on the Y section and six on Z). For example, take (+70, 0, −6⅔) mm relative to the centre. The direct segment enters the body. Counting adjacencies from the faces visible to the source to those visible to this observer requires at least three edge crossings. This is a limitation of truncating the path expansion. The sample’s rear microphone still receives a signal. On the 36 × 24 × 24 icosahedron lattice the same geometric check identifies 20 cell centres requiring at least three edge crossings. Independent evaluations there returned zero total response despite a nonzero incident pulse.

To define another experiment, supply one source, a compatible convex exterior or an empty VIEW and `:diffraction-order 2` to `mist:scene`. Use `(mist:preview scene :name "Example" :planes 24 :volume 36 :detail 3 :intervals 24 :tones '(2000 4000))` as the last form. Use `:detail 3` for threefold refinement along both section axes. Omit it or use `:detail 1` for a single resolution. The base section side and longest volume dimension each accept 4–96, subject to the bank limit. Omitting `:volume` uses the section size as the longest dimension. A nested preview is available when every dimension is at least 12 and divisible by three. Frequencies must be positive and below 24 kHz. Choose the grid and horizon to resolve the requested drive. Group compatible previews with `(mist:experiments 0 first-preview second-preview)`. The initial index is zero-based. Only the Lisp sample defines the five geometries.
