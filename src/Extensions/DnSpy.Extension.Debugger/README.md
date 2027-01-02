# DnSpy.Extension.Debugger

Native, cross-platform debugging and runtime diagnostics for dnSpy Next, replacing the WPF-only
`dnSpy.Debugger` extension. It targets .NET 11 on Linux and Windows (with portable fallbacks) and implements
`IDebuggerExtension` plus `IFullDebuggerExtension` from `DnSpy.Extensions.Abstractions`.

> **Scope note:** Interactive debugging uses Samsung netcoredbg over the Debug Adapter Protocol
> (vendored Linux x64 patched build in `tools/netcoredbg/` and Windows x64 upstream build in
> `tools/netcoredbg-win64/`, MIT licensed). It supports launch/attach
> (including arguments, working directory, environment variables and stop-at-entry), source
> breakpoints with conditions/hit counts/tracepoints/enabled state, exception breakpoints,
> stepping, threads, call stacks, scopes, variables, expression evaluation, variable assignment,
> detach and categorized output. The patched Linux build also supports goto/Set Next Statement, Edit and Continue, thread freeze/thaw and memory/disassembly fallbacks; see Limitations.

## Features

| Feature id | Title | What it does |
| --- | --- | --- |
| `debug-processes` | Process explorer | Enumerates running processes with command lines and marks .NET processes. On Linux it reads `/proc/[0-9]+` (`comm`, `cmdline`, `maps`) and detects CoreCLR via `libcoreclr.so` / `libclrjit.so` mappings, extracting the runtime version from the `.../Microsoft.NETCore.App/<version>/libcoreclr.so` path. Permission-denied or vanished processes are skipped silently. Sorted with .NET processes first (by name, then pid). On non-Linux it falls back to `Process.GetProcesses()` with a name/command-line heuristic. |
| `debug-launch` | Launch & capture console output | Starts a native executable/apphost directly, or a managed `.dll` through the `dotnet` host (`DOTNET_HOST_PATH`, then `dotnet` on `PATH`). Captures stdout raw and stderr as `[stderr] ...` lines per session, tracks state (`Running` / `Exited`) and exit code, and raises `SessionOutputReceived` / `SessionChanged`. `StopAsync` kills the entire process tree. |
| `debug-diagnostics` | Runtime diagnostics snapshot | Queries a live .NET process over diagnostics IPC and returns its runtime version, process architecture, OS description and loaded managed assemblies. |
| `debug-dap` | Breakpoints, stepping & evaluation | Interactive debugging through netcoredbg and the Debug Adapter Protocol: launch/attach with args/cwd/environment/stop-at-entry, breakpoint options (condition, hit count, tracepoint log message, enabled), exception breakpoints (all filter and per-type `filterOptions`), stepping (over/into/out), pause/continue, detach, threads, stack frames, scopes, variables, expression evaluation, `setVariable` with updated value/error, and structured output categories. Exposed as `IFullDebuggerExtension.Debugging`; the advanced surface is `IAdvancedDapDebuggerService` and the extended launcher is `IExtendedDebuggerExtension`. |

`debug-breakpoints` remains unregistered (the DAP capability is advertised as `debug-dap`); the
existing feature-registration tests expect that id to stay absent.

## API

```csharp
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;

IDebuggerExtension debugger = new DebuggerExtension();
debugger.Initialize(host); // registers features and logs one Info line

// Process explorer
IReadOnlyList<ProcessSummary> processes = debugger.GetProcesses();

// Launch an executable or a .dll (launched via dotnet <dll> <args>)
DebugSessionInfo session = await debugger.LaunchAsync(
    new DebugLaunchOptions("/usr/bin/dotnet", "--version"));
DebugSessionInfo current = debugger.Sessions.Single(s => s.Id == session.Id);
string? output = await debugger.GetOutputAsync(session.Id, clear: false);
await debugger.StopAsync(session.Id);       // kills the process tree; safe on exited sessions
string? error = debugger.GetLastError(session.Id);

// Runtime diagnostics for any live .NET process
DiagnosticsSnapshot snapshot = await debugger.CaptureSnapshotAsync(Environment.ProcessId);

// Full DAP debugger
IFullDebuggerExtension full = (IFullDebuggerExtension)debugger;
IDapDebuggerService dap = full.Debugging;
dap.Stopped += (_, stop) => Console.WriteLine($"stopped: {stop.Reason} on thread {stop.ThreadId}");
dap.OutputReceived += (_, text) => Console.Write(text);
await dap.SetBreakpointsAsync("/repo/samples/DnSpy.SampleConsole/Program.cs", new[] { 13 });
DebugSessionInfo debugSession = await dap.LaunchAsync(
    "/repo/samples/DnSpy.SampleConsole/bin/Debug/net11.0/DnSpy.SampleConsole.dll",
    workingDirectory: "/repo/samples/DnSpy.SampleConsole/bin/Debug/net11.0",
    stopAtEntry: false);
var threads = await dap.GetThreadsAsync();
var frames = await dap.GetStackTraceAsync(threads[0].Id);
var scopes = await dap.GetScopesAsync(frames[0].Id);
var variables = await dap.GetVariablesAsync(scopes[0].VariablesReference);
var eval = await dap.EvaluateAsync(frames[0].Id, "a + b");
await dap.StepOverAsync();
await dap.ContinueAsync();
await dap.TerminateAsync();
```

### DAP debugger details

- `DapDebuggerService.FindNetCoreDbgPath()` checks `NETCOREDBG_PATH` (file or directory), then
  `<AppContext.BaseDirectory>/tools/netcoredbg/netcoredbg` (`netcoredbg.exe` on Windows) and walks
  up from both the assembly directory and the current directory looking for `tools/netcoredbg/`
  (or `tools/netcoredbg-win64/` on Windows; the Debugger project copies the matching platform
  build to `tools/netcoredbg/` in build/publish output). It ensures the executable bit is set on
  Unix and returns `null` when no build is present.
- `SetBreakpointsAsync` buffers breakpoints when no debuggee is running (so they can be set before
  `LaunchAsync`/`AttachAsync`) and reports plausible source lines as verified; when a session is
  live it sends `setBreakpoints` directly and returns the adapter's verified/line/id/message data.
  Buffered breakpoints persist across sessions and are re-applied before each launch/attach.
- `LaunchAsync` starts `netcoredbg --interpreter=vscode`, performs `initialize` + `launch` +
  `configurationDone` with `justMyCode: false` and an explicit empty `env` object (netcoredbg
  crashes if `env` is omitted), then returns once the `process` event provides the debuggee PID.
  `Stopped`/`Continued`/`OutputReceived`/`Terminated`/`SessionChanged` fire asynchronously from a
  dedicated event pump, never on the protocol reader thread.
- `AttachAsync(processId)` performs the same handshake with `attach` and `configurationDone`.
- `ContinueAsync`/`StepOverAsync`/`StepIntoAsync`/`StepOutAsync` use the last stopped thread id
  (falling back to a thread query) and tolerate adapters that defer the response until the next
  stop; `PauseAsync` uses the last known/stopped thread id.
- `GetThreadsAsync`, `GetStackTraceAsync` (maps `moduleId` to names from `module` events),
  `GetScopesAsync`, `GetVariablesAsync`, `EvaluateAsync` (evaluation failures return
  `DebugEvaluateResult(Success: false, ..., Error)` instead of throwing) and `SetVariableAsync` map
  DAP requests directly.
- `TerminateAsync` sends `terminate` (while active) and `disconnect` with
  `terminateDebuggee: true`, kills leftover adapter/debuggee processes, marks the session `Exited`
  and raises `Terminated` once. The service can be re-launched after termination; `Dispose` performs
  the same cleanup synchronously.
- **.NET 11 / libunwind note:** the .NET 11 `libmscordaccore.so` runtime library has undefined
  `libunwind-x86_64` symbols without a `DT_NEEDED` entry, so loading `libmscordbi.so` from the
  debugger process otherwise fails with `CORDBG_E_DEBUG_COMPONENT_MISSING`. `DapClient` therefore
  prepends the system `libunwind-x86_64.so.8` (or `libunwind-aarch64.so.8`) to the adapter's
  `LD_PRELOAD` when present on Linux. Without this netcoredbg segfaults on a null `ICorDebug`
  pointer when launching a .NET 11 debuggee.

### Launch details

- `DebugLaunchOptions.FilePath` must exist (or be a bare command name found on `PATH`).
  Missing paths throw `FileNotFoundException`; blank paths throw `ArgumentException`.
- A `.dll` target is launched as `dotnet <full-dll-path> <arguments>`, with the default working
  directory set to the DLL's directory. Executables default to their own directory. Explicit
  `WorkingDirectory` values are resolved to a full path and must exist
  (`DirectoryNotFoundException` otherwise).
- `Arguments` is split into `ProcessStartInfo.ArgumentList` entries by a small tokenizer that
  supports whitespace, single/double quotes and backslash escapes (`\"`, `\'`, `\\`). It is not a
  shell: there is no variable expansion, globbing, pipes or redirection. Use `sh -c "..."` if you
  need shell features.
- If the process cannot be started, `LaunchAsync` throws `InvalidOperationException` and no session
  is recorded.
- Each session has `Id` (GUID `N`), `ProcessId`, resolved `FilePath`, `State` (`Running` / `Exited`),
  `StartedAt` (UTC) and `ExitCode` once exited. `Sessions` returns a thread-safe snapshot ordered by
  `StartedAt`.
- Output is exposed as text chunks through `SessionOutputReceived` (may fire on a thread-pool
  thread). A faulty subscriber is isolated and cannot break capture. `GetOutputAsync` returns the
  full captured buffer, optionally clearing it; unknown session ids return `null`.
- When the process exits, the session transitions to `Exited` after the stdout/stderr readers reach
  EOF (with a 750 ms grace period so a background child inheriting the pipes cannot keep the session
  `Running` forever). `ExitCode` is populated from the process.
- `StopAsync` throws `KeyNotFoundException` for unknown session ids, is a no-op for already exited
  sessions, kills the entire process tree (`Process.Kill(entireProcessTree: true)`), and waits up to
  3 seconds for finalization. Kill failures or timeouts are recorded in `GetLastError(sessionId)`.
- `GetLastError` returns the session's error text (launch errors surface as exceptions, not sessions)
  and `null` for unknown sessions.

### Diagnostics snapshot details

`CaptureSnapshotAsync(processId, ct)`:

1. Creates a `DiagnosticsClient(processId)` and calls `GetProcessEnvironment()` over diagnostics IPC
   (with a 10 second timeout). This verifies that the target is a live .NET process that accepts
   diagnostics IPC; non-.NET or dead processes produce a failure snapshot.
2. On Linux, derives:
   - `RuntimeVersion` from the `libcoreclr.so` mapping path in `/proc/<pid>/maps`
     (e.g. `.../Microsoft.NETCore.App/11.0.1/libcoreclr.so` → `11.0.1`);
   - `ProcessArchitecture` from the ELF header of `/proc/<pid>/exe` (e.g. `x64`, `arm64`);
   - `OsDescription` from `RuntimeInformation.OSDescription`;
   - `LoadedAssemblies` from unique `.dll` paths in `/proc/<pid>/maps` that validate as managed
     assemblies via `AssemblyName.GetAssemblyName` (native DLLs, deleted files and unreadable files
     are filtered out), sorted with ordinal comparison.
3. On non-Linux, uses `Process.Modules` for managed `.dll` files and the runtime version from the
   `coreclr.dll` / `libcoreclr.so` module path, with `RuntimeInformation` for architecture/OS.
4. Failures (other than caller-requested cancellation, which is rethrown) return
   `DiagnosticsSnapshot(processId, Success: false, null, null, null, [], errorMessage)` instead of
   throwing.

**Package API note:** `Microsoft.Diagnostics.NETCore.Client` 0.2.750501 exposes
`DiagnosticsClient.GetProcessEnvironment()` publicly, but `GetProcessInfo` / `GetProcessInfoAsync`
(and `ProcessInfo`) are `internal` in that version. The extension deliberately uses only public API
and therefore derives runtime/architecture/OS from OS process data after verifying IPC with
`GetProcessEnvironment()`, instead of relying on reflection over non-public members. The environment
dictionary is currently only used as an IPC liveness check and is not exposed in
`DiagnosticsSnapshot`.

## Debugger parity and netcoredbg adapter limitations

These behaviors were verified empirically against the vendored netcoredbg 3.2.0-1092 build:

- **Conditions** (`condition`) work natively (`supportsConditionalBreakpoints: true`). An invalid
  condition produces an adapter breakpoint error on stderr and the breakpoint still stops.
- **Hit counts** (`hitCondition`) are accepted by netcoredbg but ignored — it stops on every hit.
  `DapDebuggerService` therefore implements a client-side hit-count fallback: it sends the standard
  DAP `hitCondition` string and also counts stops per breakpoint, auto-continuing until the
  condition is satisfied. The supported format is a positive integer `N` (= Nth hit), `>= N`
  (Nth and subsequent hits) and `% N` (every multiple of N), exposed through `DapHitCount` and the
  breakpoint settings dialog's `=`, `>=`, `multiple of` selector. Unrecognized strings are passed
  through and treated as satisfied.
- **Tracepoints / log messages** (`logMessage`) are accepted by netcoredbg but ignored — it stops
  at the breakpoint instead of logging and continuing. The service sends `logMessage` per the DAP
  spec (for adapters that support tracepoints) and adds a netcoredbg fallback: when a stop resolves
  to a breakpoint with a `logMessage`, it evaluates `{expression}` placeholders in the current top
  frame via DAP `evaluate`, emits the message as Debugger output, sends `continue`, and does not
  raise `Stopped` or leave the session paused. `{{`/`}}` escaping is not implemented; braces are
  matched as `{...}`.
- **Exception breakpoints** use `setExceptionBreakpoints`: `filters` supports `all` (stops on every
  exception thrown, including caught ones) and `user-unhandled` (stops on unhandled exceptions;
  netcoredbg stops on unhandled exceptions by default even with empty filters). Per-type exception
  settings use `filterOptions` with `filterId: "all"` and `condition` equal to the exact full .NET
  exception type name (for example `System.ArgumentOutOfRangeException`). Short names, wildcards
  and an exception type used directly as `filterId` are not accepted (`0x80070057`). Netcoredbg
  ignores `condition` when `filterId` is `user-unhandled`. Fine-grained per-exception predicate
  conditions are not supported by the adapter and are shown as unsupported in the Exception
  Settings dialog. The default list of 385 CLR exception type names is adapted from baseline
  dnSpy's `DotNet.ex.xml` (GPLv3); baseline MDA definitions are not exception types and are not
  included.
- **Launch options:** `program`, `args`, `cwd`, `stopAtEntry` and `env` are passed in the DAP
  `launch` request. The `env` key is always present (an empty object when no variables are set,
  because omitting it crashes netcoredbg); when the user supplies variables, the dictionary is sent
  in that same `env` key and reaches the debuggee (verified with a probe program). `launch` with a
  non-empty environment keeps all launch validation behavior (`FileNotFoundException`,
  `DirectoryNotFoundException`, `ArgumentException` for invalid env names).
- **Detach:** `DetachAsync()` sends `disconnect` with `terminateDebuggee: false`; netcoredbg exits
  and the debuggee keeps running (verified). `TerminateAsync()` still sends `terminate` +
  `disconnect` with `terminateDebuggee: true` and kills any leftover process tree.
- **Output categories:** `OutputEntryReceived` emits `DebugOutputEvent`s categorized as
  `ProgramStdout`, `ProgramStderr`, `Debugger`, `Module` (module loaded/unloaded events), `Thread`
  (thread exited), `Process` (process exited) and `Exception` (exception stops and exception
  output events). The legacy `OutputReceived` string event is preserved unchanged (stdout raw,
  stderr prefixed with `[stderr] `). In the Debugger window each category has a visibility toggle.
- **`setVariable` responses** may omit `type`; `SetVariableWithResultAsync` returns `Value` and may
  return `Type = null`, in which case the UI keeps the variable's existing type.

## Limitations

- The vendored Linux build in `tools/netcoredbg/` is patched with `dap-goto.patch`. The Windows
  build in `tools/netcoredbg-win64/` is the unpatched upstream 3.2.0-1092 release, so Windows
  advertises no `gotoTargets`/`goto`, Edit and Continue, `freezeThread`/`thawThread` or
  `readMemory`/`disassemble`; those operations stay capability-gated and report unsupported.
  Other platforms need `NETCOREDBG_PATH` pointing at a compatible build.
- Edit and Continue and Reload All Method Bodies are available through the patched Linux netcoredbg build for single-file method-body edits; unwind-to-frame is capability-gated by engine/adapter support; data breakpoints are not available.
- Netcoredbg's stopped events do not include `hitBreakpointIds`; the service derives matched hit
  breakpoints from the top stack frame (matching source path and line).
- Tracepoint and hit-count fallbacks rely on the client-side stop resolution path; when an adapter
  natively handles `logMessage`/`hitCondition` without stopping, the fallback never runs.
- Exception Settings rows are per exception type; predicate conditions and `user-unhandled`
  filtering combined with per-type filters are limited by the adapter behavior above.
- No EventPipe / TraceEvent dependency: no live runtime events, counters, dump collection or
  profiling; only the diagnostics IPC handshake plus process metadata and loaded-assembly discovery.
- Linux `/proc` scanning reports `RuntimeVersion` only when the CoreCLR path contains a numeric
  version directory; single-file published apps may report `null` runtime version and zero loaded
  assemblies (assemblies are loaded from the bundle, not mapped as `.dll` files).
- `.NET` detection on Linux uses `/proc/<pid>/maps` when readable and falls back to a
  name/command-line heuristic when maps access is denied (e.g. other users' processes under
  `hidepid` or Yama restrictions).
- Command-line parsing is a simple tokenizer, not a shell.
- Sessions are retained in memory for the lifetime of the extension instance (output buffers can be
  cleared with `GetOutputAsync(id, clear: true)`); there is no session removal API yet.

## Roadmap

- Data breakpoints over DAP and unwind-to-frame support when an adapter provides it.
- Optional EventPipe runtime events (`Microsoft.Diagnostics.Tracing.TraceEvent`).
- Session removal and output buffer caps for the process-launcher sessions.

## Tests

`tests/DnSpy.Extensions.Tests/DebuggerExtensionTests.cs` covers metadata/feature registration,
process enumeration, launching `dotnet --version` and a shell script with stdout/stderr capture,
process-tree stop and exited-session stop, invalid launch paths and missing session lookups, a
self diagnostics snapshot and a failure snapshot for an unknown pid.

`tests/DnSpy.Extensions.Tests/DapDebuggerTests.cs` covers netcoredbg discovery, end-to-end
launch + breakpoint + inspection + evaluation + step + continue/termination, stop-at-entry with
step over/into/out, evaluation errors, `setVariable`, invalid launch recovery/relaunch, and
`Dispose` process cleanup using `samples/DnSpy.SampleConsole`.

`tests/DnSpy.Extensions.Tests/DapDebuggerParityTests.cs` covers hit-count formatting/fallback,
breakpoint conditions/disabled breakpoints/adapter capabilities, tracepoint interpolation and
auto-continue, per-type exception filters (including caught exceptions and mismatches) plus the
`all` filter, launch environment/working-directory/arguments/stop-at-entry, categorized output
events, `SetVariableWithResultAsync`, detach leaving the debuggee alive, and Start Without
Debugging via `IExtendedDebuggerExtension`.

```bash
dotnet test tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj --filter "FullyQualifiedName~DapDebuggerTests|FullyQualifiedName~DebuggerExtensionTests"
```
