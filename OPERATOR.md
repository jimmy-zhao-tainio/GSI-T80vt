# Type 80 operator manual

For two-way access to an existing terminal from an agent or another local program, see [the shell link manual](LINK.md).

For programmable instruments, structural editing, evaluation, live changes and the command-line Lisp runner, see the [Common Lisp operator manual](LISP.md). The [warning-time application](samples/warning.lisp) works directly with the observations described here.

The workspace stores ordered measurements and the results of numerical tests called watches. PowerShell and the terminal display read the same `.gsi` file.

## Prepare the sample workspace

After [building the terminal](README.md#build-and-test), run these commands from the repository root. Choose a fresh directory for each verification run.

```powershell
dotnet publish src/Dml/Dml.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o out
.\tools\Qualification\Verify.ps1 -WorkDirectory .\out\trial
Copy-Item .\out\trial\qualification.gsi .\out\qualification.gsi
```

## Pick up the investigation

Run these commands from the repository root with the sample workspace. For a separate run, use `.\tools\Qualification\Verify.ps1` and set `$f` to the path printed at the end.

```powershell
$f = '.\out\qualification.gsi'
$d = '.\out\dml.exe'
& $d resume $f tight 1
& $d why $f 'tight@1/slow/q00506'
& $d why $f 'tight@2/slow/q00506'
& $d why $f 'main@2/slow/q00506'
& $d compare $f main@2 tight@2 slow
.\out\t80.exe -Open $f 'tight@2/slow/q00506'
```

The first two readings above the proposed limit occurred at steps 58 and 59. Delivery 1 ended there. The rule required three consecutive readings. A new process delivered step 60 and confirmed the condition. Under the original rule the first confirmation was at 68. Both old and new addresses still work.

At a Type 80 PowerShell prompt you can put a result in the transcript or open it for inspection. Use the same `$f` assignment in that shell, or `$f = '.\qualification.gsi'` if you started in `out`.

```powershell
view $f -At 'tight@1/slow/q00506'
inspect $f -At 'tight@2/slow/q00506'
```

The display takes a snapshot when opened. Solid cells indicate confirmation, dots indicate no confirmation in the observed interval, and hollow cells indicate gaps in the observations with no confirmed event. The histogram shows first confirmation steps, or last recorded steps if there are no confirmations for this watch. In narrow windows the map can span pages. The counts cover the entire population.

| While focused | Action |
| --- | --- |
| Click, arrows, wheel | Select a subject. Click the watch table to select a watch. |
| W or Shift+W | Cycle watches |
| B | Switch to the next branch that covers this revision. Keep the subject and the watch if it exists. |
| D | Inspect the rule and readings, or return to the map |
| F5 | Read the latest available revision of the selected branch |
| Ctrl+C | Copy the selected address within this workspace |
| R | Select the first subject and watch |
| Enter | Switch between the transcript and inspection |
| Q or Esc | Return to PowerShell and scroll the caret into view |

## Ask a different question

How many recorded backlogs gave us enough time to intervene? The [PowerShell calculation](tools/Qualification/LeadTime.ps1) reads the published CLI's paginated findings, joins by exact subject ID and returns ordinary objects. It uses no private database access. Run from the repository root.

```powershell
$lead = '.\tools\Qualification\LeadTime.ps1'
& $lead $f -MinimumLead 5 | Format-Table
& $lead $f -MinimumLead 7 | Format-Table
$pair = & $lead $f -Cases | Where-Object Subject -CEQ 'q00056'
$pair | Format-Table
$pair | ForEach-Object { & $d why $f $_.Warning }
& $d why $f $pair[0].Outcome
```

The interval is `first backlog onset - first warning confirmation`, measured in steps. On q00056, the backlog began at 21. Main warned at 23 and tight at 15. The first outcome per subject supplies the denominator. `-Cases` returns one object per observed outcome per branch. `Unpaired` counts warnings with no confirmed outcome through this revision. Missing data can obscure either event. No intervention took place.

The script accepts `-Branch`, `-Revision`, `-WarningWatch`, `-OutcomeWatch` and `-DmlExe`. Use the same outcome definition on both branches to compare a common population.

## Leave another operator a choice

In a fresh qualification workspace, note 1 asks about q00506. Try a third policy and answer at the same subject. This adds a branch and a note to the specified file. Use a new branch name on subsequent runs.

```powershell
& $d tune $f main middle slow factor 1.15
& $d compare $f main@2 middle@2 slow
& $d why $f 'middle@2/slow/q00506'
& $d reply $f 1 middle@2 'Try this threshold against the same observations.'
& $d notes $f
```

Each branch replays all committed observations once and then follows new deliveries. Its definition is immutable. A result on a revision preceding creation is a retrospective calculation. `history` reports when each branch was actually created. `freeze` permanently stops a live alternative at the expected input head. To start another variation use `fork` or `tune`. Freezing never deletes evidence.

## Supply observations

See [qualification.dml](samples/qualification.dml) for the complete program used here. Use UTF-8 XML up to 64 KiB, a `dml` root with `version="1"` and `name`, 1 to 16 ordered `signal` declarations with names and units, then 1 to 16 `watch` declarations. Identifiers start with an ASCII letter, then letters, digits, underscore or hyphen, up to 48 characters total. Use exact declared names when addressing results.

A watch tests `left OP (factor * right + offset)` in the same units. Factor defaults to 1 and offset to 0. Without `right`, specify just the constant `offset`. Operators are `gt ge lt le eq ne`. `consecutive` defaults to 1 and accepts up to 1,000,000 steps. Values are finite binary64 numbers. Comparisons use the computed value directly. The document cannot execute shell commands.

A delivery is a UTF-8 tab-separated file. The exact header is `subject`, `step`, then all signal names in declaration order. Use tabs between fields. The following example matches the sample definition.

```text
subject	step	duration	reference	pending
q00506	57	102	100	17
q00506	58	124	100	20
q00506	59	124	100	23
```

- A subject or delivery label contains 1 to 128 ASCII letters, digits, dots, slashes, underscores or hyphens. Labels are unique per workspace. Subjects are case-sensitive.
- Steps are nonnegative signed 64-bit integers, strictly increasing per subject across all deliveries. Different subjects may interleave. A skipped step breaks every pending streak on that subject.
- `?` marks an unknown value and breaks only streaks using that input. A confirmed result remains recorded. The coverage indicator is conservative. Any gap or row with an unknown value in a subject's observed history marks unconfirmed watches partial, even when another signal was missing. There is no inferred coverage before the first or after the last sample, or for subjects never seen.
- A delivery commits samples, coverage, first confirmations, unfinished streaks and receipt together. Failure on any live branch rolls the delivery back. Inspect `history` before retrying an interrupted write. Use an expected head to detect stale producers.
- The receipt hashes UTF-8 text including the header and a single LF after each line. The row count excludes the header. With a file, EOF ends the delivery unless you supply the expected count and SHA-256. With `-` for stdin, expected head, rows and digest are mandatory.

## Command reference

```text
dml create FILE PROGRAM.dml
dml append FILE LABEL TSV [EXPECTED_HEAD [ROWS SHA256]]
dml brief FILE [BRANCH[@REV]]
dml resume FILE [REF [AFTER_REV [AFTER_NOTE]]]
dml describe FILE [BRANCH]
dml history FILE
dml changes FILE REF AFTER_REV [LIMIT [REV:SUBJECT:WATCH]]
dml wait FILE BRANCH AFTER_REV SECONDS [WATCH]
dml why FILE REF/WATCH/SUBJECT
dml trace FILE REF SUBJECT START_STEP [LIMIT]
dml fork FILE PARENT NAME PROGRAM.dml
dml tune FILE PARENT NAME WATCH factor|offset|consecutive VALUE
dml compare FILE LEFT_REF RIGHT_REF WATCH [LIMIT]
dml freeze FILE BRANCH EXPECTED_HEAD
dml point FILE REF/WATCH/SUBJECT "question"
dml reply FILE NOTE REF "answer"
dml notes FILE [AFTER_NOTE]
```

- `REF` is a branch name or `branch@revision`. Revisions count committed deliveries, starting at 0. A bare name resolves at read time. Keep the workspace ID and fixed reference together. `describe` returns normalized XML. `history` returns branch ancestry, definition hashes and receipts.
- `brief` counts partial subjects inside the unconfirmed total. The map shows them separately. `resume` adds up to three new first confirmations and up to three notes, with continuation positions. Notes have their own workspace-wide sequence independent of branch and input revision. A reply retains the parent watch and subject.
- `changes` returns first confirmations after the supplied revision through the selected revision, ordered by delivery, subject and watch. Reuse the returned **fixed** revision, the same lower bound and the last cursor until `next` is `-`. The default limit is 10, maximum 9,999. `wait` polls for one matching confirmation after a revision. It never advances the input. A timeout only establishes what was observed through the reported revision.
- `why` shows up to 25 readings around first confirmation, or recent readings if unconfirmed. `trace` reads samples from the specified step inclusive, default 32 and maximum 10,000 rows. `compare` requires matching input revisions and reports counts plus up to three examples per difference by default. A fork must keep the original ordered signal names and units.
- The CLI emits UTF-8 tab-separated records with invariant numbers. Exit 0 means success, 2 signals an input or workspace error, and 3 means `wait` returned without a match.

## Reproduce the qualification

Run `.\tools\Qualification\Verify.ps1` after publishing. It retains a new temporary directory containing the generator output, expected values and workspace. Supply `-WorkDirectory` to choose a new directory. The generator derives the expected results directly from the synthetic cohort schedule. The script reopens the file in separate processes, checks both revisions, compares policies, revisits the pinned question, verifies the source readings and replies, and checks both intervention intervals.

This is a local, single-writer SQLite workspace in WAL mode. Keep associated files together and close writers before taking a clean, checkpointed copy. Protect the file as you would the original data. Notes and hashes provide a working record without access control or tamper protection. No background collector runs between appends. Closing Type 80 ends its shell job. An independent producer can still append to the workspace.
