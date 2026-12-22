# netcoredbg (vendored Linux x64 build)

This directory contains the Samsung netcoredbg release `3.2.0-1092` Linux amd64 build
(`netcoredbg --version` reports `NET Core debugger 3.2.0-1 (9744e1f, Release)`), used by
`DnSpy.Extension.Debugger` as the Debug Adapter Protocol backend.

- Upstream: https://github.com/Samsung/netcoredbg (tag `3.2.0-1092`)
- License: MIT, Copyright (c) 2017 Samsung Electronics Co., LTD (see `LICENSE` in this directory)
- Files: `netcoredbg`, `libdbgshim.so`, `ManagedPart.dll`, `Microsoft.CodeAnalysis*.dll`

The build is copied to the Debugger extension output under `tools/netcoredbg/` so
`DapDebuggerService.FindNetCoreDbgPath()` can locate it beside the assemblies, or it can be
overridden with `NETCOREDBG_PATH`.

Note: on .NET 11 targets the runtime's `libmscordaccore.so` needs the system
`libunwind-x86_64.so.8` symbols in the global scope; `DapClient` preloads it into netcoredbg
via `LD_PRELOAD` on Linux. See the extension README for details.

## Verified DAP capability limits (3.2.0-1092)

`DapDebuggerService` probes/uses these requests only when the adapter advertises them; the
vendored build advertises `supportsReadMemoryRequest=false`, `supportsDisassembleRequest=false`,
`supportsGotoTargetsRequest=false`, `supportsEditAndContinue=false` and
`supportsUnwindToFrame=false`, and returns the following real errors (netcoredbg 3.2.0-1092,
Linux amd64):

| Request | Adapter response | Fallback / behavior |
| --- | --- | --- |
| `readMemory` | `Failed command 'readMemory' : 0x80004001` | Read-only ClrMD attach to the debuggee PID (`DataTarget.AttachToProcess(pid, suspend:false)`) and real `DataReader.Read` bytes. |
| `disassemble` | `Failed command 'disassemble' : 0x80004001` | ClrMD reads process memory at the frame instruction pointer (DAP `instructionPointerReference` or ClrMD stack walk) and Iced.Intel decodes x86/x64 bytes. |
| `gotoTargets` / `goto` | `Failed command 'gotoTargets' : 0x80004001` | Set Next Statement stays unsupported and is never simulated with temporary breakpoints. When no native IP exists, the Disassembly pane shows managed IL explicitly labelled `IL (managed)`. |
| `unwindToFrame` / EnC | Not a DAP request (no capability flag) | Honest unsupported status from the `IDapExtendedDebuggerService` contract; no fake state changes. |

Stack frames from this adapter omit `instructionPointerReference`; `ClrMdMemoryService` resolves
the real native IP by walking managed frames on the DAP OS thread id. ClrMD reads still require
the `libunwind-x86_64.so.8` preload on .NET 11 targets (handled in `ClrMdMemoryService` as well).
