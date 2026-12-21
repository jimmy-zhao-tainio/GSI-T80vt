# Source observations

The instruments read saved C# files and Git history. Vi, the editor's Lisp image and the command-line runner use the same analysis routines. Each result includes the scope, the observations and their evidence. Source files are parsed without loading projects or running their builds.

## First reading

Start Vi in the T80 project directory. Load [vi-observe.lisp](samples/vi-observe.lisp) with `:runtime vi-observe`. Run `:decisions src`. Move the pointer over a curve. Its finding appears on the right, with the two source lines below. Enter opens the selected source. Use `:corr` to return.

For a small comparison, open `src/T80/Terminal/Shell.cs` and run `:steps ResizeWorker | WriteInput`. Both procedures consume a channel. The last three calls in the input writer complete the channel and cancel outstanding receipts. A resize has no individual receipt to settle.

| Vi command | Observation |
| --- | --- |
| `:steps A \| B [\| other.cs]` | Align calls in A with those in B in the current file or a second file. |
| `:publication [file]` | Align staging, publication, verification and release in CreateAsync and PublishAsync. |
| `:failures A` | Show the catch and finally regions around each call in A. |
| `:decisions [path]` | Group repeated decisions and predicates in a file or directory. |
| `:mentions left \| right \| Name \| Kind` | Count occurrences of each supplied term in both scopes. |
| `:boundaries service \| cli` | Compare selected operations across two or more scopes. |
| `:companions [repository]` | Compare current changes with paths that have changed together. |
| `:coupling repo \| anchor \| scope [\| revision]` | Compare external C# edits with and without the anchor in [the same scope](#change-across-a-boundary). |
| `:boundary repo \| selector [\| revision [\| commits]]` | Follow [uses of a declaration](#boundary-history) through committed source, including unchanged consumers. |

Paths in Vi are relative to the current buffer directory. Arguments separated by `|` may contain spaces. Decisions and companions default to `.`. For coupling, anchor and scope are relative to the repository root.

| Mark | Reading |
| --- | --- |
| `+` | A direct match. A number gives the observed count. |
| `~` | A conditional site or an applicable catch candidate. |
| `.` | No aligned occurrence or no match in the examined scope. |
| `?` | Insufficient evidence. A trailing question mark marks a partial count. |
| `7/9` | Seven of the nine eligible commits touching the selected path also touched the companion. |

## Inspecting a finding

### Repeated decisions

SPAN connects pairs of examples in each group, up to three sites per group. Sites run from left to right in path and line order. Arcs above the centre join equal starting lines after trimming leading and trailing whitespace. Arcs below it join different starting lines. This comparison covers only the first line at each site.

![Repeated decisions and the selected source pair in Vi](docs/images/decisions.png)

### Source evidence

STEPS, PUBLICATION, FAILURES, MENTIONS and BOUNDARIES show the findings across the window. Read a row across the named columns, then inspect the captured lines below it. Nearby lines in the same file share one excerpt. COMPANIONS lists the commits behind the selected count.

| Control | Action |
| --- | --- |
| Pointer, click a row | Select a SPAN arc or choose a finding from the list. |
| Up, Down, `n`, `N` | Select the previous or next finding. |
| Left, Right | Cycle through evidence sites in that finding. |
| Wheel over plot, drag, `0` | Magnify around the pointer, pan, fit. |
| `[`, `]`, `g` | Adjust plot gain in 3 dB steps or reset it. |
| Enter or double-click | Open the selected source line or pair in Vi after checking the exact lines. |
| `q`, Esc, `:corr` | Return to editing or recall the last reading. |
| `:table` | Show the last report in the original text instrument. |

The file and line shown in each source band refer to captured evidence. Context is read on demand for files up to 1 MiB. A changed line can still be inspected in the snapshot. Vi refuses a visit when the line on disk or in an open buffer no longer matches. Git history contains path and commit evidence only. Several hits on one line share a source location. Source points use lines of at most 4,096 characters within a two-million-character capture budget. Check the table notes for scope and omissions.

The sample's `:decisions` query uses a minimum of five tokens and returns up to 200 groups. In a Vi Lisp evaluation, call `(vi-findings)` immediately after a query to open its findings in Vi. The request belongs to that evaluation and takes effect only after it succeeds.

Moving the caret while a standalone query runs keeps the query active. Press `q` to return to the new caret position. If you start editing, selecting text or entering a command, Vi keeps focus in the editor. `CORR READY` means the reading is available with `:corr`. Use `:corrstop` to discard it.

## Text table

Up, Down, the wheel, Page Up, Page Down, Home and End select rows. Left and Right move across columns. Space pages through source evidence and Backspace goes back. N switches between observations and scope notes. Press F6 to return to Vi. The sample retains the report in `*observations*` and the selected row in `*point*`. A later evaluation can use either directly.

## Command-line operation

Run these commands from the T80 project directory. The working directory determines relative input paths. The script directory remains available as `*source-directory*`. Arguments following `--` are Lisp strings. Review scripts before execution. They run with the current account's permissions.

```powershell
$machine = '.\out\lisp\t80-lisp.exe'
$survey = '.\out\samples\vi-observe.lisp'
$src = '.\src\T80.Analysis'
& $machine --run $survey space -- steps "$src\Consumers.cs" Contracts Compare
& $machine --observe $survey -- decisions $src
& $machine --observe $survey -- failures "$src\Sources.cs" Parse
& $machine --observe $survey -- mentions "$src\History.cs" "$src\Consumers.cs" Count Partial
& $machine --observe $survey -- boundaries .\src\T80 .\src\T80.Lisp
& $machine --observe $survey -- companions . src/T80.Lisp/Program.cs
& $machine --observe $survey -- coupling . src/T80/Vi/ViDesk.cs src/T80/Vi
```

The sample takes an operation name followed by separate arguments. For steps and failures the first argument after the operation is the source file. For publication use `publication path` or just `path`. In batch mode a single path selects the publication recipe.

`--run` prints the logical display and accepts events. `--observe` emits one UTF-8 JSON object per line for each analysis call, in evaluation order. The record is the native report before any further Lisp transformation. The ordinary Lisp printer, panel contents and progress polling are excluded. Explicit `corr-page`, `corr-members` and `corr-inspect` calls each emit a record with `instrument` set to `correlator`, the `operation` and its `result`. References belong to the current process. Request all dependent pages and evidence in the same script. A script error or a run with no observations exits with status 2. Check the exit status even if earlier records have arrived.

```powershell
$report = & $machine --observe $survey -- boundaries .\src\T80 .\src\T80.Lisp |
    ConvertFrom-Json
if ($LASTEXITCODE) { throw 'Observation failed' }
$report.rows | ForEach-Object {
    [pscustomobject]@{ Operation = $_.label; Window = $_.cells[0].count; Worker = $_.cells[1].count }
}
```

## Lisp interface

These functions are built in. The sample only supplies Vi commands, vocabulary and batch argument handling. Each function accepts `:limit` from 1 through 200. The default is 64 unless specified. Use `(observation-table report)` to return a live instrument.

A report is a property list. The corresponding wire field uses the lowercase keyword name without its colon.

| Property | Meaning |
| --- | --- |
| `:instrument`, `:columns` | Operation name and column order. |
| `:rows`, `:total` | Returned observations and the count before limiting rows. |
| `:notes` | Scope, skipped inputs, ranking and interpretation. |
| Row `:label`, `:cells`, `:detail` | One observation, cells in column order and optional description. |
| Cell `:state`, `:sites`, `:detail` | State, evidence and optional description. States are `present`, `conditional`, `absent` and `unknown`. |
| Cell `:count`, `:denominator`, `:partial` | Numeric measurements where applicable and the coverage flag. |
| Site `:path`, `:line`, `:text`, `:context` | Path, physical one-based line, excerpt and surrounding condition or declaration. Line zero denotes repository evidence. Commit examples put the commit ID in context. |

```lisp
(let ((report (asymmetry "Publisher.cs" "Create" "Update"
                :steps '(("stage" "^Check[(]stage,")
                         ("publish" "^File[.](Move|Replace)[(]")
                         ("verify" "^Check[(]root,")))))
  (loop for row in (getf report :rows)
        when (some (lambda (cell) (equal (getf cell :state) "absent"))
                   (getf row :cells))
          collect row))
```

### Local flow

Load [vi-flow.lisp](samples/vi-flow.lisp) with `:runtime vi-flow`. From a file in the project root try `:fork src` or `:carry src`. Each accepts `path | minimum inputs | minimum depth`. The defaults are `. | 1 | 0`.

```lisp
(flow-cuts "." :at :fork :minimum 2 :depth 1 :limit 64)
(flow-cuts "." :at :carry)
```

**FORK** selects a direct `if (Read(key, out var item)) return item;` with no `else`. The returned local or parameter must be the same symbol as an `out` argument. The continuation covers subsequent statements in the block through the first direct return or throw. X shows the guard. Y shows a use of an input shared by the call and continuation.

**CARRY** selects a `foreach` whose source is a parameter named directly. X shows the enumeration. Y shows a use in its body of a local initialized earlier in the same block. Inspect what can happen while obtaining the next element.

A single input opens directly on the source. Its name and reference lines appear below the list. With multiple inputs, FORK opens a **Sankey** diagram. Each band joins a shared input to its references in the guard or continuation and ends at a physical source line. Width counts occurrences, including repeated uses on one line. Both regions can execute on the same invocation.

![FORK showing the shared inputs to ExecuteJoin, the guard and continuation and their source lines](docs/images/flow-sankey.png)

With multiple inputs, CARRY opens a **ribbon** chart. Read from left to right in source order. The bright column is the enumeration. Width counts remaining references, one strand per use. In this example the builder reaches the checkpoint, parser call and rollback. The parser reaches one call. A definite assignment ends the incoming value after the assigning statement in the loop body. Branches are shown together, including error paths. This is a static reading of one pass through the body.

![CARRY showing the parser and builder across the enumeration in ImportSqlCodeBatch](docs/images/flow-ribbon.png)

Point at a band to select its evidence. Press **v** to give the source the full width of the window. Press **v** again to restore the chart at the same selection, gain, zoom and pan. Enter visits the source pair. Use `:corr` to return.

`IN` counts distinct inputs. `DEPTH` gives the maximum number of nested loop bodies around a use inside the continuation or body. Headers add no depth for their own loop. The deepest examples come first, ties in source order. The first cell also records the early return or local declarations. Left and Right cycle through sites. Enter opens the selected pair. `:corr` recalls the reading.

The query uses Roslyn's `DataFlowsIn` and local symbol identity with a core library reference. It skips nested functions when locating uses. A use can refer to a later value of the same symbol. The results locate experiments and do not establish equivalent behavior or reachability. The report notes include input issues and failed regions. The report retains up to 12 inputs per row and 32 reference occurrences per input in each region. A partial count is marked with a question mark. `flow-cuts` defaults to 100 rows, and the sample requests 200.

```powershell
& $machine --observe .\samples\vi-flow.lisp -- fork .\src 1 0
& $machine --run .\samples\vi-flow.lisp -- chart 1 carry .\src
```

The optional `chart` argument takes a one-based finding number. It renders that finding through the [BI library](BI.md). Vi uses the same Lisp series for the left pane. In Lisp, `(sc-flow-series item instrument)` returns the chart kind, rows and columns. The inputs remain on the observation under `:inputs`.

### Paired results

Load `:runtime vi-flow` in Vi. From a file in the repository root, enter `:pair docs/sc-003/Weave.tsv`. The path is relative to the active buffer. PAIR reads a literal tab-separated header of `family`, `input`, `A` and `B`, followed by one trial per line. Vi accepts up to 2 MiB, 8,192 trials and 512 trials per family.

Each row at the top groups trials with the same ordered pair of results. Case, spaces and empty fields count. `N` gives the number of trials in the group. Read the marks from left to right in input order within the family. The lower list shows the inputs and their physical file lines.

Disagreements (`!`) precede agreements (`=`). Within each set, larger groups come first. In the `inner` family, 16 of 49 trials disagree. All 16 have the same pair of outcomes. Select that row and use `]` to step through the inputs that produced it.

| Control | Operation |
| --- | --- |
| Up, Down | Select a trial. Point at a mark or click an input to select it directly. |
| Tab, Shift+Tab | Move to the first trial in the next or previous group. |
| `[`, `]` | Visit the previous or next trial with the same A and B results. |
| **Space**, `n`, `N` | Visit the next difference, or the previous one with `N`. |
| Left, Right | Change family and select its first difference, or its first trial if all agree. |
| Wheel over summary or list | Step through groups or individual trials. |
| **Enter**, `:corr` | Visit the original TSV line and return to the selected trial. |

[SC-003](docs/sc-003/README.md) follows two such observations through paired executions. [SC-004](docs/sc-004/README.md) finds a difference that appears only on a second export. The [Lisp reader](docs/sc-003/pairs.lisp) accepts literal tab-separated `family`, `input`, `A` and `B` columns, with a header and up to 512 trials per family. Pass files after `--` in the headless runner. Supply `:project` to `pair-display` in Lisp to compare a selected part of each result. The readout retains the original strings.

### EXPECT

Enter `:runtime expect` in Vi. The [receiver inventory](samples/expect.lisp) contains two scans of 64 racks, each with 64 channels. The second scan runs in reverse. Each receiver is identified by its rack and channel.

Every sixteenth channel is scheduled for a 3 dB trim. The four vertical bands mark those channels. The ring selects rack 39, channel 32. It was record 2,464 on the first scan and 1,633 on the second.

![EXPECT. The selected receiver lies in the second band of scheduled adjustments.](docs/images/expect.png)

Press `v` to read the same comparison by property. Each column follows one property down the inventory. All 256 trims were permitted. The single bright line in REFERENCE marks a switch from EXTERNAL to INTERNAL on one of those receivers.

![EXPECT. The reference change and the permitted trim share row 2464.](docs/images/expect-properties.png)

Press `p` to inspect the two requirements on each scheduled receiver. All 256 trims reached 3 dB. Of the 256 reference inputs, 255 remained external.

Dim marks agree. Grey marks indicate permitted changes (`+`). White marks indicate unexpected changes (`!`). Where several records occupy one position, the brightest mark wins. BEFORE and AFTER show the original positions and values.

| Control | Operation |
| --- | --- |
| `v` | Switch between the coordinate field and the property columns |
| `p` | Switch between inventory and required final values |
| `,`, `.` | Select the previous or next property on this record |
| Tab, Shift+Tab | Cycle through records at the same coordinates |
| `n`, `N` | Visit the next or previous unexpected record |
| Right, Left | Visit the next or previous change, including permitted ones |
| Down, Up | Step through every identity |
| Point, click | Follow a mark or select a list entry |
| Wheel, drag, `0` | Magnify about the pointer, pan or fit |
| `[`, `]`, `g` | Lower, raise or reset gain |
| **Enter**, `:corr` | Open both records at the first differing line in Vi and return to the reading |

#### Supply a rule

Evaluate this buffer with **F5** in Vi. Receiver 32 may change its trim. Its reference must remain the same.

```lisp
(defparameter *check*
  (expect '((32 :reference :external :trim 0))
          '((32 :reference :internal :trim 3))
          :identity #'first
          :properties #'rest
          :permit-property (lambda (id property)
                             (and (= id 32) (eq property :trim)))))

(vi-expect *check*)
```

`expect` takes two lists or vectors. The `:identity` function returns one key per record and defaults to `identity`. Keys match by `equal`. The report follows the first inventory, then appends additions in second-inventory order. Duplicate identities on either side stop the comparison.

- `:properties` extracts a flat property list from each record. Property names match by `equal` and must be unique within the record. A missing property differs from a property whose value is `nil`.
- `:otherwise` compares the two values of a shared property and defaults to `equal`. Without a projection it compares whole records.
- `:permit-property` receives the identity and name of each changed, added or removed property on a matched record. A single unexpected property marks the record unexpected. The individual permissions remain visible.
- `:permit` receives the identity of an added or removed record. Without a projection it also handles changes to matched records. By default every change is unexpected.
- `:x` and `:y` each take the original record, or the new record for an addition. Supply both to lay out the field. Real numbers sort numerically. Other axes follow first occurrence. Positions are evenly spaced. With properties alone the instrument opens on the property columns. With neither, it places records in inventory order across successive rows.

`(expectation-summary *check*)` returns the record counts and, for a projection, separate `:property-counts`. `(unexpected-changes *check*)` returns the unexpected rows. Each entry in `(getf *check* :rows)` carries `:id`, `:status`, `:change`, `:before`, `:after`, `:before-index` and `:after-index`, plus `:properties`, `:x` and `:y` when supplied. Positions start at 1. A missing position distinguishes absence from a stored `nil`. The Lisp report retains references to the original values. Keep those values intact for later inspection.

`vi-expect` freezes the readings. Supply `:display` with a function from one record to a string to format the records opened with **Enter**. Display formatting and gain have no part in the comparison. Outside Vi, or when there are neither records nor requirements, `vi-expect` returns the counts.

#### Check the final state

A permitted edit can leave the wrong value behind. A no-op can leave every record unchanged. Use `:require` to check the second inventory independently of the change permissions.

```lisp
(defparameter *commission*
  (expect '((32 :trim 0) (33 :trim 0))
          '((32 :trim 0))
          :identity #'first :properties #'rest
          :permit-property (lambda (id key) (and (= id 32) (eq key :trim)))
          :permit-remove (lambda (id) (= id 33))
          :require '((:value 32 :trim 3)
                     (:absent 33))))

(vi-expect *commission*)
```

Receiver 33 was removed as requested. Receiver 32 still reads zero. There are no unexpected changes and one failed requirement. **Enter** opens the required and observed values side by side. Press `:corr` then **Enter** to return. Press `p` to switch between the inventory and the requirements. Each view retains its selection.

| Rule | Passes when |
| --- | --- |
| `(:value id key value)` | The property exists and its final value compares `equal` to the required value |
| `(:present id)`, `(:absent id)` | The record exists or is absent, respectively |
| `(:present id key)`, `(:absent id key)` | The record exists and the property is present or absent, respectively |

Property checks use the projection supplied to `:properties`. A present `nil` satisfies `(:value id key nil)`. A missing property does not. The `:otherwise` comparison applies only to changes. The `:permit-add` and `:permit-remove` predicates override `:permit` for their respective directions. Each receives the record identity.

`(expectation-summary *commission*)` includes `:required` and `:failed`. `(failed-postconditions *commission*)` returns the failures in declaration order. `(getf *commission* :postconditions)` includes all checks, with each rule, status, presence, observed value and position in the second inventory. Headless `--observe` emits the same checks under `postconditions`. A successful evaluation can report failed requirements.

#### Keep the inventory in memory

Run these commands from the repository root in PowerShell. The second call asks the [same Lisp image](LISP.md#keep-a-headless-image-warm) for the exceptional receiver.

```powershell
$machine = '.\out\lisp\t80-lisp.exe'
& $machine --session array --run .\samples\expect.lisp
& $machine --session array --eval '(unexpected-changes *receivers*)'
& $machine --session array --close
```

Use `--observe` in place of `--run` for a JSON record per comparison. Each row gives the printed Lisp identity, status, change, positions and printed before and after values. JSON `null` denotes a missing side. The status is `same`, `permitted` or `unexpected`. The change is `same`, `added`, `removed` or `changed`. When present, `projection` carries the axis positions and property readings. Each axis position has a one-based `index` and a printed `label`. Vi and observation output accept up to 65,536 identities, 262,144 property readings and 4,194,304 characters of evidence per comparison.

### Structural asymmetry

`(asymmetry file method other-method :against other-file :steps rules)` compares two methods. Omit `:against` for one file. Select by name, by a qualified suffix such as `Store.Write`, or by the method name's physical line as in `Store.Write:82`. Ambiguous selectors and files with syntax errors stop the comparison.

By default the comparison aligns calls with the same name. The ordered alignment preserves repeated calls, favors identical arguments and keeps catch and cleanup calls separate from ordinary calls. A gap may indicate reordering. The detail records differing arguments or surrounding conditions. The first site is the direct occurrence. Further sites may show a possible same-type or local helper declaration and its first eight calls. Helper matching uses spelling and leaves the direct alignment intact.

Supply up to 64 label and pattern pairs to name the steps of interest. Patterns use case-sensitive .NET non-backtracking regular expressions, up to 512 characters. The first matching rule labels the step. Calls are visited in order of closing parenthesis. Trivia between tokens becomes one space. Chained calls are examined separately. A rule absent on both sides still gets a row. Each method admits 2,048 selected calls and two million characters of invocation spans.

The [publication recipe](samples/vi-observe.lisp) distinguishes a read at `stagePath` from a read at `rootPath`, even when both use the same helper. A paired verification row establishes which calls appear. Inspect the helper and test the saved data to establish the behavior.

### Failure paths

```lisp
(failure-paths "Publisher.cs" "Update"
  :steps '(("write" "^Write") ("replace" "^File[.]Replace") ("verify" "^Check")))
```

Read each row as a possible failure at that call. The other columns describe enclosing catch and explicit finally regions, innermost first. Evidence includes source intervals, filters, assignments, calls, throws and returns. Each handler column retains up to 24 sites. A catch cannot catch its own failures. An executing finally is excluded from subsequent cleanup at that site. Implicit disposal, type matching, runtime reachability and success of cleanup require separate verification.

### Repeated decisions

```lisp
(duplicate-decisions "src" :minimum 8)
(duplicate-decisions "src"
  :concepts '(("past due" "[.] Due < today|today > .* [.] Deadline")))
```

The default groups predicates and complete decisions separately. Local and parameter spellings are numbered by first use. Member names, literal spellings, operators and reuse of a local remain visible. Longest repeated structures come first. With `:concepts`, the caller supplies the vocabulary. The first matching rule groups a predicate by name. Its input is the normalized tokens separated by spaces. For example, `x.Due < today` becomes `$1 . Due < today` when x is a parameter and today is a member. These groups are candidates for reviewing the same business decision across implementations.

The minimum is 8 tokens by default and 3 with concepts. Choose 3 through 256. At most 50,000 candidates are examined. Larger expressions and curtailed scans appear in the notes.

### Contract mentions and ownership boundaries

```lisp
(contract-mentions '("Model" "Reader" "Writer") '("Currency" "Scale" "Required"))
(boundaries '("old/Service" "old/Cli" "new/Service" "new/Cli")
  '(("Write files" "call:(^|[.])File[.]Write")
    ("Transactions" "call:[.](Commit|Rollback)$")
    ("Branching" "control:^(if|switch|when)$")))
```

Choose 2 through 16 scopes and 1 through 64 distinct terms or rules. Mentions use exact case-sensitive identifiers and decoded literals. Supply the terms from the owning model. A mention can be incidental. A generic consumer can support a property without spelling its name.

Boundary rules match written qualified names and control keywords. The optional prefix selects `call:`, `new:`, `set:`, `using:`, `declare:`, `ref:` or `control:`. A pattern has at most 256 characters. Compare counts across saved revisions in the same scope order. The operator supplies the ownership boundaries. A count alone does not establish a transfer of responsibility.

Both comparisons put present versus absent rows first and retain up to three source lines per cell. A scope containing unreadable or malformed inputs can establish a hit. It returns unknown for an unmatched term. An empty scope also returns unknown.

### Change propagation

```lisp
(change-propagation "." :commits 500 :support 3)
(change-propagation "." :changed '("src/Owner.cs" "tests/OwnerTests.cs") :support 2)
```

The default anchors are the staged, unstaged and untracked paths of the working tree. Supply repository-relative paths to test a proposed change set. Git runs locally with optional locks, lazy fetching and working-tree filters disabled. A path is compared with files changed in the same eligible commits. Companions outside the change set sort first, then shared count and proportion. Each pair includes up to three commit examples.

The window covers the latest 500 non-merge commits by default, up to 5,000. The minimum shared count defaults to three. Commits changing more than 50 paths and apparent roots of shallow histories are excluded. Renames count as deletion and addition. Each Git call has a 30-second deadline and a 16-million-character output bound. A companion may have been intentionally left unchanged.

## Change across a boundary

The [SC-002 calibration report](docs/sc-002/README.md) includes the measured histories, screenshots and a downloadable package for repeating the comparison.

From the project directory, load `:runtime vi-observe` and run the following command.

```text
:coupling . | src/T80/Vi/ViDesk.cs | src/T80/Vi
```

The history opens on the largest difference. A is the file inside the scope directory. Each row is a file B outside it. Read both fractions before following a lead. For example, at T80 revision `d958911`, TerminalWindow.cs changed in 3/4 ViDesk edits and 2/3 other Vi edits. The difference is only +8.3 percentage points.

Each column is one scope commit, oldest on the left. Blocks in the top row mark edits to A. In row B a bright dot marks a joint edit and a grey dot marks a change to B alone. A faint dot marks an eligible commit that left B untouched. A blank means a path was absent and `x` means eligibility was unknown.

![Five joint edits among the last seven scope commits in the Navigator history](docs/images/coupling.png)

In the [Navigator history](#calibration), the extractor changed with the navigator in five of eight eligible edits and in none of the other 22. All five joint edits fall in the last seven columns. Follow the columns down to see which other files changed in the same commits. To repeat the reading with Meta-BI beside T80, use the same revision as the boundary history below.

```text
:coupling ../meta-bi | MetaTransform/Script/Sql/TransformScriptNavigator.cs | MetaTransform | fbea67c0684518897e18e96a08a9f0cc14c3fce6
```

Up and Down select B. Left and Right select a commit. Point at a mark to read the paths, date, commit and subject. Space or Enter switches between the file rows and the commit log. Backspace returns to the rows. Press `n` for coverage, `q` to leave and `:corr` to return. Use `:table` for the Lisp table.

```lisp
(coupling "." "src/T80/Vi/ViDesk.cs" "src/T80/Vi"
          :revision "HEAD" :commits 500 :support 3 :limit 64 :offset 0
          :exclude-directories '("Build/" "Demos/" "vendor/")
          :exclude-suffixes '(".meta.cs" ".bindings.cs" ".g.cs" ".Generated.cs"))
```

The sample supplies the exclusions shown here. Direct Lisp calls default to empty exclusion lists. Paths use ordinal case and tests are included. Give a full commit ID as the optional final command argument to repeat a reading. The worker resolves HEAD once and ignores uncommitted changes. The same local Git limits apply as for companions.

The window contains up to 5,000 non-merge commits. Discard roots, shallow boundaries and commits touching over 50 distinct paths of any kind before filtering for C# files. Each remaining commit touching an included file inside the scope contributes one column, in reverse Git log order. A rename is a deletion and an addition. A column counts for B only when both paths existed in that commit's parent. A deletion counts. A creation, absence or unknown parent contributes to neither denominator.

The first fraction counts B edits among eligible commits touching A. The second counts B edits among the other eligible scope commits. Subtract the second rate from the first and multiply by 100 for the difference in percentage points. A zero denominator displays as `?/0` and leaves the difference unavailable. A measured zero has a positive denominator. A series of commits may be one coordinated edit. The reading establishes neither a dependency nor a likelihood of failure.

The support threshold applies to eligible B edits in both groups combined. Rows sort by decreasing difference, then decreasing joint count and ordinal path. Negative differences remain available, followed by unavailable readings. Page with `:offset` and `:limit` at the pinned revision. For a sensitivity check, `:family t` also counts touches of same-directory `Name.*.cs` siblings as touches of `Name.cs`. Eligibility still requires the main file. This groups names only.

| Report field | Reading |
| --- | --- |
| `:query`, `:coverage` | Resolved revision and filters, depth, exclusions, shallow history, window limit and candidate counts. |
| `:total`, `:field`, `:rows` | Supported count before paging, page paths in ordinal order and evidence rows in rank order. |
| `:timeline` | Full commit ID, committer date, parent ID, anchor touch and anchor presence per column. |
| Row `:eligible`, `:touched` | One mark per column. Eligibility uses `1`, `0` or `?` for eligible, absent or unknown. Touches use `1` or `0` even for excluded opportunities. |
| Row `:cells`, `:difference-pp` | Counts and denominators in the first two cells. The third displays the difference. The numeric value is unrounded or null when unavailable. |

## Boundary history

Which callers adopted an operation, which kept using it and which changed their expressions? Load `:runtime vi-observe` in a scratch buffer at the T80 repository root. Start with a single member.

```text
:boundary . | src/T80/Vi/Rope.cs#Rope.Replace | HEAD | 4
```

The repository is relative to the current buffer directory. Give a repository-relative C# path. The default revision is HEAD, pinned once. A full commit ID repeats a reading. The last argument selects 1 through 128 non-merge commits, default 12. Start with a small window for a large repository. Ctrl+G interrupts the worker.

| Selector | Evidence |
| --- | --- |
| `src/T80/Vi/Rope.cs` | Named types and members declared in that file. |
| `src/T80/Vi/Rope.cs#Rope` | Type references and member uses across all parts of the named type. |
| `src/T80/Vi/Rope.cs#Rope.Replace` | Uses of the named member, with overloads identified separately. |
| `path.cs#M:Namespace.Type.Read(System.Int32)` | An exact C# documentation ID copied from a report. |

Use the qualified type name if more than one namespace declares the same short name. To examine references in the other direction, select a declaration in the consumer.

### Reading the field

Each column is a commit, oldest displayed first. A long upper tick means the anchor or a declaration file was edited. Within each consumer file and project, a horizontal lane groups uses by caller name, target project and target symbol. Press `f` or `s` to change the display. Both use the same reading, lane order, selected use, revision, zoom and gain.

**FIELD** aligns the marks down the middle of each column. Read a band from left to right. Its left half records a use in the parent and its right half records a use in the child. A new use starts at the middle. A removed use ends there. A rebound marks the new target on the right. An unresolved comparison gets a cross without a band. Several uses can share a lane. A continuous band establishes presence at the sampled revisions. Check the marks and source to see whether individual expressions changed. Adjacent columns can skip intervening commits.

**SPECTRUM** opens by default. Within each column, marks run from the beginning of the consumer file on the left to its end on the right. A removed use takes its position from the parent. Look for changes concentrated in one part of a file. Relative positions can shift when the file grows. A faint band under retained and changed expressions shows where the relationship continues. Its brightness is capped at 10 of 255 as gain increases.

The right side lists consumers. The sign and count give the number of witnesses in the displayed state. The selected row follows its current witness. The two numbers below the subject count resolved uses before and after the edit. `UNTOUCHED` refers to the consumer file. `DECL CHANGED` refers to the token sequence of the selected declaration. A type declaration includes its body.

| Mark | Reading |
| --- | --- |
| `+` | Added use. A cross has a trace on the later side. |
| `-` | Removed use. An open diamond has a trace on the earlier side. |
| `~` | Changed expression for the same target. Filled diamond. |
| `!` | The same expression resolved to a different target. Paired strokes. |
| `=` | Retained expression. Its trace brightens if the file or declaration changed. |
| `?` | Unresolved evidence or unavailable comparison. A diagonal cross marks an uncertain site. |
| `.` | No matching site in the projection. |

At small scales the brightest sample survives overlapping marks. The counts and keyboard navigation retain the individual observations. Gain affects the field only.

| Control | Action |
| --- | --- |
| `f`, `s` | Select FIELD or SPECTRUM. |
| Pointer, click a row | Select a site or a consumer in the current commit. |
| Left, Right | Move one commit. |
| Up, Down, Page Up, Page Down | Move between consumers. |
| `n`, `N` | Next or previous non-retained observation in time order. |
| `.`, `,` | Next or previous witness at this consumer and commit, including retained uses. |
| Space | Alternate the parent and child when both sites exist. The status shows OLD or NEW and the source revision. |
| `d` | Advance among declaration locations of a partial type. |
| Wheel, drag, `+`, `-`, `0` | Zoom at the pointer, pan, zoom at the selection or fit. |
| `[`, `]`, `g` | Lower, raise or reset gain. |
| Enter, double-click | Open the use and its declaration at the displayed revision. An unresolved site can have only one side. |
| `q`, Esc, `:corr` | Leave the field or recall it at the same selection. |

X is the expression and Y its declaration. Historical buffers have a revision suffix and no working file attached. They contain the complete captured source. Edit them as scratch buffers and supply an explicit path to save a copy.

### Calibration

With [Meta-BI](https://github.com/jimmy-zhao-tainio/meta-bi) beside the T80 root, examine the pivot change from the [SC-002 history](docs/sc-002/README.md).

```text
:boundary ../meta-bi | MetaTransform/Script/Sql/TransformScriptNavigator.cs#TransformScriptNavigator | fbea67c0684518897e18e96a08a9f0cc14c3fce6 | 10
```

In FIELD, follow the top band across the nine displayed commits. All 14 uses in `BusinessRuleSql.cs` are retained at each comparison. In the third row, `OutputKeys.cs` gains three uses at `b84272ca` and retains them in each of the six subsequent comparisons.

![FIELD showing the Navigator history with the extractor selected](docs/images/boundary-field.png)

Press `s` with the same selection. In the last column, the extractor has 19 additions. SPECTRUM separates the 14 at lines 26 through 112 from the five at lines 301 through 307. The latter occupy a single join, pivot and unpivot handling sequence. Use `.` and `,` to inspect the individual calls.

![SPECTRUM with the same extractor call selected on line 303](docs/images/boundary.png)

For a focused reading, append `.TryGetPivotedTableReference` to the type and set the depth to 1. The extractor adds a call on line 303. The binding dispatcher keeps its call on line 44. Both bind to the member in `TransformScriptNavigator.TableReferences.cs`, line 90. Its implementation changes. Select the dispatcher and press Space to compare the two revisions.

Repeat with `.TryGetPivotedTableReferenceSourceTableReference`. The extractor adds the call on line 304. The existing call in `TransformBindingSession.TableReferences.PivotUnpivot.cs`, line 14, remains in place. Both binding files are untouched in this commit.

### SEMANTIC

In the [calibration](#calibration) above, keep the full Navigator type selected. In the last column choose the extractor in row 7. Select line 301 with `.` or `,`. From line 303, one press of `,` reaches 301. Enter these commands on the display.

```text
:runtime vi-semantic
:semantic
```

Two traces converge on the selected call. Press **Page Down**. X shows `TryGetWrappedTable` at line 301. Y moves from `ScanTableReference` at 453 to `VisitTable` at 586 in the parent revision. **Enter** opens the two revisions at the selected columns. Both buffers come from the original reading. Type `:corr` to return.

![SEMANTIC with the second earlier use selected. The two calls at 453 and 586 converge at 301.](docs/images/semantic.png)

The centre lists additions in report order. Left endpoints follow line positions in the parent file. A dot joins equal compiler symbol IDs in the same provider project. A ring marks a qualified name match alone. A diamond marks a name unseen in the parent file. Curves on the right lead to retained uses in untouched files, ordered by file and source position. A gap separates files. The number at the right of each finding counts these links.

| Control | Operation |
| --- | --- |
| Up, Down, wheel, `j`, `k` | Select an addition. Home and End reach the first and last. |
| Space | Isolate the caller or restore the previous set. |
| Page Up, Page Down | Select an earlier use for Y. |
| Left, Right | Select an untouched caller for Y. Tab exchanges the two kinds of evidence. |
| Pointer | Follow a trace or select a row. Double-click to open the pair. |
| `[`, `]`, `g` | Adjust gain in 3 dB steps or reset it. |
| `q`, Esc, `f`, `s` | Return to history at the selected site. `f` selects FIELD and `s` selects SPECTRUM. |

With line 301 selected, press Space. The five calls in this helper include four pivot and unpivot lookups. Keep the calls with no retained match in an untouched file.

```text
:eval (sc-pipe (sc-keep #'sc-unmatched))
```

Only 301 remains. Enter the following separately to restore all 19 additions, then require a changed declaration for each link on the right. The 45 links across 11 files reduce to four across two files.

```text
:eval (sc-replay)
:eval (sc-pipe (sc-link :peers #'sc-target #'sc-changed))
```

#### Reading a selection from Lisp

[vi-semantic.lisp](samples/vi-semantic.lisp) supplies the matching rules. `(sc-current)` returns the current `:selection`, `:site`, `:prior`, `:peer` and `:reading`. Use `(sc-visit)` or `(sc-visit :peer)` to open a pair. `sc-pipe` applies a rule to the selection while retaining the whole comparison for lookups. `sc-replay` runs the current definition of `sc-question` against that comparison.

| Vi Lisp | Result |
| --- | --- |
| `(vi-boundary-reading)` | Selected column, file, project, site numbers, opaque `:ref` and a single-column report under `:reading`. The original site indices are preserved. Slots outside this column are NIL. |
| `(vi-boundary-cursor)` | Selection and endpoint numbers alone. Site zero is valid. |
| `(vi-boundary-map reading rows selected)` | Display Lisp-supplied rows of `(after-site name-only-p before-sites peer-sites)` and select the specified after-site. |
| `(vi-boundary-visit reading x y)` | Open X from the commit and Y from the parent. Set `:x-side` or `:y-side` to `:before` or `:after` to change the revision of either endpoint. |

Pass the outer result of `vi-boundary-reading` as `reading`. The reference identifies the captured report and column. Vi rejects references from another reading and indices outside the requested side. The original source stays in Vi.

For a separate headless reading, supply a repository, selector, consumer path and revision. The standalone Lisp scope accepts the same selection keys.

```powershell
.\out\lisp\t80-lisp.exe --run .\out\samples\vi-semantic.lisp end up up up up space pagedown -- ..\meta-bi 'MetaTransform/Script/Sql/TransformScriptNavigator.cs#TransformScriptNavigator' 'MetaDataQuality/Core/MetaDataQualityCandidateDiscoveryService.TransformScriptExtraction.cs' fbea67c0684518897e18e96a08a9f0cc14c3fce6
```

### Lisp and command line

```lisp
(boundary "." "src/T80/Vi/Rope.cs#Rope.Replace" :revision "HEAD" :commits 4)
```

In Vi, call `(vi-findings)` in the same evaluation to display the result. In batch mode the sample's `--run` prints a summary. Use `--observe` for the whole report.

```powershell
& $machine --observe $survey -- boundary . 'src/T80/Vi/Rope.cs#Rope.Replace' HEAD 4
```

The report contains `:timeline`, `:rows`, `:sites` and `:diagnostics`. Each row identifies a consumer file and project. Cells correspond to timeline columns. A change's zero-based `:before` and `:after` indices address the shared sites array. Null means no site on that side. The earlier site belongs to the actual parent of the selected commit. Site records include the consumer location, caller, expression, target documentation ID, declaring project, declaration locations and any binding diagnostic. Lines and UTF-16 columns are one-based. Blob IDs refer to the unmodified Git input.

### Interpretation and scope

The worker reads local Git objects. It skips roots, shallow boundaries and changes touching more than 50 distinct paths. The report retains the counts. It inspects all selected commits, including commits without a provider edit. Both snapshots include unchanged files and generated C# sources committed to the repository. Renames appear as removal and addition.

Use UTF-8 regular files. Each snapshot permits 12,000 C# and project files, 8 MiB per file and 80 MiB combined. Limits are 25,000 uses per snapshot, 40,000 distinct sites and 100,000 comparisons per report. Vi captures up to 12 MiB of compressed source. The diagnostics list retains up to 512 distinct issues.

Roslyn binds explicit C# names within a static source projection. The nearest project supplies default files. The reader also handles literal project references, linked files, recursive C# directory patterns and common implicit imports. Loose sources share a compilation. The projection uses the worker's framework assemblies and default preprocessor symbols. No checkout, restore, project evaluation, generator execution or build occurs. Packages, custom targets, configuration-specific inputs and arbitrary MSBuild expressions can affect a real build. `PARTIAL` counts distinct reported issues across the two snapshots. Inspect diagnostics before interpreting an empty region. Internal references within the selected type are omitted.

The comparison matches identical expressions by caller and target, then unique unchanged expressions across caller signature edits. It also checks for changed binding of identical tokens and unique edits within a caller. Several ambiguous edits can appear as separate losses and additions. A resolved site establishes a direct binding under the stated inputs. Neither a retained use nor a changed use establishes runtime compatibility, breakage or developer intent.

## Full correlation pass

```powershell
& $machine --observe .\out\samples\disagreement.lisp -- .\src
& $machine --observe .\out\samples\disagreement.lisp -- .\src .\tests
```

[disagreement.lisp](samples/disagreement.lisp) scores every eligible pair using the SC-001 function and a minimum of 0.70. Independent workers visit whole diagonals. The correlator groups all retained pairs together before ranking. One tree excludes the self-diagonal and its mirror. Two distinct paths compare the complete rectangle.

```lisp
(let ((ref (corr-search "." :exhaustive 4 :minimum 0.95d0)))
  (corr-wait ref :seconds 600)
  (let* ((page (corr-page ref :count 5))
         (first-family (first (getf page :families))))
    (when first-family
      (corr-members (getf first-family :ref))
      (corr-inspect (getf first-family :representative)))))
```

`:exhaustive t` uses up to eight workers. An integer selects 1 through 16. The default retains the [ordinary search budget](VI.md#ranking-and-coverage). An exhaustive pass fails if more than 1,048,576 pairs qualify. Increase the minimum or narrow the input. Check coverage and skipped inputs separately. `corr-wait` returns the complete status or signals a condition on failure, cancellation, expiry or timeout. The default wait is 600 seconds. A timeout leaves the search available in the running image. In Vi, `corr-status` allows other Lisp commands to run between polls.

## Input scope

The C# instruments use Roslyn syntax trees. They do not execute the examined source, bind symbols, resolve project-specific preprocessor definitions or model all control flow. Deferred bodies and implicit calls are outside the procedure alignment. Use UTF-8 or BOM-marked UTF-16 or UTF-32. Tree traversal reads `.cs` files in ordinal order and skips links and common version-control, dependency and output directories. Limits per scope are 32,768 files, 64 directory levels, 128 MiB of input and 8 MiB per file. The [correlation index](VI.md#scope) has its own file selection rules.
