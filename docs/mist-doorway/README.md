# MIST · Diffraction at a doorway

A pulse passes a freestanding screen and enters a second chamber through a 1.4 m opening. All three sections use the same source, instant, height and gain.

[![Specular paths, one diffraction and two successive diffractions in the receiving chamber.](../images/mist-doorway.png)](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/main/docs/images/mist-doorway.html)

[Download the comparison](https://raw.githubusercontent.com/jimmy-zhao-tainio/GSI-T80vt/main/docs/images/mist-doorway.html) and open the HTML file locally. Point at any section to read signed pressure at the same coordinates in all three. **Show earlier stages** separates direct illumination of the doorway from echoes reaching it.

## The diagonal

The screen ends at **E** = (3.30, 1.12) m in plan. The lower jamb is at **J** = (4.40, 1.90) m. Continue the line through E and J into the receiving room.

```text
Y(X) = 1.12 + (X − 3.30) × (1.90 − 1.12) / (4.40 − 3.30)
```

At X = 5.30 m this line crosses Y = 2.538182 m. Every point on the vertical screen edge comes into sight at once. The rays cross the jamb below the lintel. The one-edge calculation therefore gains the entire contribution from that edge. This accounts for the diagonal in the middle section.

The right section also includes sound travelling from the screen edge to the jamb and then to the receiver. Its contribution changes in the opposite direction. The display takes the magnitude only after summing the signed pressures.

The reflection boundary is a different line. It runs from the source image at (1.45, −0.32) m through E and crosses the same X at **Y = 2.676757 m**. The first diffraction removes that earlier cut. The shorter diagonal starts at the same jamb and lines up with the other end of the screen at (1.50, 1.12) m.

## Measurements

The test isolates the near screen edge and the lower jamb. For each offset the entry is pressure above the boundary minus pressure below it, in mPa. Positions are evaluated directly, without reading display pixels. The two integrations use the same pulse. Neither uses the result of the other.

| Offset on each side | Screen | Screen then jamb | Sum |
|---:|---:|---:|---:|
| 1 mm | +73.1266129 | −73.1090047 | +0.0176081 |
| 0.1 mm | +73.1555714 | −73.1538171 | +0.0017543 |
| 0.01 mm | +73.1583633 | −73.1581880 | +0.0001753 |
| 0.001 mm | +73.1586414 | −73.1586240 | +0.0000175 |

The pair approaches **42.80966 mPa** from both sides. Other arrivals contribute to the full section. Moving the jamb by +10 mm in the isolated test moves the crossing by +18.1818 mm to Y = 2.556364 m and changes the limiting pressure to 42.01846 mPa. The geometry of the published section stays fixed.

At X = 4.85 m, the two screen ends predict separate crossings at Y = 2.021034 m and 2.219091 m. Across probes 0.0001 mm either side, the one-edge section changes by −9.160445 and +6.266053 mPa respectively. Including the two-edge terms reduces those differences to +0.000059 and +0.000028 mPa. At X = 5.60 m the same line of sight changes before the pulse has arrived via the near edge. The isolated test returns zero.

## Method

The [scene](scene.txt) records the output of the [Lisp program](../../samples/mist-geometry.lisp) at [44605b1](https://github.com/jimmy-zhao-tainio/GSI-T80vt/tree/44605b1). The source is at (1.45, 2.56, 1.32) m. The receiver plane is at Z = 1.30 m. The clock reads sample 710 at 48 kHz, exactly 710/48000 s. The displayed time is rounded. The program links the MIST solver, including its 120-interval pulse and cubic reconstruction with two samples of latency.

[Calamia and Svensson, equations 1–4](https://doi.org/10.3813/AAA.918433) give the finite rigid-edge integral. For an air angle of 2π the wedge index is 1/2. [First.cs](First.cs) evaluates the directional factor at each edge. [Illumination.cs](Illumination.cs) projects unfolded polygon rims onto each doorway edge and backtraces the resulting intervals to determine visibility in this scene.

For two vertical edges, let m, n and l be the three leg lengths, a the drive, and D = −β/(8π) the directional factor. The calculation follows [Svensson, Fred and Vanderkooy, equation 22](https://user.faktiskt.io/svante/JASA106_2331_Svensson.pdf#page=5). The leg joining these edges travels through air, so the common-baffle factor is one.

```text
p₂(t) = ∫∫ a(t − (m+n+l)/c) D₁(z₁,z₂) D₂(z₁,z₂) / (m n l) dz₂ dz₁
```

Both factors depend on the elevation of the middle leg. Integrating out the first direction before evaluating the second would lose that dependence.

Near the boundary the jamb integrand has a peak that narrows with receiver offset. In [Second.cs](Second.cs), for each screen height, substitute u = tanh(η/4), where η is the signed sum of the two axial hyperbolic angles at the jamb. Each angular term then has a primitive atan(u cot(q)), where q is one quarter of the corresponding angular argument. Integrate the smooth multiplier's value at u = 0 against this primitive, then integrate the remainder with eight-point Gauss–Legendre panels growing outwards from the peak. At exact coincidence use half the switching path with the symmetric edge limit. The paired probes in the table never sample that convention.

Independent integration in physical heights, with panels refined about the shortest path on the jamb, supplied the off-boundary checks in [Program.cs](Program.cs). These include the floor image at X = 4.85 m. Checking absolute pressure away from the boundary can detect errors that would cancel in a difference. The figures above describe numerical agreement for these paths.

## Scope and reproduction

The study is separate from the live `mist -Scene Geometry` instrument. The section includes specular paths, first diffraction at the doorway and screen with selected incident reflections, and four vertical screen-to-jamb pairs with direct and floor-reflected illumination. Other edge pairs, reflections after diffraction, shelf diffraction and higher orders are omitted. The study tests continuity at these particular crossings. It gives no global accuracy bound for the room.

From the repository root with .NET 9, run the checks alone or supply a new HTML output path to compute the 350 × 550 section.

```powershell
dotnet run -c Release --project docs/mist-doorway
dotnet run -c Release --project docs/mist-doorway -- Doorway.html
```

The section uses 8 mm display spacing. One Release run on an i7-9750H took 46.8 seconds to calculate all 192,500 positions. The largest change in the original one-edge sum after conversion to display layers was 3.28 × 10⁻⁸ Pa. Probe checks use double precision and finer integration than the map. The self-contained HTML stores five compressed float32 pressure layers. Its controls change the display only.
