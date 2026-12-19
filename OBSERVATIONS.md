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

Paths in Vi are relative to the current buffer directory. Arguments separated by `|` may contain spaces. Decisions and companions default to `.`. For coupling, anchor and scope are relative to the repository root.

| Mark | Reading |
| --- | --- |
| `+` | A direct match. A number gives the observed count. |
| `~` | A conditional site or an applicable catch candidate. |
| `.` | No aligned occurrence or no match in the examined scope. |
| `?` | Insufficient evidence. A trailing question mark marks a partial count. |
| `7/9` | Seven of the nine eligible commits touching the selected path also touched the companion. |

## Graph

### Decision plots

Each curve connects two examples of a repeated decision. The report retains up to three examples per group. Tab changes the plot without changing the selected pair or running the query again.

![Span, Bundle and Order showing the same pair of source locations in T80](docs/images/decision-plots.png)

| Plot | Reading |
| --- | --- |
| SPAN | Sites run from left to right in path and line order. Arcs above the centre join equal starting lines after trimming leading and trailing whitespace. Arcs below it join different starting lines. The comparison covers only the first line at each site. |
| BUNDLE | Sites follow the same order clockwise around the rim. Pairs in one file stay near the rim. Connections between directories bend toward the centre. |
| ORDER | The earlier site of each pair is on the left and the later site on the right. Each side follows source order from top to bottom. A crossing indicates a reversal of relative order between pairs. |
| DECISIONS | The general source graph includes links between sites that share names. |

### General source graph

The horizontal position of a point follows path and line order. A fingerprint of its line text determines its vertical position. Identical spellings share a height. Distance has no score. The picture contains the example sites in the current report. A bright line joins examples from the same finding. Fainter lines link examples with a common identifier spelling. In history, points are paths and faint links indicate common example commits. Several lines meeting at a point make it brighter.

A dense area is a starting point for inspection. The identifier comparison uses tokens on the physical line. It cannot resolve which declaration a name refers to. Each finding connects its first site to its other sites. For large name groups, up to 12 subsequent sites in source order are linked per point. Extra shared-name links stop at approximately 48,000 edges. The selected pair is drawn independently of gain.

| Control | Action |
| --- | --- |
| Pointer, click a row | Select a curve, a point or a finding. |
| Up, Down, `n`, `N` | Select the previous or next finding. |
| Left, Right | Cycle through evidence sites in that finding. |
| Tab | Change the plot for repeated decisions. In other reports, cycle through evidence sites. |
| Wheel over plot, drag, `0` | Magnify around the pointer, pan, fit. |
| `[`, `]`, `g` | Adjust gain in 3 dB steps or reset it. |
| Enter or double-click | Open the selected source line or pair in Vi after checking the exact lines. |
| `q`, Esc, `:corr` | Return to editing or recall the last graph or correlation. |
| `:table` | Show the last report in the original text instrument. |

The file and line shown in each source band refer to captured evidence. Context is read on demand for files up to 1 MiB. A changed line can still be inspected in the snapshot. Vi refuses a visit when the line on disk or in an open buffer no longer matches. Git history contains path and commit evidence only. A graph may contain fewer points than the report contains hits. Several hits can share a line. Source points use lines of at most 4,096 characters within a two-million-character capture budget. Check the table notes for scope and omissions.

The sample's `:decisions` query uses a minimum of five tokens and returns up to 200 groups. In a Vi Lisp evaluation, call `(vi-findings)` immediately after any of the six queries to use the graph. The request belongs to that evaluation and takes effect only after it succeeds.

Moving the caret while a standalone query runs leaves the graph request active. Press `q` to return to the new caret position. If you start editing, selecting text or entering a command, Vi keeps focus in the editor. `CORR READY` means the completed graph is available with `:corr`. Use `:corrstop` to discard it.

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

These functions are built in. The sample only supplies Vi commands, vocabulary and batch argument handling. Each function accepts `:limit` from 1 through 200, default 64. Use `(observation-table report)` to return a live instrument.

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

From the project directory, load `:runtime vi-observe` and run the following command.

```text
:coupling . | src/T80/Vi/ViDesk.cs | src/T80/Vi
```

The table opens on the largest difference. A is the file inside the scope directory. Each row is a file B outside it. Read both fractions before following a lead. For example, at T80 revision `d958911`, TerminalWindow.cs changed in 3/4 ViDesk edits and 2/3 other Vi edits. The difference is only +8.3 percentage points.

Up and Down select B. Space advances from the full paths to dated commits, oldest displayed first. Read `A + B` alongside `A only`, `B only` and `neither`. Backspace goes back. N shows the pinned revision, scope and exclusions. F6 returns to Vi.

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
