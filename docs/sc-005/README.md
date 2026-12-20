# SC-005 · The empty batch

**A second import of zero items could prevent a valid import into a separate model.** The earliest failure occurred inside `GetEnumerator`, before the first request was fetched. The local SC-003 repair also removed this behavior in the tested schedules.

## Prediction

[SC-004](../sc-004/README.md) needed another view and a subsequent rename to expose two instances of shared ownership. Could we remove the second view altogether?

[CARRY, row 28](../sc-003/Sites.tsv#L28) puts the [builder construction before the request loop](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/MetaTransformScriptSqlService.cs#L67-L108). The [constructor installs a resolver](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L11-L24) in a [static AsyncLocal slot read during node resolution](https://github.com/jimmy-zhao-tainio/meta-bi/blob/5c5ffafa4653f597f67003a83276d5c5d05a05a1/MetaTransform/Script/Sql/Parsing/MetaTransformScriptSqlModelBuilder.cs#L179-L214). Calling the same method with an empty batch still constructs a builder. An empty model should therefore be sufficient to disturb resolution if the call runs between installation and use in the same execution context.

[Grossman et al.](https://arxiv.org/abs/1801.04032) ask whether a callback execution admits an equivalent execution without the callback. Here the narrower test moves one operation across an enumeration boundary and checks a specific public observation. The source inspection and prediction were manual. T80 located the loop and compared the trials.

## Observation

[Probe.cs](Probe.cs) delivers one identical request for `dbo.v1` in every run. Each hook fires once. Both services and models are distinct. At each position the second service is either constructed alone, asked to import an empty array inline, or asked to import it in a separate task that finishes before the outer operation continues.

| Empty call inline | [Original](Original.tsv) | [Local repair](Repair.tsv) |
| --- | --- | --- |
| Before the outer call | Same | Same |
| GetEnumerator | Exception | Same |
| MoveNext returning true | Exception | Same |
| Current | Exception | Same |
| MoveNext returning false | Same | Same |
| Dispose | Same | Same |
| After return, before export | Same | Same |

All 14 controls on each build agreed with its baseline. “Same” requires equality of the complete exported module records. The three exceptions reported `Could not resolve 'Identifier' row 'Identifier:3'.` The outer model had zero script rows after rollback. The second model remained empty of scripts and identifiers.

**The shortest useful comparison is [line 12](Original.tsv#L12) against [line 15](Original.tsv#L15).** Move the empty call from reading the first item to asking for the next. The import recovers. Lines 11 and 13 hold the point fixed and vary the intervention.

## What to remember

Rerunning CARRY over the two SQL source trees gave seven identical finding rows after reducing file paths to basenames. Each scan covered 57 files with zero reported input issues or failed flow analyses. The local lifetime observations survived a change to the builder's ownership mechanism. The earlier behavioral conclusion did not.

Retain the two schedules and their observation procedure. If the builder or resolver changes, replay them even when the calling method and every local finding are unchanged. A useful next trial would select a new API by CARRY before inspecting its implementation, then try the empty call at the same two positions. This calibration against a known ownership defect gives no discovery rate.

## Replay

From the T80 root, read the 42 recorded trials with the installed Lisp worker.

```powershell
.\out\lisp\t80-lisp.exe --run .\docs\sc-005\pulse.lisp
```

[The Lisp program](pulse.lisp) uses EXPECT to check the phase, action, result, script count and number of empty calls. It reports the adjacent changes at lines 3/6 and 12/15 in the original, none in the repair. With a named session, `(unexpected-changes (first *sc5*))` retrieves the three original readings. Pass a TSV path after `--` to check a fresh run.

[Probe.csproj](Probe.csproj) is an optional project entry point for an existing Meta-BI tree, defaulting to the sibling checkout. The recorded runs used the .NET 9.0.102 SDK compiler against .NET 8 references and cached SC-003 dependencies, compiling the probe directly with the 57 SQL sources and the generated model. Probe process times were 324 ms and 245 ms on one repeat, excluding compilation. No database or workspace writes were involved.

The original was Meta-BI `5c5ffaf`. The repaired source was the uncommitted builder repair on `b23077e`. To identify those inputs, hash each repository-relative path in ordinal order with forward slashes, a zero byte, the file bytes with CRLF normalized to LF, and a zero byte, as a single SHA-256 stream.

| Source set | Digest |
| --- | --- |
| Original | `23deec53ca3ed59b224c4691647e930554a0a6e021a9a75bb5cd8d9270cfa978` |
| Local repair | `0d490decdcf5d8b4093cbc7453a66fc03e4be53dfcd5db629117871f7eca6494` |
