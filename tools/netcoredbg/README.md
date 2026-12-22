# netcoredbg (vendored Linux x64 build)

This directory contains a source-built Linux amd64 netcoredbg based on Samsung netcoredbg tag
`3.2.0-1092` (`netcoredbg --version` reports `NET Core debugger 3.2.0-1 (9744e1f, Release)`),
used by `DnSpy.Extension.Debugger` as the Debug Adapter Protocol backend.

- Upstream: https://github.com/Samsung/netcoredbg (tag `3.2.0-1092`, latest release; upstream
  `master` is the same commit `9744e1f`, so no newer upstream release exists)
- License: MIT, Copyright (c) 2017 Samsung Electronics Co., LTD (see `LICENSE` in this directory)
- Files: `netcoredbg`, `libdbgshim.so`, `ManagedPart.dll`, `Microsoft.CodeAnalysis*.dll`
- Local patch: `dap-goto.patch` (apply with `git apply dap-goto.patch` on tag `3.2.0-1092`)
  adds real DAP `gotoTargets` (resolves source line through the same loaded-module PDB/source
  table as line breakpoints) and `goto` (calls `ICorDebugILFrame::CanSetIP`/`SetIP` on the
  thread's active IL frame, rejecting cross-method targets).
  `supportsGotoTargetsRequest` is advertised as `true`.

The build is copied to the Debugger extension output under `tools/netcoredbg/` so
`DapDebuggerService.FindNetCoreDbgPath()` can locate it beside the assemblies, or it can be
overridden with `NETCOREDBG_PATH`.

The source build succeeded in a scratch directory with `.NET SDK 11.0.101`, `clang 23.1.7`,
CMake 4.5.2 and Unix Makefiles: `cmake .. -DDOTNET_DIR=/usr/share/dotnet` then `make`. A
scratch-only empty `Directory.Packages.props` is needed to stop MSBuild from inheriting an
unrelated central package management file in the scratch parent directory.

Note: on .NET 11 targets the runtime's `libmscordaccore.so` needs the system
`libunwind-x86_64.so.8` symbols in the global scope; `DapClient` preloads it into netcoredbg
via `LD_PRELOAD` on Linux. See the extension README for details.

## Verified DAP capability limits (patched 3.2.0-1092)

`DapDebuggerService` probes/uses these requests only when the adapter advertises them; the
vendored build advertises `supportsReadMemoryRequest=false`, `supportsDisassembleRequest=false`,
`supportsGotoTargetsRequest=true`, `supportsEditAndContinue=false` and
`supportsUnwindToFrame=false`. Real adapter results on Linux amd64:

| Request | Adapter response | Fallback / behavior |
| --- | --- | --- |
| `readMemory` | `Failed command 'readMemory' : 0x80004001` | Read-only ClrMD attach to the debuggee PID (`DataTarget.AttachToProcess(pid, suspend:false)`) and real `DataReader.Read` bytes. |
| `disassemble` | `Failed command 'disassemble' : 0x80004001` | ClrMD reads process memory at the frame instruction pointer (DAP `instructionPointerReference` or ClrMD stack walk) and Iced.Intel decodes x86/x64 bytes. |
| `gotoTargets` / `goto` | Supported by the local patch (`dap-goto.patch`) | Real `ICorDebugILFrame::SetIP`; proven live by `ExtendedDebuggerLiveTests.NetCoreDbg_SetNextStatementWorksLive_UnwindAndEnCReportUnsupported` (jumping from `int sum = a + b;` to `return sum;` skips the assignment and prints `sum=0`). Cross-method jumps fail without moving the IP. No temporary-breakpoint simulation. |
| `unwindToFrame` / EnC | Not a DAP request (no capability flag) | Honest unsupported status from the `IDapExtendedDebuggerService` contract: `Unwind to Frame is not supported by the netcoredbg adapter (DAP has no unwind-to-frame request)` and `Edit and Continue is not supported by the netcoredbg adapter (requires engine ApplyChanges; DAP has no edit-and-continue request)`. |

Stack frames from this adapter omit `instructionPointerReference`; `ClrMdMemoryService` resolves
the real native IP by walking managed frames on the DAP OS thread id. ClrMD reads still require
the `libunwind-x86_64.so.8` preload on .NET 11 targets (handled in `ClrMdMemoryService` as well).

### Upstream blockers for remaining engine operations

- Upstream netcoredbg has no DAP handler for `gotoTargets`/`goto` (open issue
  https://github.com/Samsung/netcoredbg/issues/84); the local patch closes that gap.
- Unwind to Frame: `ICorDebug` exposes stack walking (`ICorDebugStackWalk`) and per-frame
  `GetIP` but no API to pop frames or commit a caller frame as the active execution state;
  ClrMD is read-only diagnostics with no thread/stack control API. There is no real engine
  operation to call, so the UI stays capability-gated.
- Edit and Continue: upstream EnC DAP support is absent (open issue
  https://github.com/Samsung/netcoredbg/issues/214 and open PR
  https://github.com/Samsung/netcoredbg/pull/262). On Linux amd64 `libmscordbi.so` exists and
  CoreCLR compiles `FEATURE_METADATA_UPDATER`/`FEATURE_REMAP_FUNCTION`, and netcoredbg's MI
  protocol has `gdb-set enable-hot-reload 1` + `apply-deltas` backed by
  `ICorDebugModule2::ApplyChanges`; that path requires externally generated Roslyn metadata/IL/PDB
  delta files and `NCDB_DOTNET_STARTUP_HOOK`, and is not a DAP request. The current DAP contract
  carries no metadata delta or delta generator, so EnC stays capability-gated rather than faked.
