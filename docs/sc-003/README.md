# SC-003 · Alternative execution paths

**A pair of parentheses changed whether MetaWeave built a workspace.** In a second experiment, two Meta-BI imports produced identical SQL. Renaming a view in a separate model then changed the SQL returned by just one of them.

| Experiment | Differing pairs | Interpretation |
| --- | ---: | --- |
| [MetaWeave predicate evaluation](Weave.tsv) | 68 / 306 | Hash lookup suppresses a comparison error. |
| [MetaTransform SQL import](Import.tsv) | 5 / 28 | A nested import can supply identifiers to the wrong model. |
| [Meta record index](Index.tsv) | 0 / 15 | Fresh and retained indexes agreed on the observed state. |
| [Meta validation](Index.tsv#L17) | 1 / 1 | Intentional difference in when a valid state is required. |

The counts include controls and related variations of the same case. They measure these experiments only. [Methods, literature and coverage](methods.md) · [Source locations](Sites.tsv) · [Repeat the investigation](#replay) · [SC-004 · The second reading](../sc-004/README.md)

## 01 · A successful requirement

Run through `MetaWeaveScriptSqlService.ImportFromSqlCode` and `MetaWeaveScriptExecutionService.ExecuteQuery` with an empty in-memory source.

```sql
SELECT a.Id AS L, b.Id AS R
FROM (VALUES (1)) AS a(Id)
INNER JOIN (VALUES ('1')) AS b(Id) ON a.Id = b.Id;
```

| Predicate | Result |
| --- | --- |
| `a.Id = b.Id` | Success, zero rows |
| `(a.Id = b.Id)` | `ValueKindMismatch` |
| `a.Id = b.Id AND 1 = 1` | `ValueKindMismatch` |

[Weave.tsv line 19](Weave.tsv#L19) and [line 166](Weave.tsv#L166) record the two transformations. With a [left join](Weave.tsv#L68), the first route emits the integer and a null. With [two right keys](Weave.tsv#L299), `1` and `'1'`, it emits a real match and loses the error on the other comparison.

![T80 displaying the 49 inner joins. Sixteen cases connect an empty result to a comparison error.](pairs.png)

**Downstream test.** [Weave.cs](Weave.cs) uses the same join, projecting only `a.Id`, as a direction requirement. A returned row means a violation. If the check succeeds a separate transform emits a target record with ID `proof`. The [execution service](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionService.cs#L212-L229) evaluates [requirements](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionService.cs#L613-L651) before constructing the target.

| Right key against integer `1` | Plain equality | Equality with `AND 1 = 1` |
| --- | --- | --- |
| `'1'` | Requirement and target completed, `Target=proof` | `ValueKindMismatch`, no completed task, no workspace |
| `0` or `NULL` | `Target=proof` | `Target=proof` |
| `1` | `Violation`, no workspace | `Violation`, no workspace |

[Direction readings](Weave.tsv#L304) include the progress callback and record IDs. The target template remained empty. Four additional calls use only parentheses around the equality. The harness checks that each agrees with the conjunction, including the missing workspace on the first input.

**Why it happens.** [ExecuteJoin](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Tables.cs#L409-L445) can return before the nested loop. The [fast path](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Tables.cs#L506-L603) recognizes direct column equality and probes a dictionary. Its [key comparer](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/RuntimeModels.cs#L149-L174) treats different kinds as unequal. The [predicate evaluator](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Boolean.cs#L12-L82) unwraps parentheses, handles nulls as unknown and calls [CompareValues](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.cs#L405-L435), which rejects incompatible kinds. [EXISTS](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Exists.cs#L40-L103) already checks whether it is safe to skip a comparison. The [preparation pass](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/MetaWeaveScriptExecutionSession.Preparation.cs#L486-L503) consults that check.

**Intervention.** [counterfactual.ps1](counterfactual.ps1) recompiles the execution sources in isolation. With counters alone all 306 pairs reproduce exactly. Bypassing just the call at line 409 reduces disagreements from 68 to **zero**. All 257 reference results stay fixed. In 16 of the 49 repeated-query controls both copies change together. A consistency check alone would miss this failure.

**Inference for repair.** Permit this lookup when every non-null key pair that would be compared is compatible. Fall back when that cannot be established. Check all keys, including later rows and mixed inputs. The general dictionary comparer also serves [row equality](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/MetaWeave/Script/Execution/RuntimeModels.cs#L183-L211). Changing it globally would alter a separate operation.

## 02 · The other model

[ImportSqlCodeBatch](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/MetaTransformScriptSqlService.cs#L68-L111) accepts a sequence. Compare a materialized array with the same sequence delivered on demand. On the way to its first element the iterator imports a view using a second service and a different empty model. No second thread is needed.

```csharp
IEnumerable<SqlCodeImportRequest> Items()
{
    new MetaTransformScriptSqlService().ImportSqlCodeBatch(inner,
        [new("CREATE VIEW dbo.d1 AS SELECT 91 AS Val;")]);
    yield return new("CREATE VIEW dbo.v1 AS SELECT 1 AS Val;");
}

// Run once per route, always with fresh models.
service.ImportSqlCodeBatch(outer, eager ? Items().ToArray() : Items());
```

[Import.cs](Import.cs) uses independent runs. The eager export creates `dbo.v1` with `SELECT 1`. The deferred export creates `dbo.d1` with `SELECT 1`, the inner view's name and the outer view's body. The object link refers to the very same `Identifier:2` instance held in the inner model. Both models have an identifier with that ID.

![T80 comparing eager and deferred imports. The selected outer view follows a rename in the inner model.](batch.png)

**The stronger witness** is [line 7](Import.tsv#L7). Give both views the same name, `dbo.v1`. The complete exported module records initially agree, including `DefinitionSql`. Change only the inner object's identifier to `renamed_v1`. The next outer export is `dbo.v1` in the eager run and `dbo.renamed_v1` in the deferred run. Neither a text comparison at return nor a check of identifier strings would detect the shared object.

1. The service constructs its builder before it asks the iterator for a request. The [builder constructors](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L11-L24) install an instance method into a [static AsyncLocal](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L180-L214). The nested constructor replaces the resolver in the same execution context.
2. On returning from the iterator, [GetRef](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.Statements.cs#L944-L960) resolves a row through the [current builder's index](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L61-L96). The [typed link](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Workspaces/MetaTransformScript/MetaTransformScript.meta.cs#L1948-L1953) can hold an object from the other model.
3. [Module identity](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/MetaTransformScriptSqlService.cs#L1334-L1352) reads that object directly. [ExportModuleDefinitions](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/MetaTransformScriptSqlService.cs#L249-L278) uses its value in the emitted SQL.

**Extent.** Four deferred runs contain a foreign object. In a fifth, the [smaller inner model](Import.tsv#L13) has no `Identifier:6`, the second item throws and the first remains. Interleaving after the last item, running the nested import through `Task.Run` and omitting it all agree with the baseline. Sequential import agrees in 13/13. Rejection and retry match the expected exported modules in 2/2.

The [product tests](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Tests/SqlServiceImportExportTests.cs#L9-L55) compare sequential and batch imports and specify rollback per item. The [converter inspected](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaConvert/SqlToTransformScript/SqlToTransformScriptConverter.cs#L61-L73) projects requests directly. I found no nested import there. The demonstrated defect concerns re-entry through the public enumerable API. No persisted workspace or SQL Server execution was tested. A repair should keep reference resolution with the owning builder and retain the equal-name test.

## 03 · When disagreement is intended

[GetRecordIndex](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/Meta/Operations/Language/InMemoryOperationTarget.cs#L268-L282) offered a cache experiment. [Index.cs](Index.cs) compared one `Apply` per operation with a single `Apply` retaining a target across operations. Both validate each step. After record rename, deletion and ID reuse, or entity rename, all 15 final readings agreed on entity, record order, IDs and exact title bytes. The values included empty text, a space, padded text, U+00C5 and U+0061 U+030A.

Inserting a record without its required title and filling it in the next step failed at step one under `Apply` and succeeded under `ApplyBatch`. [The two entry points](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/Meta/Operations/Language/InMemoryOperationTarget.cs#L27-L52) explicitly choose different [validation times](https://github.com/jimmy-zhao-tainio/meta/blob/fedb9d8950b00f5d51adf151071f1e2a300fabc1/Meta/Operations/Language/InMemoryOperationTarget.cs#L77-L120). Keep that visible difference as a control.

## Replay

Use sibling directories `GSI-T80vt`, `meta` at `fedb9d8950b00f5d51adf151071f1e2a300fabc1` and `meta-bi` at `5c5ffafa4653f597f67003a83276d5c5d05a05a1`. From the T80 root on Windows with Git and the .NET SDK (tested with 9.0.102, .NET 9 Desktop and the .NET 8 runtime), run the following in PowerShell.

```powershell
.\docs\sc-003\repeat.ps1
$bin = '.\out\sc003\build\bin\T80\release'
& "$bin\t80.exe" -NoLink -Run .\docs\sc-003\pairs.lisp
```

The script checks subject revisions and survey roots, builds into `out/sc003`, compares the four TSV files in order, runs the intervention, repeats the condition search and exercises the reader. A change to a recorded reading stops the replay for inspection. After a product repair the desired result is a changed record.

In [PAIR](pairs.lisp), the centre follows trial order. Both margins use the same positions for distinct outcomes in first-seen order. A bright stroke changes height between margins. The rings mark the selected endpoints. Left and Right select a family, Up and Down or the wheel select a trial, and Space finds the next difference. Click at the trial's height in the centre. The readout gives the file, physical line and both observations.

For the source view, open `& "$bin\t80.exe" -NoLink -Vi .\VI.md`. From that buffer run `:runtime vi-flow` followed by `:fork ../meta/MetaWeave/Script/Execution | 2 | 2`. Use Enter to compare lines 409 and 428. Return with `:corr`. From the original `VI.md` buffer run `:carry ../meta-bi/MetaTransform/Script/Sql` and select `ImportSqlCodeBatch`. The [manual](../../OBSERVATIONS.md#local-flow) describes both queries.

## Next investigation

[SC-004](../sc-004/README.md) measures the additional differences exposed by a second reading of these imports. The prospective test below remains open.

**Measure what an equal result can still do.** Take a fresh set of APIs accepting caller-supplied sequences. Freeze the selection before reading the implementations. Compare eager and deferred delivery while inserting one independent operation before, between or after items. For initially equal results, mutate just the independent model and repeat the original observation. Include a separate execution context and a no-op as controls. Count new differences exposed only by that final observation. This makes the equal-name case a prospective experiment on other code.
