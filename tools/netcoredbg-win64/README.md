# netcoredbg (vendored Windows x64 build)

This directory contains the official Windows x64 netcoredbg release (tag `3.2.0-1092`,
`netcoredbg.exe --version` reports `NET Core debugger 3.2.0-1 (9744e1f, Release)`), used by the
Windows publish of `DnSpy.Extension.Debugger` as the Debug Adapter Protocol backend.

- Upstream release: https://github.com/Samsung/netcoredbg/releases/tag/3.2.0-1092
  (`netcoredbg-win64.zip`)
- License: MIT, Copyright (c) 2017 Samsung Electronics Co., LTD (see `LICENSE` in this directory)
- Files: `netcoredbg.exe`, `dbgshim.dll`, `ManagedPart.dll`, `Microsoft.CodeAnalysis*.dll`
- This is the unpatched upstream build. Unlike the Linux build in `tools/netcoredbg/`, it has no
  local `dap-goto.patch`: it does not advertise or implement `gotoTargets`/`goto`, Edit and
  Continue (`applyDeltas`), `freezeThread`/`thawThread`, `readMemory` or `disassemble`.
  `DapDebuggerService` queries adapter capabilities at `initialize` and capability-gates those
  operations with honest unsupported results; launch/attach, breakpoints, stepping, threads,
  stack frames, scopes, variables, evaluation, mutation, modules and detach work normally.

The build is copied to the Debugger extension output under `tools/netcoredbg/` when the target
RID is Windows (`win-x64`/`win-arm64`) or when building on Windows, so
`DapDebuggerService.FindNetCoreDbgPath()` locates `netcoredbg.exe` beside the assemblies. It can
be overridden with `NETCOREDBG_PATH` (file or directory).
