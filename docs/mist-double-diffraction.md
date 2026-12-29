# MIST · Compiled second-order diffraction

Use `:diffraction-order 2` in a `mist:scene` passed to `mist:compile-scene`. The bank contains the signed sum of direct sound, visible specular reflections, first diffraction and two successive diffractions. Keep everything else fixed and subtract an order-1 response to inspect the increment. The existing `:diffraction t` selects order 1. Omit both options for specular propagation alone.

## Try a shadow probe

The [Lisp example](../samples/mist-double-diffraction.lisp) places a monopole and a coincident pair of capsules on opposite sides of a rigid prism. The back face is inclined. The only paths through second order reaching the probe bend around two edges.

From the repository root, build the worker and run the sample twice with the same cache directory. Use a new WAV name on the first run.

```powershell
dotnet build src/T80.Lisp -c Release
$worker = ".\src\T80.Lisp\bin\Release\net9.0\t80-lisp.exe"
& $worker --run .\samples\mist-double-diffraction.lisp -- .\out\edge-cache .\out\shadow.wav
& $worker --run .\samples\mist-double-diffraction.lisp -- .\out\edge-cache
```

The example reports zero first-order peak and a second-order impulse sum of approximately 0.16205387695. Change `tilt` from 250 to 0 mm for parallel front and back faces. The sum becomes 0.16099047638. These sums check the integrated weights of the paths. They are not measurements of the exact static field.

Use `mist:estimate` for a timed probe. `mist:response` gives the double-precision samples. `mist:record` accepts a dry WAV or impulse, and `mist:sweep` reuses the same transfer. A change of drive needs no new geometry calculation. For a rotatable pressure display and live order comparisons, use [the compiled pressure volume](mist-solids.md) with `mist:preview`. The ordinary volume preview retains its specular and EDGE 1 modes.

## Supported geometry

- Use an empty `VIEW` for the control or one closed convex rigid polyhedron in free air. Enclosing walls, material filters, distributed loss and curved patches are unsupported. The horizon is 1–500 ms.
- Supply matching edge endpoints in millimetres. Either winding is valid. Coplanar panels can subdivide a face if the seams match. A seam inside a face does not diffract. Use identical coordinates for shared vertices.
- Keep sources and capsules outside the solid and off every extended face plane. The compiler rejects coincidences within the 10⁻⁹ m plane tolerance. Approach grazing from either side. An exactly coincident source or receiver needs a separate limiting treatment.
- The raw offline format uses `DIFFRACTION 2` and `SOURCE` rows. The compiler rejects unsupported scenes. There is no automatic reduction to a lower order.

## Calculation

[DiffractionExterior](../src/T80/Acoustics/DiffractionExterior.cs) orients the supporting planes away from the solid, verifies the closed contours, joins subdivisions of a wedge and compiles source and receiver coordinates in each visible edge frame. For a convex solid, a reflected ray leaves the supporting half-space containing the body. Two open edges can exchange an exterior straight ray only if they share a face. These facts eliminate the interior mirror search. The existing trace checks direct and reflected paths. The original finite-wedge integral supplies first order.

For every ordered visible pair, let P and Q range along the two edges. Write m = |S−P|, n = |P−Q| and l = |Q−R|. With drive a and delay τ, [Svensson, Fred and Vanderkooy, equation 22](https://user.faktiskt.io/svante/JASA106_2331_Svensson.pdf#page=5) gives the second-order approximation used here.

```text
p₂(t) = ∫∫ a(t − τ − (m+n+l)/c) D(S,P,Q) D(P,Q,R) / (2 m n l) dP dQ
```

The ½ accounts for propagation along the common rigid face. Both directivities use the same middle leg, including its elevation. For each wedge take the common face as azimuth zero. Let θ be the azimuth of the other endpoint, ν = π / exterior air angle and z the coordinate along the edge. For the two endpoints U and V in this frame, r is perpendicular distance to the edge line.

```text
η = asinh((z−zU)/rU) + asinh((z−zV)/rV)
q± = ν(π ± θ)/2
D = −ν/(2π) Σ± sin(q±) cos(q±) / (sin²(q±) + sinh²(νη/2))
```

[DiffractionPair](../src/T80/Acoustics/DiffractionPair.cs) evaluates this explicit expression by Gauss–Legendre quadrature. There is no grid of air samples or system of unknown boundary pressures. The inner leg sum n+l is monotone on each side of its minimum. Inverting it at sample boundaries keeps each inner panel within one cubic delay interval. For terminal panels at a shared vertex, integrate distance `L u⁴` with weight `4 L u³` on the unit interval. This concentrates nodes near the integrable corner. Other panels retain adaptive subdivision for narrow angular peaks and finite endpoints. The compiler deposits signed weights directly in the existing causal fractional-delay kernel. MIST's two-sample basis latency applies once to the complete path.

The compiler rejects paths beyond the time horizon, groups identical local integrals by exact scalar arguments, and accumulates independent pair buffers in a fixed order. Coincident capsules share the computation and retain independent arrays. The response cache includes diffraction order and a version for the shared-vertex quadrature and preserves the earlier encodings for orders 0 and 1. A pair exceeding 20 million subdivision visits fails the build. Cancellation or failure produces no partial bank.

## Independent checks and limitations

[Path tests](../tests/T80.Tests/DiffractionPairTests.cs) use reference integrals evaluated separately from the delay-panel calculation. [Worker tests](../tests/T80.Tests/DiffractionCompileTests.cs) exercise the Lisp API and cache.

- For the cube [−1,1]³ m, S = (−3,0,0), R = (3,0,0), four opposite pairs contribute. Integrate both physical heights u,v from −1 to 1 with m = √(5+u²), n = √(4+(u−v)²), l = √(5+v²), ν = 2/3 and θ = π+atan(½). The shortest path is 2+2√5 m. At 48 kHz the first nonzero coefficient is at index 906. Convolution with the 120-interval MIST pulse gives +0.080356923 Pa at sample 950 and −0.068761803 Pa at sample 1000.
- At R = (3,1±10⁻⁶,0) m and sample 915 the first-order jump is 0.080358899 Pa. The two through-second-order values are about 0.042082152 and 0.042082236 Pa. A separate test moves the second peak off the end of the edge. Its limiting jump is the negative first-order integral over just the switching segment.
- At sample 950 the same two probes give 0.001394736 and 0.015755945 Pa. Reducing the offsets from 1 to 0.1 µm changes the difference from 14.3612 to 14.3614 mPa. This later discontinuity remains in the signed data. The early cancellation does not establish continuity throughout the pulse.
- For adjacent tetrahedron edges use distances u,v from the shared vertex. Here n = √(u²+v²−uv). Split the square into two triangles and substitute (u,v) = √8 s(1,t) and √8 s(t,1). The Jacobian cancels the 1/n singularity. Independent integration gives a second-order sum of 0.00113151891 for S = (−2,−2,−2) and R = (−2,2,2), with vertices (±1,±1,±1) whose coordinate product is positive.
- An inclined face tests unequal wedge angles and nonparallel edges. The tests also exchange source and receiver, change panel order and winding, rotate the experiment and subdivide faces and edges.

These checks verify evaluation of a truncated analytical model. The two-edge term can itself switch visibility, so discontinuities can remain where higher orders matter. There is no independent vertex term. No global bound on the rigid boundary residual, total pressure, or valid wavelength range follows from the checks. Treat the results as contributions through second order. The approximation can miss the leading arrival in deeper shadows.
