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
