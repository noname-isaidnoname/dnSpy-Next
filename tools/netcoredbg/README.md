# netcoredbg (vendored Linux x64 build)

This directory contains a source-built Linux amd64 netcoredbg based on Samsung netcoredbg tag
`3.2.0-1092` (`netcoredbg --version` reports `NET Core debugger 3.2.0-1 (9744e1f, Release)`),
used by `DnSpy.Extension.Debugger` as the Debug Adapter Protocol backend.

- Upstream: https://github.com/Samsung/netcoredbg (tag `3.2.0-1092`, latest release; upstream
  `master` is the same commit `9744e1f`, so no newer upstream release exists)
- License: MIT, Copyright (c) 2017 Samsung Electronics Co., LTD (see `LICENSE` in this directory)
- Files: `netcoredbg`, `libdbgshim.so`, `ManagedPart.dll`, `ncdbhook.dll`, `Microsoft.CodeAnalysis*.dll`
- Local patch: `dap-goto.patch` (apply with `git apply dap-goto.patch` on tag `3.2.0-1092`)
  extends the adapter with:
  - real DAP `gotoTargets` (resolves source line through the same loaded-module PDB/source
    table as line breakpoints) and `goto` (calls `ICorDebugILFrame::CanSetIP`/`SetIP` on the
    thread's active IL frame, rejecting cross-method targets); `supportsGotoTargetsRequest=true`;
  - Edit and Continue matching PR #262's shape: `launch.hotReload=true` enables hot reload and
    injects the vendored `ncdbhook.dll` into the debuggee's `DOTNET_STARTUP_HOOKS` (the hook path
    resolves next to the netcoredbg executable at runtime); `supportsEditAndContinue=true`;
    custom DAP request `applyDeltas { module, metadataDelta, ilDelta, pdbDelta, lineUpdates }`
    forwards to `HotReloadApplyDeltas`/`ICorDebugModule2::ApplyChanges`; and
    `FunctionRemapOpportunity` calls `ICorDebugILFrame2::RemapFunction(oldILOffset)` so a method
    edited while its frame is active remaps on continue;
  - thread freezes matching the debugger-core client names: `freezeThread { threadId }` and
    `thawThread { threadId }` call `ICorDebugThread::SetDebugState(THREAD_SUSPEND/THREAD_RUN)`
    (there is no `ICorDebugThread::Suspend`/`Resume` in `cordebug.idl`; `SetDebugState` plus
    `GetDebugState` verification is the real API) and advertise `supportsFreezeThread=true` and
    `supportsThawThread=true`.

`DapDebuggerService.LaunchAsync` always sends `hotReload: true` (ignored by unpatched adapters);
`RoslynEnCDeltaBuilder` generates the real metadata/IL/PDB delta files from original/edited source
against the stopped module's on-disk metadata (matching MVID), and the EnC UI command applies the
workspace-edited IL body through the decompiler + splice path.

The build is copied to the Debugger extension output under `tools/netcoredbg/` so
`DapDebuggerService.FindNetCoreDbgPath()` can locate it beside the assemblies, or it can be
overridden with `NETCOREDBG_PATH`.

The source build succeeded in a scratch directory with `.NET SDK 11.0.101`, `clang 23.1.7`,
CMake 4.5.2 and Unix Makefiles: `cmake .. -DDOTNET_DIR=/usr/share/dotnet -DNCDB_DOTNET_STARTUP_HOOK=ncdbhook.dll`
then `make` (builds `netcoredbg` and `ncdbhook.dll`). A scratch-only empty
`Directory.Packages.props` is needed to stop MSBuild from inheriting an unrelated central package
management file in the scratch parent directory.

The Windows x64 publish uses the official upstream release files in `tools/netcoredbg-win64/`
(`netcoredbg.exe`, `dbgshim.dll`, `ManagedPart.dll`, `Microsoft.CodeAnalysis*.dll`); see the
README there for the unpatched-adapter capability differences.

Note: on .NET 11 targets the runtime's `libmscordaccore.so` needs the system
`libunwind-x86_64.so.8` symbols in the global scope; `DapClient` preloads it into netcoredbg
via `LD_PRELOAD` on Linux. See the extension README for details.

## Verified DAP capability limits (patched 3.2.0-1092)

`DapDebuggerService` probes/uses these requests only when the adapter advertises them; the
vendored build advertises `supportsReadMemoryRequest=false`, `supportsDisassembleRequest=false`,
`supportsGotoTargetsRequest=true`, `supportsEditAndContinue=true`,
`supportsFreezeThread=true`, `supportsThawThread=true` and `supportsUnwindToFrame=false`. Real
results on Linux amd64:

| Request | Adapter response | Fallback / behavior |
| --- | --- | --- |
| `readMemory` | `Failed command 'readMemory' : 0x80004001` | Read-only ClrMD attach to the debuggee PID (`DataTarget.AttachToProcess(pid, suspend:false)`) and real `DataReader.Read` bytes. |
| `disassemble` | `Failed command 'disassemble' : 0x80004001` | ClrMD reads process memory at the frame instruction pointer (DAP `instructionPointerReference` or ClrMD stack walk) and Iced.Intel decodes x86/x64 bytes. |
| `gotoTargets` / `goto` | Supported by the local patch | Real `ICorDebugILFrame::SetIP`; live proof: `NetCoreDbg_SetNextStatementWorksLive_UnwindReportsUnsupported`. Cross-method jumps fail without moving the IP. No temporary-breakpoint simulation. |
| `applyDeltas` (EnC) | Supported by the local patch (PR #262 shape) | `RoslynEnCDeltaBuilder` emits real metadata/IL/PDB deltas against the stopped module's metadata; live proof: `NetCoreDbg_EditAndContinueWorksLive` edits active `Add` from `return sum;` to `return sum + 100;`, continues, and prints `sum=105` with exit code 0. UI live proof: `DebuggerWindow_EditAndContinue_AppliesWorkspaceEditedIlLive`. |
| `freezeThread` / `thawThread` | Supported by the local patch (`SetDebugState(THREAD_SUSPEND/THREAD_RUN)`, verified with `GetDebugState`) | Live proof: `NetCoreDbg_FreezeAndThawThreadWorksLive` uses SampleConsole `--freeze-test`: freezes `FreezeWorker`, asserts `after - before == 0`, thaws, and asserts `freeze-resumed=True` with exit code 0. |
| `unwindToFrame` | Not a DAP request (no capability flag) | Honest unsupported status from the `IDapExtendedDebuggerService` contract: `Unwind to Frame is not supported by the netcoredbg adapter (DAP has no unwind-to-frame request)`. |

Stack frames from this adapter omit `instructionPointerReference`; `ClrMdMemoryService` resolves
the real native IP by walking managed frames on the DAP OS thread id. ClrMD reads still require
the `libunwind-x86_64.so.8` preload on .NET 11 targets (handled in `ClrMdMemoryService` as well).

### Upstream blockers for remaining engine operations

- Upstream netcoredbg has no DAP handler for `gotoTargets`/`goto` (open issue
  https://github.com/Samsung/netcoredbg/issues/84); the local patch closes that gap.
- Upstream EnC DAP support is absent (open issue
  https://github.com/Samsung/netcoredbg/issues/214 and open PR
  https://github.com/Samsung/netcoredbg/pull/262). Linux amd64 CoreCLR ships
  `libmscordbi.so`, defines `FEATURE_METADATA_UPDATER`/`FEATURE_REMAP_FUNCTION`, and the local
  patch exposes PR #262's `launch.hotReload` + `applyDeltas` request with the vendored
  `ncdbhook.dll`. Scope limits of the local EnC path: method-body edits in a single source file
  (signature/type/member/usings/attribute edits and new types are rejected with real Roslyn
  diagnostics); original source is used when the source file exists, otherwise the original
  module is decompiled whole as baseline source; active-frame remap uses `oldILOffset`, matching
  simple single-method body edits.
- Unwind to Frame: `ICorDebugThread` has no `SetActiveFrame` member (attempting
  `pThread->SetActiveFrame(pFrame)` fails to compile with `no member named 'SetActiveFrame' in
  'ICorDebugThread'`); `ICorDebugStackWalk::SetContext` only changes the walker and does not alter
  the target thread; calling `ICorDebugILFrame::CanSetIP` on a caller (non-leaf) managed frame
  returns `HRESULT 0x80131311` (`CORDBG_E_SET_IP_NOT_ALLOWED_ON_NONLEAF_FRAME`) and leaves the
  stack/IP unchanged. ClrMD is read-only diagnostics with no thread/stack control API. There is
  no real engine operation to call, so the UI stays capability-gated with the honest error above.
