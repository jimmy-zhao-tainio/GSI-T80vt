# SC-004 · The second reading

Two imports return the same SQL. Rename a view in a separate model. Export the first model again.

```text
                          EAGER               DEFERRED
First export              dbo.v1              dbo.v1
Rename in other model
Second export             dbo.v1              dbo.renamed_v1
```

The view body remains `SELECT 1 AS Val`. The other model's view selects `91`. [Trial 7](../sc-003/Import.tsv#L7) needs one request per model and one thread.

## Experiment

This is a second analysis of [SC-003](../sc-003/README.md#02--the-other-model). Take its thirteen deferred import trials. Conceal the identity of every object. Compare the public outcome at return, then change only the other model's object name and repeat the export. Count each pair at the first observation that distinguishes it.

| Observation | Original | Local repair |
| --- | ---: | ---: |
| Different at return | 3 | 0 |
| First difference after rename | 2 | 0 |
| Still agree | 8 | 13 |

Two wrong names and one exception are apparent at return. In [trial 7](../sc-003/Import.tsv#L7) and [trial 17](../sc-003/Import.tsv#L17), the complete exported records initially agree. The second trial imports two views and changes only the second view's identity. The export order also changes. Supplying the requests eagerly, moving the nested operation past the last request or running it in a separate task preserved the original names.

[Import.cs](../sc-003/Import.cs) independently checks the object references and full module records. Its recorded names distinguish every module difference in this specimen. The builder used a [resolver shared within the execution context](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L180-L214). In the local repair each node resolves through its own builder. [The second run](Replay.tsv) records that working tree, pending release. Both columns use the same thirteen inputs.

## Repeat the reading

From the T80 project root after [building](../../README.md), use the Lisp worker. No Meta checkout is needed to read the recorded trials.

```powershell
$machine = '.\out\lisp\t80-lisp.exe'
& $machine --run .\docs\sc-004\after.lisp
& $machine --run .\docs\sc-004\after.lisp -- .\docs\sc-004\Replay.tsv
```

[after.lisp](after.lisp) reports the physical file lines for differences that first appear on the second reading. The narrow question is whether changing one independently created model can alter another's observable state. Shared state can be intentional in other contracts.

## Research basis

[Banerjee and Naumann](https://arxiv.org/abs/cs/0212003) study representation independence under restrictions on references crossing ownership boundaries. Here the independent model serves as a handle on an otherwise invisible reference. [Segura et al.](https://idus.us.es/items/a8835a99-987a-4841-8f14-a4a824507ebd/full) describe metamorphic tests that compare related executions. The expected relation here is that an unrelated rename leaves the export unchanged.

The next experiment would use [state-machine test sequences](https://quviq.com/documentation/eqc/eqc_statem.html) on previously unexamined APIs. Choose independent instances before reading the implementation. Vary the point at which the second operation runs. Retain the shortest sequence that changes the first instance. These thirteen trials establish the value of a second reading on one known specimen.
