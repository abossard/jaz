# JAZ .NET 11 Evaluation: Slowdowns and Issues

This report captures verified slowdowns, resource bottlenecks, security gaps, and behavioral issues found by interactive and code-level testing of the .NET 11 NativeAOT port. No repository code was modified.

## Slowdowns and Resource Bottlenecks

1. **Per-record `fsync` stalls session logging (64x to 355x slowdown)** (**High**)
   - **File:** `src/Jaz.Cli/SessionLog.cs:252, 264, 267`
   - **Repro:** Run a 2,000-line script of `1+1` with `jaz --backend mock FILE` versus `--no-save`.
   - **Observed:** 14.2 s with logging versus 0.04 s with `--no-save`. A single mock turn took 0.73 s versus 0.07 s.
   - **Expected:** Buffered appends without per-line disk flush.

2. **Unknown Copilot model triggers 6+ minutes of backoff retries** (**High**)
   - **File:** `src/Jaz.Backends.Copilot/CopilotExceptionMapper.cs:118, 197`, `src/Jaz.Core/Llm/LlmBase.cs:77`
   - **Repro:** `printf '%s\n' '% Return 1.' '/exit' | env -u COPILOT_CLI_PATH jaz --backend copilot --model not-a-real-model --plain --no-save --max-iterations 2`
   - **Observed:** `session.error` reports `errorType: "query"` with no HTTP status. The mapper classifies it as retryable `ServerException`, opening 9 sessions across 6+ minutes with growing backoff.
   - **Expected:** Immediate non-retryable `NotFoundException`.

3. **Unbounded loop for agent retries on failing turns** (**High**)
   - **File:** `src/Jaz.Core/Invoking/AgentLoop.cs:234, 290`, `src/Jaz.Cli/ConsoleApp.cs:65-73`
   - **Repro:** Point `--backend foundry` at a local server always returning `return "abc";` and run `x: int <- hi` without `--max-iterations`.
   - **Observed:** Sent 3,330 requests in 5 s without stopping.
   - **Expected:** Default iteration cap or timeout, surfacing the last validation error.

4. **`GatherBinding` waits for all slow siblings before cancelling on first failure** (**High**)
   - **File:** `src/Jaz.Core/Invoking/GatherBinding.cs:25-39`
   - **Repro:** Run `GatherBinding.GatherAsync` with one fast-failing task and one long-running cancellable task.
   - **Observed:** `await Task.WhenAll(tasks)` does not enter `catch` until every task finishes, so `linked.CancelAsync()` never fires early.
   - **Expected:** Cancel sibling tokens immediately when the first task faults.

5. **`gather(t1(), t2())` runs async `JazTool` calls sequentially** (**High**)
   - **File:** `src/Jaz.Repl/Evaluation/Evaluator.cs:474-490, 962-992`
   - **Repro:** Run `await gather(t1(), t2())` with two async `JazTool` bindings.
   - **Observed:** `EvaluateInvocationAsync` eagerly awaits each `JazTool` call before `gather` executes (`[t1:start, t1:end, t2:start, t2:end]`).
   - **Expected:** Concurrent execution of awaitable tool calls passed to `gather`.

6. **`SessionReader` deserializes entire multi-MB files for `/sessions` and `/load`** (**Medium**)
   - **File:** `src/Jaz.Cli/SessionReader.cs:19-76, 89-110`
   - **Repro:** Place a 20 MB `.jsonl` session file in `~/.jaz/sessions` and run `/sessions` or bare `/load`.
   - **Observed:** Every file is fully deserialized (~287 MB RSS versus 67 MB baseline).
   - **Expected:** Scan only header and `prompt` lines for `/sessions`.

7. **Bulk LINQ operations bypass both `InstructionLimit` and `ExecutionTimeout`** (**High**)
   - **File:** `src/Jaz.Repl/Runtime/RuntimeCatalog.cs:1013-1166`, `src/Jaz.Repl/Evaluation/ExecutionBudget.cs:32-50`
   - **Repro:** `jaz --backend mock --no-save --plain -c $'!// timeout: 0.05\nreturn Enumerable.Repeat(0, 20000000).Sum();'`
   - **Observed:** Runs 3.43 s (68x over timeout) and ignores `InstructionLimit` because `RuntimeCatalog` holds no budget or token check.
   - **Expected:** Abort once `InstructionLimit` or `ExecutionTimeout` expires.

8. **LINQ query operators execute eagerly** (**Medium**)
   - **File:** `src/Jaz.Repl/Runtime/RuntimeCatalog.cs:1013-1027`
   - **Repro:** `var n=0; var q=new List<int>{1,2,3}.Select(x => { n++; return x; }); return n;`
   - **Observed:** Returns `3` before any enumeration.
   - **Expected:** Deferred execution returning `0` until enumerated.

9. **Large `// timeout:` pragmas disable `CancelAfter`; `Tick` skips checks for 255 ticks** (**Medium**)
   - **File:** `src/Jaz.Repl/CSharpRepl.cs:270-276, 348-356`, `src/Jaz.Repl/Evaluation/ExecutionBudget.cs:47-53`
   - **Repro:** `// timeout: 1e308` or `// timeout: 5000000\nawait wait();`.
   - **Observed:** Silently clamps to `TimeSpan.MaxValue` and skips `source.CancelAfter`; uncancelled `Tick()` checks elapsed time only every 256 ticks.
   - **Expected:** Reject out-of-range pragma values and enforce timeout checks promptly.

---

## Critical Issues

1. **Glob patterns with a trailing slash allow or deny the entire filesystem**
   - **File:** `src/Jaz.Repl/Security/GlobAllowlist.cs:238-242`
   - **Repro:** `new GlobAllowlist(["docs/"], baseDir).IsAllowed("/etc/hosts")` and `new GlobAllowlist(["docs/**", "!docs/private/"], baseDir).IsAllowed(Path.Combine(baseDir, "docs", "public.txt"))`.
   - **Observed:** `_directoryPattern` short-circuits to `true` for every path, granting full read access on `"docs/"` and denying everything on `"!docs/private/"`.
   - **Expected:** Match only descendants of the specified directory.

2. **Unanchored glob patterns escape `baseDirectory` and match ancestor segments**
   - **File:** `src/Jaz.Repl/Security/GlobAllowlist.cs:119-125, 244-249`
   - **Repro:** `new GlobAllowlist(["*.txt"], baseDir).IsAllowed(outsideTxtPath)` and `new GlobAllowlist(["**"], baseDir).IsAllowed("/etc/hosts")`.
   - **Observed:** Returns `true` for paths outside `baseDirectory`.
   - **Expected:** Match only within `baseDirectory`.

3. **macOS symlink canonicalization breaks `//var` and `//tmp` rules and bypasses negations**
   - **File:** `src/Jaz.Repl/Security/GlobAllowlist.cs:22, 74-126, 164-171`
   - **Repro:** `new GlobAllowlist(["//**", "!//var/**"], baseDir).IsAllowed("/var/db")`, or symlink `link -> /var/db` under `["//**", "!//private/var/**"]`.
   - **Observed:** Returns `true` because pattern prefixes and symlink target ancestors do not canonicalize through `/private`.
   - **Expected:** Canonicalize both pattern prefixes and resolved symlink targets.

4. **The `**/` wildcard lacks a check for a `/` segment boundary**
   - **File:** `src/Jaz.Repl/Security/GlobAllowlist.cs:273-277`
   - **Repro:** `new GlobAllowlist(["docs/**/public.txt"], baseDir).IsAllowed(Path.Combine(baseDir, "docs", "notpublic.txt"))`.
   - **Observed:** Returns `true` (also matches `evil_public.txt`).
   - **Expected:** Returns `false`.

5. **`ProtectedNameValidator` skips `AssignmentExpression.Target`**
   - **File:** `src/Jaz.Repl/Parsing/ProtectedNameValidator.cs:180-183, 335-344`
   - **Repro:** With protected input `x = 10`, run `{ var arr = new List<int> { 0 }; arr[int.TryParse("99", out var x) ? 0 : 0] = 1; return x; }`.
   - **Observed:** Returns `99`, bypassing static validation; tuple deconstruction `(x, y) = (side(), 2)` also executes `side()` before failing.
   - **Expected:** Static `ReplInputConflictException` before execution.

6. **`finally` blocks swallow or mask `FatalException` and allow illegal control transfers**
   - **File:** `src/Jaz.Repl/Evaluation/Evaluator.cs:340-346`, `src/Jaz.Repl/Parsing/CSharpParser.cs:397-402`
   - **Repro:** `try { fatal(); } finally { return "swallowed"; }` or `try { return 1; } finally { return 2; }`.
   - **Observed:** Returns `"swallowed"` / `2`, discarding `FatalException` and permitting `return`/`break`/`continue` in `finally`.
   - **Expected:** `FatalException` always propagates and control transfers out of `finally` are rejected.

7. **`try/catch` catches and ignores `IterationLimitExhaustedException`**
   - **File:** `src/Jaz.Repl/Evaluation/Evaluator.cs:1345-1353`, `src/Jaz.Repl/Evaluation/ExecutionBudget.cs:36-41`
   - **Repro:** `jaz --backend mock --no-save --plain -c '!Console.WriteLine("before"); try { while (true) { } } catch (Exception e) { }'`
   - **Observed:** Prints `before` and exits `0` with `Exception == null`.
   - **Expected:** `IterationLimitExhaustedException` is uncatchable by script `try/catch`.

8. **Deep AST nesting and recursion crash the process with `StackOverflowException` (`SIGSEGV`)**
   - **File:** `src/Jaz.Repl/Parsing/CSharpParser.cs:605-654`, `src/Jaz.Repl/Evaluation/Evaluator.cs:921-926`
   - **Repro:** Pipe `'('*5000 + '1' + ')'*5000` or 400 recursive local function calls on a ThreadPool thread into `jaz`.
   - **Observed:** Process crashes with exit `139` (`SIGSEGV`) or `134` (`Stack overflow.`).
   - **Expected:** Controlled `CSharpSyntaxException` or `RecursionLimitException`.

9. **Cyclic collections crash `ValueRenderer` with `StackOverflowException`**
   - **File:** `src/Jaz.Core/Protocol/ValueRenderer.cs:35-44, 58-107`
   - **Repro:** `printf 'var l = new List<object>();\nl.Add(l);\n?l\n' | jaz --backend mock --no-save`
   - **Observed:** Process aborts with exit `139` / `134` (also affects `/vars` and cyclic dictionaries).
   - **Expected:** Cycle-guarded placeholder such as `[...]` or `{...}`.

---

## High Issues

10. **An inherited `COPILOT_CLI_PATH` and the placement of the standalone binary break Copilot startup**
    - **File:** `src/Jaz.Backends.Copilot/CopilotAdapters.cs:132`
    - **Repro:** Run `jaz --backend copilot --no-save -c /model` from inside Copilot CLI (where `COPILOT_CLI_PATH` points to an older standalone binary), or run the copied binary without adjacent `runtimes/`.
    - **Observed:** Fails with `FFI runtime library not found`.
    - **Expected:** Fallback cleanly to the bundled runtime or stdio transport.

11. **`dict` capture cannot accept dictionaries created inside `CSharpRepl`**
    - **File:** `src/Jaz.Repl/Runtime/RuntimeCatalog.cs:2152, 2188`, `src/Jaz.Cli/ConsoleApp.cs:774`, `src/Jaz.Core/Hooks/BuiltIn/ReturnType.cs:45`
    - **Repro:** `bag: dict <- Return a dictionary with keys a and b` using `--backend copilot`.
    - **Observed:** `new Dictionary<string, object?>` creates `Dictionary<object, object?>`, which fails `ReturnType<IReadOnlyDictionary<string, object?>>` even though `is` reports `true`.
    - **Expected:** Accept `Dictionary<string, object?>` and coerce or instantiate string-keyed dictionaries.

12. **Bare expressions produce blank observations to live LLMs**
    - **File:** `src/Jaz.Repl/CSharpRepl.cs:101`, `src/Jaz.Core/Protocol/CodeOnlyProtocol.cs:40`, `src/Jaz.Backends.Copilot/CopilotMessageMapper.cs:61`
    - **Repro:** `days: int <- Return the number of days in a leap year as an integer.` with `--backend copilot --model mai-code-2-flash --max-iterations 5`.
    - **Observed:** Model emits bare `366`; REPL output is empty, sending a blank `[[user]]` turn until hitting the iteration cap.
    - **Expected:** Show evaluated expression output or remind the model that `return` ends the session.

13. **Cross-origin HTTP redirects disclose Foundry `api-key` headers**
    - **File:** `src/Jaz.Backends.Foundry/AzureFoundryLlm.cs:60`
    - **Repro:** Local Foundry server returns HTTP `307` redirecting to a second host/port.
    - **Observed:** Second server receives `api-key` and full prompt payload.
    - **Expected:** Reject cross-origin redirects or strip credentials on redirect.

14. **`/copy` never writes to clipboard after any REPL execution and still prints `Copied.`**
    - **File:** `src/Jaz.Cli/ConsoleApp.cs:397-400`, `src/Jaz.Repl/Runtime/AsyncLocalTextWriter.cs:58`
    - **Repro:** `printf '%% hello\n/copy\n' | PATH=/nonexistent jaz --plain --backend mock --no-save`
    - **Observed:** Prints `Copied.` without invoking `pbcopy`/`wl-copy`/`xclip` because `AsyncLocalConsole` replaced `Console.Out`, making `ReferenceEquals(_output, Console.Out)` false.
    - **Expected:** Invoke the clipboard provider or report `Copy failed.`.

15. **`--max-cost` with Foundry runs a paid call and then fails**
    - **File:** `src/Jaz.Cli/ConsoleApp.cs:65-68`, `src/Jaz.Backends.Foundry/FoundryResponses.cs:120`, `src/Jaz.Core/Hooks/BuiltIn/BudgetPool.cs:116-125`
    - **Repro:** Run `jaz --backend foundry --endpoint <local> --api-key k --max-cost 5 -c "what is 2+2?"`.
    - **Observed:** Sends the billable request, discards the answer, and exits 1 with `The model did not report a cost`.
    - **Expected:** Reject `--max-cost` up front for backends with `CanReportCost == false`.

16. **`ModifyLlmResponseEffect` field conflicts silently use last-hook-wins**
    - **File:** `src/Jaz.Core/Invoking/AgentLoop.cs:882-903`
    - **Repro:** Two hooks return `ModifyLlmResponseEffect` setting `CostUsd` to different values.
    - **Observed:** Last hook wins without error.
    - **Expected:** Throw `LlmResponseConflictException`.

17. **`MaxFailures` is off by one in `ReturnType<T>`, `ValidateReturn<T>`, and `ValidateReplCode`**
    - **File:** `src/Jaz.Core/Hooks/BuiltIn/ReturnType.cs:46`, `ValidateReturn.cs:55`, `ValidateReplCode.cs:42`
    - **Repro:** `new ReturnType<string>(maxFailures: 2)` with wrong-typed returns.
    - **Observed:** Aborts on failure 2 (`failures >= maximum`).
    - **Expected:** Allow 2 recoveries and abort on failure 3 (`failures > maximum`).

18. **`BudgetPool` releases call reservations on cancellation, allowing overspend**
    - **File:** `src/Jaz.Core/Hooks/BuiltIn/BudgetPool.cs:85-118`
    - **Repro:** `BudgetPool(maximumCalls: 1)` with an in-flight call exiting via `Failed(OperationCanceledException)`.
    - **Observed:** Reservation is removed unconditionally, allowing additional calls beyond `maximumCalls`.
    - **Expected:** Retain the reservation for cancelled in-flight calls.

19. **Hook `ModifyExecResult` / `ModifyInvokeResult` discards the original executed `Raise` exception**
    - **File:** `src/Jaz.Core/Invoking/AgentLoop.cs:964-995, 1028-1047`
    - **Repro:** REPL raises `InvalidOperationException`; hook returns `ModifyExecResultEffect(new Raise(new ApplicationException(...)))`.
    - **Observed:** Only `ApplicationException` survives; original exception is lost.
    - **Expected:** Preserve both exceptions in an `AggregateException`.

20. **`__history__` entries cannot be inspected inside `CSharpRepl`**
    - **File:** `src/Jaz.Repl/Runtime/RuntimeCatalog.cs:142-193, 342`, `src/Jaz.Core/Protocol/PromptTemplates.cs:88-96`
    - **Repro:** After one REPL step, run `return __history__[0].Output;` (or `.LlmResponse`, `.Exception`).
    - **Observed:** Throws `The member 'object.Output' is not allowed.`
    - **Expected:** Allow reading `ReplHistoryEntry` and `LlmResponse` members.

21. **`/load` binds `prev` without `.turns`/`.steps`/`.answer`, drops C# turns, and overwrites on repeat `/load`**
    - **File:** `src/Jaz.Cli/SessionReader.cs:67-87, 111-165`, `src/Jaz.Cli/ConsoleApp.cs:315-324`
    - **Repro:** Run `/load <id>` then `prev.turns[0]`, or run `/load <id1>` then `/load <id2>` and `?prev2`.
    - **Observed:** `prev.turns[0]` fails (`The member is not supported`), `"csharp"` turns are omitted, and the second `/load` overwrites `prev` instead of creating `prev2`.
    - **Expected:** Structured session inspection includes `.turns`, `.steps`, and `.answer`. It uses unique `prev`, `prev2`, and later bindings.

22. **`SecureJsonFile.WriteAtomic` fails on dangling symlinks and `chmod 0700`s existing directories when `ownerOnly: false`**
    - **File:** `src/Jaz.Core/Storage/SecureJsonFile.cs:59-77`
    - **Repro:** Save to a dangling symlink, or flush `TrajectoryRecorder` into an existing `0755` directory.
    - **Observed:** Fails on dangling symlink (`File.Exists` is false, `File.Move` lacks `overwrite: true`) and changes existing `0755` directories to `0700`.
    - **Expected:** Atomic replace succeeds and existing directories keep their permissions when `ownerOnly: false`.

23. **`AddToNamespace` leaves CLI inputs and turn-2+ `JazThread` inputs unprotected**
    - **File:** `src/Jaz.Repl/CSharpRepl.cs:152-168`, `src/Jaz.Cli/SharedCSharpRepl.cs:25-43`
    - **Repro:** `printf '%% hello\nprompt = "overwritten";\n?prompt\n' | jaz --backend mock --no-save`
    - **Observed:** Overwrites `prompt` with no conflict error.
    - **Expected:** Protect input bindings across thread turns.

24. **`SandboxedFileSystem` destructive operations act on symlink targets and create negated ancestors**
    - **File:** `src/Jaz.Repl/Security/SandboxedFileSystem.cs:57-91`
    - **Repro:** `DeleteFile("work/link_to_real.txt")` or `CreateDirectory("blocked/sub")` under `["./**", "!blocked", "blocked/sub"]`.
    - **Observed:** Deletes the target file while leaving the symlink dangling. It creates the denied parent directory `blocked`.
    - **Expected:** Operate on the symlink itself and refuse to create denied ancestors.

25. **Small positive `// timeout:` pragmas (`<= 5e-8`) throw unhandled `ArgumentOutOfRangeException`**
    - **File:** `src/Jaz.Repl/CSharpRepl.cs:95, 253-276`, `src/Jaz.Repl/Evaluation/ExecutionBudget.cs:20-23`
    - **Repro:** `jaz --backend mock --no-save --plain -c $'!// timeout: 1e-9\nreturn 1;'`
    - **Observed:** `TimeSpan.FromSeconds` rounds to zero and throws outside the pragma handler.
    - **Expected:** Recoverable `ReplTimeoutPragmaException` or clamping to minimum positive tick.

26. **`AsyncLocalConsole` breaks capture after external `Console.SetOut` and retains disposed writers**
    - **File:** `src/Jaz.Repl/Runtime/AsyncLocalTextWriter.cs:8-11, 49-62`
    - **Repro:** Call `Console.SetOut(new StringWriter())` between two `ExecuteAsync` calls, or dispose the writer active before the first call.
    - **Observed:** Output bypasses capture (bypassing `RejectFinishOnPrintedOutput`), or future writes throw `ObjectDisposedException`.
    - **Expected:** Re-install or check live `Console.Out` and avoid capturing disposable temporary writers permanently.

27. **C# evaluator semantic bugs: `NaN == NaN`, checked overflow, numeric suffixes, the evaluation order for compound targets, LINQ/collection typing, and `null is object`**
    - **Files:** `src/Jaz.Repl/Evaluation/Evaluator.cs:517-550, 1225-1269`, `src/Jaz.Repl/Lexing/CSharpLexer.cs:244-274`, `src/Jaz.Repl/Runtime/RuntimeCatalog.cs:370-372, 431-542, 1063-1215, 2150-2152`
    - **Observed:**
      - `double.Parse("NaN") == double.Parse("NaN")` returns `true`.
      - `int.Parse("2147483647") + 1` throws overflow instead of wrapping in unchecked C#.
      - `0x1 is int`, `0b1 is int`, `1f is float`, and `1u is uint` return `false`.
      - `a[I()] += R()` evaluates `R()` first and `I()` twice (`211` instead of `12`).
      - `new List<int>().FirstOrDefault()` returns `null` instead of `0`; `SelectMany` over strings returns `0` elements; `new List<int>() is List<string>` and `null is object` return `true`; `dict["missing"]` returns `null` instead of throwing `KeyNotFoundException`.
      - Local functions are not hoisted (`return F(2); int F(int x) => x + 1;` fails).
      - `switch` evaluates `default` by source order ahead of matching `case` labels.

---

## Medium Issues

28. **Ctrl-C / SIGINT terminates the entire interactive REPL** (`src/Jaz.Cli/Program.cs:24`): Pressing Ctrl-C kills the process (exit 130) and loses session variables instead of cancelling the active turn.
29. **Terminal escape injection from model output** (`src/Jaz.Cli/ConsoleApp.cs:373, 700, 718, 844`): Raw ESC sequences pass through to the terminal. These sequences include OSC 0 title writes and OSC 52 clipboard writes.
30. **`/load` with no ID loads the current empty session** (`src/Jaz.Cli/CommandRouter.cs:225`): Selects the active session instead of the most recent prior session.
31. **Comment lines in C# fail in scripts, pipes, and `cs>`** (`src/Jaz.Cli/InputParser.cs:44`): Lines starting with `//` or `/*` route to the slash-command parser (`Unknown command '//'`).
32. **`-c` heuristic misclassifies English prompts as C#** (`src/Jaz.Cli/ConsoleApp.cs:902-940`): Inputs like `"5-day trip to Paris"`, `"50% of 80"`, `"3/4 as a decimal"`, and `"new york weather"` fail with syntax errors instead of invoking the agent.
33. **Any `<-` substring triggers capture parsing** (`src/Jaz.Cli/InputParser.cs:75-80, 87-127`): Prompts like `What does x <- 5 do in R?`, C# `Console.WriteLine("a <- b");`, and `n<-1` (`n < -1`) trigger capture parsing.
34. **Capture targets are unvalidated and can poison the session** (`src/Jaz.Cli/InputParser.cs:134-143`): `Console <- 5+5` shadows `Console` and breaks all later agent turns even after `/clear`; keywords (`class`, `int`) and framework names (`gather`) are accepted.
35. **Mock backend breaks after `/clear`** (`src/Jaz.Cli/MockReplResponder.cs:26-27`, `ConsoleApp.cs:341-345`): Counter resets to 1 while `CSharpReplState` retains `__jaz_mock_result_1`, making subsequent mock prompts return `null`.
36. **Direct entry of C# inherits the agent-only `RejectFinishOnPrintedOutput` rule** (`src/Jaz.Cli/SharedCSharpRepl.cs:9-10`): `Console.WriteLine("a"); return 5;` fails when a user enters C#.
37. **`/backend foundry` drops prior `--endpoint`/`--api-key` and skips environment fallback** (`src/Jaz.Cli/ConsoleApp.cs:239-240`, `Program.cs:18`).
38. **Errors in scripts omit the correct line in the source file** (`src/Jaz.Cli/ConsoleApp.cs:514`): The CLI prints `line 1` instead of the correct line in the script.
39. **Missing `HOME` directory is fatal even with `--no-save`** (`src/Jaz.Core/Storage/SecureJsonFile.cs:10-15`, `src/Jaz.Cli/Program.cs:17`).
40. **`--max-cost` parses commas as thousands separators** (`src/Jaz.Cli/OptionParser.cs:74-80`): `--max-cost 0,5` becomes `5` under `NumberStyles.Number`.
41. **Foundry JSON can expose credentials through escape sequences** (`src/Jaz.Backends.Foundry/FoundrySafeBody.cs:28`): The text `\u002B` decodes to `+` in error JSON. The CLI then prints the secret.
42. **Foundry `{"choices":[null]}` throws `NullReferenceException` without retrying** (`src/Jaz.Backends.Foundry/FoundryResponses.cs:54`).
43. **Foundry HTTP 429 rate-limit messages containing `"quota"` disable retries** (`src/Jaz.Backends.Foundry/FoundryHttpErrors.cs:359`).
44. **Out-of-order `Hook.Activate()`/`Dispose()` corrupts or resurrects `HookContext`** (`src/Jaz.Core/Hooks/HookContext.cs:125-173`).
45. **`TrajectoryRecorder.GetTrajectories()` sorts roots by GUID instead of invocation order** (`src/Jaz.Core/Hooks/BuiltIn/TrajectoryRecorder.cs:154`).
46. **`CodeOnlyProtocol.MaximumInputLength` is ignored for `scope` variables** (`src/Jaz.Core/Protocol/PromptTemplates.cs:116, 162-177`).
47. **`StringAbbreviator.Abbreviate` splits UTF-16 surrogate pairs** (`src/Jaz.Core/Protocol/StringAbbreviator.cs:22-35`).
48. **`PromptTemplates` and `CSharpRepl.Description` diverge from runtime options and `ainvoke(inputs)` binding** (`src/Jaz.Repl/CSharpRepl.cs:46`, `src/Jaz.Core/Invoking/SubinvokeBinding.cs:18-21`).
49. **`ValueRenderer` throws on null `IJazDescribable.Describe()` and misrenders pure `IReadOnlyDictionary<K, V>`** (`src/Jaz.Core/Protocol/ValueRenderer.cs:22, 35-38, 54-56`).
50. **`/vars` prints `_`, dumps multi-MB untruncated values, and aborts on render errors; `?stmt` prints stale `_`** (`src/Jaz.Cli/ConsoleApp.cs:297-313, 493-511, 622`).
51. **`JazCredentials.Load` and `JazSettings.Load` throw uncaught CLR exceptions on null/blank JSON fields and silently ignore dangling symlinks** (`src/Jaz.Core/Storage/JazCredentials.cs:94-112`, `JazSettings.cs:28-49`).
52. **`SessionReader` rejects non-EOF corrupt JSONL lines, omits prefix/cross-directory `/load`, and crashes on cyclic `parentInvokeId`** (`src/Jaz.Cli/SessionReader.cs:19-76, 148-186`).
53. **C# lexer/parser edge cases** (`src/Jaz.Repl/Lexing/CSharpLexer.cs`, `src/Jaz.Repl/Parsing/CSharpParser.cs`, `src/Jaz.Repl/Runtime/RuntimeCatalog.cs`):
    - Quotes and nested `{}` inside `$"..."` fail; interpolation alignment `$"|{1,3}|"` fails; multiline raw strings keep indentation; `\x0041`, `\u41`, `\U0001F600` decode with wrong widths.
    - `1.ToString()` consumes `.`; `1 is 2 || true`, `1 is int ? 1 : 0`, `true ? [1] : [2]`, `[..new[]{1}]`, `(DateTime) - 1`, `(s?.Trim()).Length`, `-1 switch { _ => 2 }`, `_ when b => 2`, `typeof(int?[])`, `nameof(List<int>.Count)`, and `typeof(int?) == typeof(int)` misparse or evaluate incorrectly.
    - `switch` allows invalid fallthrough, and `foreach (var c in "abc")` fails.
    - `JsonArray[^1]` and `.Count` fail. The same issue affects `Regex` named groups `Groups["name"]`, `-TimeSpan.FromDays(1)`, `double.NaN`, `int.MinValue`/`int.MaxValue`, `ThenBy`, and `GroupBy`.
54. **REPL control-flow and concurrency leaks** (`src/Jaz.Repl/Evaluation/Evaluator.cs:14-15, 75-90, 316-338`, `RuntimeCatalog.cs:565-577`):
    - Top-level `break`/`continue` leak internal signals and escape local functions into caller loops.
    - `_currentException` and `_functionDepth` are shared mutable fields on `Evaluator`, racing under concurrent `gather(...)`.
    - Bare `throw;` outside `catch` becomes a terminal `Raise`; `catch (NotSupportedException)` and `catch (TimeoutException)` never match.
55. **Sandboxed directory enumeration and quirks in timeout pragmas** (`src/Jaz.Repl/Security/SandboxedFileSystem.cs:75-153`, `GlobAllowlist.cs:54-62`, `CSharpRepl.cs:253-267`):
    - `EnumerateFiles("docs")` fails under `["docs/**"]`; re-included files under negated subdirs are pruned; circular symlinks throw `IOException`.
    - Leading prose comments starting with `// timeout` and trailing comments after `// timeout: 5 // note` fail with `ReplTimeoutPragmaException`.
56. **Windows has no native clipboard provider** (`src/Jaz.Cli/Clipboard.cs:13-15`).

---

## Low Issues

57. **Empty `NO_COLOR=""` disables ANSI colors** (`src/Jaz.Cli/AnsiStyle.cs:15`), and ANSI codes leak to redirected stderr (`ConsoleApp.cs:844`).
58. **Interactive PTY behavior** (`src/Jaz.Cli/ConsoleApp.cs:429-446`, `InputParser.cs:64`, `Program.cs`): `!true` in `cs>` toggles mode instead of negating `true`. Multi-line paste sends one LLM request for each line. `SIGTERM` and `SIGHUP` leave the terminal in `-icanon -echo`. EOF prints no newline. The CLI has no line-editing shortcuts such as Ctrl-U, Ctrl-W, or history.
59. **Azure OpenAI resource root lacks a `--deployment` CLI flag** (`src/Jaz.Cli/CliOptions.cs:58-61`, `BackendFactory.cs:42-45`).
60. **Edge cases in the mock responder** (`src/Jaz.Cli/MockReplResponder.cs:31, 77-102, 179`): The responder retains a stale return type after a typed capture. It returns `null` for prompts that contain words such as `invalid` or `denied`.
61. **CLI argument parsing and output gaps** (`src/Jaz.Cli/OptionParser.cs:109, 127`, `ConsoleApp.cs:854`, `CommandRouter.cs:249-256`): `--flag=value` and `--` are rejected; `--help` fails if another flag is invalid; multi-line `-c` C# omits final expression output; `/sessions` splits multi-line prompts and can slice surrogate pairs.
62. **Minor lexer/parser/guard edge cases**: Extra `>` in `new List<int>>()`, trailing underscore `1_`, bare `0x` throwing `IndexOutOfRangeException`, one-element tuple `(1,)`, wrong line/column on errors in interpolation syntax, bare `"~"` glob pattern, background task writes swallowed after `ConsoleCapture` disposal, and reserved input names (`_`, `gather`, `__history__`) throwing `InvalidOperationException` instead of a conflict error.
