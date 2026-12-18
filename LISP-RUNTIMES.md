# Choosing a Lisp for the Type 80

We chose [DotCL.Runtime 0.1.38](https://www.nuget.org/packages/DotCL.Runtime/0.1.38). It gave us Common Lisp, fast interactive evaluation, live changes to named functions and a way to interrupt a running Lisp loop. It had the largest deployment. ClojureCLR merits another look if cached callback throughput becomes the priority.

## Local measurements

Windows .NET 9 Release probes measured runtime calls inside each console process. Output sizes include the framework-dependent harness and packaged assets. Terminal startup, communication and drawing are separate costs. The probes used different startup endpoints and callback workloads.

| Runtime | First use in a fresh process | Warm arithmetic, median per expression | Output size |
| --- | --- | --- | --- |
| DotCL | 558 ms through first addition, median of 5 | 101 µs, 100 `EvalString` calls | 18,434,353 bytes, 121 files |
| [ClojureCLR 1.12.6](https://www.nuget.org/packages/Clojure/1.12.6) | 5.80–6.84 s through first Var lookup, 4 runs | 3.13 ms, 100 `load-string` calls | 4,604,965 bytes |
| [IronScheme 1.1.650-beta](https://www.nuget.org/packages/IronScheme/1.1.650-beta) | 412–423 ms through first addition, 3 runs | 2.83 ms, 200 `Eval` calls | 5,269,353 bytes, 469 files |

Fresh processes can benefit from the OS file cache. Earlier first runs took 1.69 s for DotCL initialization and 571 ms for IronScheme's first addition. With files cached, DotCL's `EnsureCore` plus the throwing debugger hook took 480 ms median, included in the 558 ms above. After collection the managed heap was 9.6 MiB and the working set 70.2 MiB. ClojureCLR's initial working set was about 85 MiB.

## What happens to a live instrument

**DotCL.** The .NET 8 asset loaded `dotcl.core` with the contributed libraries deployed alongside it. We exercised macros, CLOS, `loop`, nested comments, uppercase symbol names in `CL-USER` and multiple values via `EvalStringMv`. Lisp returned the same C# object by identity. C# retained a Lisp function and called it through `funcall` at about 0.94 µs per call over 30,000 calls. Warm `read-from-string` with `*read-eval*` bound to `nil` took about 4 µs.

**To pick up edits, call a function by name inside the callback.** We retained both `(lambda (n) (f n))` and `#'f` in C#. Each returned 2 for input 1. After changing the body of `f` from `(+ 1 n)` to `(+ 10 n)`, the closure returned 11 and the captured function still returned 2.

An error raised `DotclConditionException` and earlier definitions survived. A second thread's `ConditionSystem.RequestInterrupt` broke out of `(loop)` in 5.9 ms. The next expression returned 42.

**ClojureCLR.** This [official Clojure port under EPL-1.0](https://github.com/clojure/clojure-clr#license) supported macros and dynamic Vars. Changing a multiplier from 11 to 13 changed a macro test from 66 to 78 and a retained closure from 33 to 39. We registered a C# `AFn` with `intern` and invoked Lisp through `IFn`. A batch of 1,000 cached calls took 0.099 ms median across 100 batches. Redefining a function took 4.00 ms median over 400 trials.

Four concurrent sessions each passed 16 evaluations with explicit namespace and writer bindings. The default namespace was `clojure.core`, and qualified names still reached other sessions. Compiler errors included line and column. Earlier side effects survived a later exception. `Thread.Interrupt` broke sleep while a CPU loop ran its full 650 ms. Cooperative polling stopped the loop at 67 ms.

**IronScheme.** This [R6RS implementation](https://github.com/IronScheme/IronScheme) handled `syntax-rules`, CLR calls and native object identity via [`ToSchemeProcedure` and `Callable`](https://github.com/IronScheme/IronScheme/blob/a344739/IronScheme/IronScheme/RuntimeExtensions.cs). The 100,000 cached calls took 24.7 ms total. In the same addition test, a new direct call returned 11 and the existing caller kept returning 2. Evaluation recovered after reader and runtime errors.

Fresh interaction environments separated definitions. Four workers sharing the default evaluator saw 13 errors in 200 additions, including `InvalidProgramException`. A C# cancellation check stopped a loop after 109 ms and evaluation resumed. A tight loop was still running 350 ms after `Thread.Interrupt`. Restore raised NU1701, and the package unpacked libraries into the project directory. [Licensing](https://github.com/IronScheme/IronScheme/blob/a344739/LICENSE.md) covers BSD, MS-PL and separate library terms. We screened [archived Lillisp](https://github.com/paulirwin/lillisp#archived) and its [successor Colibri](https://github.com/paulirwin/colibri) from source documentation only. Both describe limitations calling Lisp from .NET.

## Hosting decision

DotCL is MIT-licensed and pre-1.0. Keep the version pinned and repeat the redefinition, recovery and packaging checks on upgrades. Its [hosting contract](https://github.com/dotcl/dotcl/blob/04d61c4d7ba1e149a6a2ce3c9403bdf73e661441/docs/hosting-safely.md) gives every thread a common image. The [worker](src/T80.Lisp/Program.cs) serializes evaluation and retains callbacks. The [terminal](src/T80/Lisp/LispSession.cs) receives snapshots, can request interruption and can discard the process if a call gets stuck. Reset loses that image and its live handles.

Treat every program as privileged, including generated code. The worker runs with the operator's permissions. It can access files, the network and .NET APIs. Running untrusted programs would require separate operating-system restrictions.

## What changed when we used it

The original gallery started with a list of file paths. That works well for meshes. A pair of independently authored views of one selection would have needed a file format, an application-specific viewer and another set of input shortcuts. Instead, the transcript can own a result with an ordinary Box Layout tree and a private handle to its Lisp value. A single Lisp function can construct a panel, the same panel can be embedded in a larger expression and the existing scrollback owns its lifetime. Only the worker calls Lisp.

The warning study exposed a second distinction. Both panels need the same selection, but their thresholds and drawings differ. The shared state consists of three Lisp cells for subject, sample and response interval. Each panel keeps its own observation and caches the field for the current interval. Moving the selection draws on a snapshot. The orbital experiment then needed no new C# terminal commands. The solver, event handling and coordinate transformations all live in [the application](samples/orbit.lisp).

The original text-only result claimed 576 pixels in a 38-row transcript even when it contained a single number. The renderer now asks the box tree for its minimum height. A one-line instrument occupies 16 pixels at standard scale. A plot requests the spare rows. Resizing changes the allocation without re-running Lisp. The logical plot coordinates also allow the [batch runner](src/T80.Lisp/Batch.cs) to deliver the same event without a screen.

### End-to-end measurements

A Windows STA harness started the actual Type 80 window session, PowerShell and Lisp worker, drew the production VGA surface, operated each result, changed the window size and returned to the shell. These runs used the application's session and input methods without injecting desktop keystrokes.

| Local Release observation | Warning study | Orbital planner |
| --- | ---: | ---: |
| Time through first sampled application frame, two follow-up runs | 4.4 to 4.9 s | 5.4 to 5.9 s |
| Median alternating Left and Right event round trip, 16 events per run | 22 to 47 ms | 19 to 28 ms |
| Solve command | n/a | 99 to 139 ms |

The event measurement includes callback, production of the new panel tree, transfer and reflow. It excludes the next paint and physical display latency. First use varied considerably. An early orbital run took 13 s. The editor now starts the worker while the operator reads or types. The original warning study rebuilt both fields on each movement and measured 75 ms median in one run. Caching removed redundant work, but machine load also varied. These are exploratory timings, not throughput guarantees.

The complete installed Lisp folder for the x64 build measured about 20.7 MB, including the SQLite bridge and contributed libraries. Neither cold startup nor large frame transfer is free. A further improvement would allow the worker to refer to unchanged parts of the previous tree, with measurements of bandwidth and latency before adopting that added complexity.
