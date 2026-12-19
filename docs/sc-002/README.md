# SC-002 / Change across a boundary

Pass 1 · 19 December 2026 · Windows Release build

[Download the SC-002 handoff](SC-002-handoff.zip) · [Instrument manual](../../OBSERVATIONS.md#change-across-a-boundary)

The archive contains the full report, commands, measurements, scripts, screenshots, test logs and both patches. To repeat the measurements, extract it to `out/checks/sc002` and open `SC-002-results.md`.

## Reading

**Start with the extraction service.** In Meta-BI, `MetaDataQuality/Core/MetaDataQualityCandidateDiscoveryService.TransformScriptExtraction.cs` changed in five of eight eligible edits to `MetaTransform/Script/Sql/TransformScriptNavigator.cs` and none of 22 other eligible edits inside `MetaTransform/`.

| Repository and candidate | With A | Without A | Difference in percentage points |
| --- | ---: | ---: | ---: |
| Meta-BI, extraction service | 5/8 | 0/22 | +62.5 |
| Same service, filename family | 5/9 | 0/21 | +55.6 |
| Meta, `Meta/Surfaces.Sql/SqlOperationTarget.Sql.cs` | 3/5 | 0/6 | +60.0 |
| T80, `src/T80/TerminalWindow.cs` | 3/4 | 2/3 | +8.3 |
| T80, `src/T80/Lisp/Protocol.cs` | 2/4 | 2/3 | -16.7 |

The first three navigator changes left the extractor alone ([`3652abb`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/3652abb20a7d7b51d9ffe02ea2571b9164e15947), [`4adfbd3`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/4adfbd3d680e640f6e49842d7f8abb95c029f634) and [`b0d0b2f`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/b0d0b2f01515bcdb175f787e72f160ccafd02bc5)). All five joint edits fall on 15–17 December ([`bf3b993`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/bf3b993af10e7dfee45d70ec6d58665b32b13194), [`76ee1b4`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/76ee1b4a4c1c13dd8799b1f49818c8ccd5b7363c), [`b84272c`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/b84272ca578173ce208a92c1344ee9880e52d6f8), [`17eed1a`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/17eed1aa5f4c49c84c8c6bdb2fbf06a934bcbac0) and [`fbea67c`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/fbea67c0684518897e18e96a08a9f0cc14c3fce6)). The first diff introduces calls such as `navigation.TryGetQuerySpecification` and `navigation.TryGetJoin`. The last includes pivot and unpivot navigation in both files. This is a useful place to read. Five edits may reflect one coordinated refactoring.

The family adds [`76db461`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/76db461038251b197367abb2453944f10d6e6e3d), which introduced `TransformScriptNavigator.Expressions.cs`. The extractor moves to second place. `TransformValueLineage.cs` moves ahead with 4/6 versus 0/3, based on only nine eligible columns. This check groups filenames. No symbol resolution was attempted.

In T80, 3/4 for TerminalWindow alone sounds persuasive. The other Vi edits already touch it 2/3 of the time. The comparison leaves a small difference across just seven observations.

## Operate

Build the solution in Release mode from the GSI-T80vt repository root. Start in a scratch buffer so that `../meta-bi` resolves from this directory.

```powershell
.\src\T80\bin\Release\net9.0-windows\t80.exe -Vi
```

```text
:runtime vi-observe
:coupling ../meta-bi | MetaTransform/Script/Sql/TransformScriptNavigator.cs | MetaTransform | 5c5ffafa4653f597f67003a83276d5c5d05a05a1
```

The first row selects the extractor. Space advances through the dated history. Three presses show the first joint edits. A fourth reaches the last joint edit. The preceding change, [`76db461`](https://github.com/jimmy-zhao-tainio/meta-bi/commit/76db461038251b197367abb2453944f10d6e6e3d), appears as `neither` for the single-file query. Backspace goes back. Up and Down change candidate. N shows revision and coverage. F6 returns to Vi.

![The selected candidate and local comparison](coupling.png)

![Early exceptions and the first four joint changes](joint.png)

[Last three columns](late.png) · [Independent commit list](independent.tsv) · [Headless JSON](bi-wire.json) · [Family JSON](family-wire.json)

## Coverage and cost

Each run pins the full revision, takes up to 500 non-merge commits, excludes roots and changes touching more than 50 distinct paths, and retains scope changes in reverse Git log order. C# filters use ordinal case. Tests are included. The sample excludes `Build/`, `Demos/`, `vendor/` and suffixes `.meta.cs`, `.bindings.cs`, `.g.cs` and `.Generated.cs`. Support is three eligible touches in both groups combined. No run reached the history or row limit. All three repositories were full histories with zero unknown parents in the selected columns.

| Repository | HEAD measured | Anchor | Scope |
| --- | --- | --- | --- |
| Meta-BI | `5c5ffafa4653f597f67003a83276d5c5d05a05a1` | `MetaTransform/Script/Sql/TransformScriptNavigator.cs` | `MetaTransform/` |
| Meta | `fedb9d8950b00f5d51adf151071f1e2a300fabc1` | `Meta/Tests/SqlXmlIsomorphicRoundTripTests.cs` | `Meta/Tests/` |
| T80 | `d958911c7dbab90603175731d64cc8bc94b5ff63` | `src/T80/Vi/ViDesk.cs` | `src/T80/Vi/` |

| Query | Scanned | Roots / broad / outside | Columns | Rows / candidates | Native ms | Parent phase ms | Peak MiB | Git calls | Fresh worker ms | JSON bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Meta-BI | 129 | 1 / 19 / 79 | 30 | 17 / 93 | 450.42 | 195.14 | 38.73 | 4 | 4180.99 | 13,603 |
| Family | 129 | 1 / 19 / 79 | 30 | 17 / 93 | 451.19 | 196.42 | 38.66 | 4 | 4344.16 | 13,588 |
| Meta | 29 | 1 / 1 / 16 | 11 | 5 / 49 | 269.12 | 120.65 | 34.24 | 4 | 3892.74 | 4,764 |
| T80 | 14 | 1 / 0 / 6 | 7 | 4 / 71 | 238.97 | 110.54 | 33.93 | 4 | 3967.36 | 3,630 |

One timed run per reading on Windows, Git 2.48.1.windows.1 and .NET SDK 9.0.102. The native timer covers `History.Coupling`. Its parent phase includes two batched `cat-file` calls, mask assembly and counting. The other two Git calls resolve the commit and read the log. Long inputs split into more batches. Peak is the native harness working set after serializing the result, excluding Git children. The fresh worker measurement includes Lisp startup, query and exit. Bytes count raw UTF-8 stdout including line termination. The native harness requested 200 rows and the sample requested 64. All rows fit both limits.

## Verification

The portable fixture and the independent Git walk agreed on all 30 columns. Vi and headless Lisp agreed on 17 ranked rows and 510 dated observations. The original companions output was byte-identical across the reader change.

All 546 Windows tests passed on the final run. An earlier run encountered a temporary file lock in a shell-link test. The unchanged test passed three times in isolation and again in the full suite.

## Limits

Absence in a known parent excludes that opportunity. Unknown parent membership is excluded separately. Missing objects that prevent Git from reading the history can fail the query. The tests cover unknown marks in arithmetic. These complete repositories did not exercise an actual missing tree. A shallow boundary is counted with roots and the repository flagged shallow. Renames are deletion plus addition. Time clustering, commit size, author and shared tasks can affect the reading. No prediction was tested. Compiler-resolved references and any new time display remain separate assignments.

## Changes

- [Display fades](https://github.com/jimmy-zhao-tainio/GSI-T80vt/commit/8c0fd332eeaae61817708d6ed13fe59cbcc4a246)
- [History reader, Lisp, table, tests and documentation](https://github.com/jimmy-zhao-tainio/GSI-T80vt/commit/0a42a9995860ced9e421d6f552cb840f51c3c4ce)
- [Carousel retirement, navigation checks and screenshots](https://github.com/jimmy-zhao-tainio/GSI-T80vt/commit/e0317967d0e935b11b0d66e230bfcca7ae1075ab)

The retirement is a separate commit. Reverting it keeps the history query and display fades.
