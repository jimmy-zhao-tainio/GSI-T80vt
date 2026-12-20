# SC-003 · Method and coverage

[Results and replay](README.md) · [Flow queries](../../OBSERVATIONS.md#local-flow)

## Could the instrument find it?

**It finds a place to try an experiment.** The join hypothesis and files were supplied. This is a retrospective calibration. The import and index comparisons were separate leads. The sample was selected for variety, so it cannot estimate the prevalence of defects.

1. [survey.lisp](survey.lisp) used T80's existing `boundaries` instrument over nine C# roots. It counted 261 `Try…` calls in MetaWeave execution and 411 in transform SQL. A name match gives little indication of what a failed attempt will do next.
2. [census.lisp](census.lisp) asks two questions about local data flow without using application identifiers. [FORK](fork.png) finds inputs shared by a successful early result and the code following it. [CARRY](carry.png) finds initialized locals in use across a parameter enumeration. [Roslyn](../../src/T80.Analysis/Consumers.Flow.cs) supplies local symbols and region flow. [Lisp](../../samples/vi-flow.lisp) chooses the query, input threshold and nesting depth. The operator chooses what should agree.
3. [Sites.tsv](Sites.tsv) preserves every retained row in source order. The only FORK with at least two shared inputs and a use two loops deep was `ExecuteJoin`. Five inputs reach both regions. The predicate reappears at line 428. An investigator could reach that comparison without knowing its name. The depth filter was chosen after inspection. Neither the filter nor the graph derives the error contract.
4. CARRY brought the parser and builder in `ImportSqlCodeBatch` into view. The extra question was whether acquiring the next item could disturb either one. The public parameter type allows arbitrary iterator code. Its actual implementation, the builder's resolver and the downstream model links needed separate inspection.
5. The same rules retain [a boolean parser](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/Meta/Surfaces.Xml/ModelXmlCodec.cs#L193-L206) whose continuation deliberately throws and [a file-name loop](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/MetaTransformScriptSqlService.cs#L1267-L1287) over characters. Neither gives reason to expect interchangeable implementations. No automatic defect labels or precision estimate follow from the counts.

### Coverage

Each cell gives examined / retained. Both queries used minimum one input and depth zero for the census.

| Root | C# files | FORK | CARRY |
| --- | ---: | ---: | ---: |
| Meta · MetaWeave/Script/Execution | 15 | 3 / 3 | 14 / 8 |
| Meta · MetaWeave/Script/Sql | 33 | 0 / 0 | 1 / 1 |
| Meta · Meta/Surfaces.CSharp | 8 | 0 / 0 | 9 / 2 |
| Meta · Meta/Surfaces.Xml | 14 | 1 / 1 | 6 / 5 |
| Meta · Meta/Operations | 25 | 1 / 1 | 4 / 2 |
| Meta-BI · MetaTransform/Script/Sql | 57 | 0 / 0 | 7 / 7 |
| Meta-BI · MetaTransform/Binding | 35 | 3 / 1 | 14 / 9 |
| Meta-BI · MetaDataQuality/Core | 37 | 0 / 0 | 10 / 5 |
| Meta-BI · MetaSqlScript/Core | 3 | 0 / 0 | 0 / 0 |
| **Total** | **227** | **8 / 6** | **65 / 39** |

Zero reported input issues or failed regions in 18 reports. Only the core library is referenced during these queries. This samples specific statement forms. It excludes other guard forms, field and heap dependencies, aliases and calls across methods. Region membership cannot establish that the same value reaches every use. The execution probes separately build against the subject projects.

### Execution

For each singleton family [Weave.cs](Weave.cs) uses the ordered Cartesian product of `NULL`, `0`, `1`, `'1'`, `'a'`, `'A'` and `''`. The import and execution services receive actual SQL strings. Readings distinguish success, column order, ordered typed cells including null, repetitions and issue codes. They omit diagnostic wording and source offsets. `I` marks an integer, `S` a string and `N` a null.

| Family | A and B | Differ / pairs |
| --- | --- | ---: |
| inner | Plain equality and equality conjoined with true | 16 / 49 |
| left | Same comparison with null extension | 16 / 49 |
| reversed | Operands reversed on both paths | 16 / 49 |
| parenthesis | Plain equality and grouped equality | 16 / 49 |
| exists | Same comparison inside correlated `EXISTS` | 0 / 49 |
| control | Plain inner join twice | 0 / 49 |
| sets | Duplicates, case and order, empty right side, mixed keys, different text, nulls | 3 / 8 |
| direction | Requirement, progress events and target IDs | 1 / 4 |

In `exists` both paths issued 16 mismatch errors. In `control` neither issued one. Duplicates yielded four rows, and both paths preserved the same observed case and row order. No guarantee about future ordering is implied. Four additional grouped requirements ran separately. The instrumented build visited the guard 967 times and took the shortcut 612 times. Bypassing it produced 867 visits and zero acceptances. A visit is internal to execution. Failures can stop later work.

For [Import.cs](Import.cs), `n` counts outer requests and `after` specifies how many have been yielded at the interleaving. `same` and `distinct` select view names, `short` uses a smaller inner graph and `isolated` schedules the other import in a task. Both routes use the same immutable request values. A is always the eager batch. B uses sequential calls or deferred enumeration. The test compares complete module records before and after the inner rename and checks object identity directly. The TSV shows names, owner, identifier and subsequent names. Recovery compares module exports. [Index.cs](Index.cs) encodes UTF-8 bytes as hex so whitespace and normalization remain visible.

### Learning a condition

[mine.lisp](mine.lisp) searches conjunctions of supplied features. For each operand pair it records nullness, kind agreement, integer membership and literal spelling agreement. Keep literals shared by every disagreement, enumerate subsets, then retain a shortest conjunction with no training errors.

```text
LEFT-PRESENT AND RIGHT-PRESENT AND DIFFERENT-KIND
FIT                16 cases   0 errors
NEW INPUTS         33 cases   0 errors
NEW FORMS         147 cases   0 errors
OUTSIDE RELATION   98 cases  32 errors
```

Training used the inner join on `NULL`, `1`, `'1'` and `'a'`. The remaining 33 inner cases and three further join families all agreed with the prediction. Applying it to the two control families creates 32 false positives. The labels describe a **difference between executions**. With the same values one can get two errors or two successes. The vocabulary and split were selected with knowledge of the problem. This is a compact description of those singleton trials, with no safety guarantee on arbitrary expressions or rowsets.

### Cost

One local release replay on Windows, .NET SDK 9.0.102. The stock Lisp survey took 5.83 s and the 18 flow reports took 10.15 s including worker startup. The probes timed execution separately from builds and process launch. MetaWeave took 696 ms for 612 paired calls and four grouped requirements, imports took 352 ms for 39 scenarios plus rejection and retry, and 16 index and validation cases took 42 ms. Instrumented and bypassed runs took 585 and 639 ms. These are single-run costs for small examples. The bypassed execution changes how much work is reached.

## Research basis

| Technique | Decision for this investigation |
| --- | --- |
| [McKeeman, Differential Testing](https://www.cs.tufts.edu/comp/150FP/archive/bill-mckeeman/DifferentailTesting.pdf) and [Segura et al., A Survey on Metamorphic Testing](https://idus.us.es/items/a8835a99-987a-4841-8f14-a4a824507ebd/full) | Compare executions under a specified relation. An observed difference still needs an independent reason to prefer one behavior. Follow-up mutations can expose dependencies hidden at return. |
| [Rigger and Su, NoREC](https://arxiv.org/abs/2007.08292) | A change of expression shape can make a different execution path available. Here a second transformation and direct bypass test whether the suspected optimization explains the result. MetaWeave's own evaluator supplies the comparison contract. |
| [Weiser, Program Slicing](https://userweb.cs.txstate.edu/~rp31/papersSQ/WeiserSlicing.pdf) and [Ferrante, Ottenstein and Warren, The Program Dependence Graph](https://www.cs.utexas.edu/~pingali/CS395T/2009fa/papers/ferrante87.pdf) | Begin at a control decision and retain relevant local inputs. A pair of Roslyn regions is inexpensive enough to inspect interactively. It supplies evidence for reading, short of an executable slice or full dependence graph. |
| [Cousot and Cousot, Abstract Interpretation](https://www.di.ens.fr/~cousot/COUSOTpapers/POPL77.shtml) | Partition concrete keys by presence and kind. A prospective optimizer would also need a conservative unknown state and a sound argument across all reachable rows. The probes perform no fixed-point analysis. |
| [Ernst et al., Daikon](https://homes.cs.washington.edu/~mernst/pubs/daikon-tool-scp2007.pdf) and [Menendez and Nagarakatte, ALIVE-INFER](https://arxiv.org/abs/1611.05980) | Infer a short candidate condition from examples, then try to break it on new families. The Lisp search has a finite vocabulary and no verifier for a weakest sufficient precondition. |
| [Person et al., Differential Symbolic Execution](https://doi.org/10.1145/1453101.1453131) and [Lopes et al., Alive2](https://pldi21.sigplan.org/details/pldi-2021-papers/5/Alive2-Bounded-Translation-Validation-for-LLVM) | Symbolic path comparison and bounded translation validation would be useful for an isolated comparison kernel. A faithful model of parsing, error propagation, iterators and identity would dominate this experiment. Keep those behaviors in the real services. |

## Acceptance

The local replay requires the three result tables, all 45 source locations, the isolated bypass and reference controls, the condition search and a reader traversal to reproduce. The focused T80 checks cover symbol flow, depth, rejected candidates, evidence, partial input, cancellation and Vi selection. A separate investigation is needed for persisted data, provider behavior and general equivalence.

The recorded replay passed all 350 comparison rows and 45 source rows. All 34 analysis tests and 14 selected Vi and survey tests passed. To repeat these checks from the T80 root, keep the same build directory.

```powershell
$build = Join-Path $PWD 'out/sc003/build'
dotnet test tests/T80.Analysis.Tests/T80.Analysis.Tests.csproj --artifacts-path $build -c Release -m:1
dotnet test tests/T80.Tests/T80.Tests.csproj --artifacts-path $build -c Release -m:1 --filter 'FullyQualifiedName~SurveyTests|FullyQualifiedName~ObservationFieldTests'
```
