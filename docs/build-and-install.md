# Build and install

## Commands

```bash
./build.sh                                  # Release build, all test suites in parallel, publish artifacts/dnspy for host RID
./build.sh -c Debug --no-publish            # faster local build + parallel test suites
dotnet build dnSpy.slnx                     # app/CLI/extensions only; tests, TearHost and samples are excluded from the default solution build
./build.sh --runtime win-x64 --self-contained --no-tests  # cross-publish self-contained Windows artifacts (dnSpy.exe, dnspy-cli.exe)
./build.sh --runtime win-x64 --no-self-contained --no-tests # cross-publish framework-dependent Windows artifacts
./scripts/package-release.sh              # test gate + all 4 Release archives (Linux/Windows x64, self-contained/framework-dependent) + SHA256SUMS
./scripts/package-release.sh --skip-tests # build/package archives without rerunning tests
dotnet test tests/DnSpy.Core.Tests/DnSpy.Core.Tests.csproj
dotnet test tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj
dotnet test tests/DnSpy.App.Tests/DnSpy.App.Tests.csproj
dotnet test tests/DnSpy.App.Tests/DnSpy.App.Tests.csproj --filter FullyQualifiedName~EditCodeWindowTests
./scripts/smoke.sh                          # CLI + exported project build + Xvfb UI automation
./scripts/render-screenshots.sh             # regenerate docs/screenshots (Xvfb)
./scripts/run-tear-models.sh                # Tear model tests (tests/tear) against headless CodeView
# (one-time: (cd tests/tear && bun install); Tear CLI needs Bun on PATH)
```

`dnSpy.slnx` marks the test projects, `DnSpy.App.TearHost` and both sample projects with `<Build Solution="*|*" Project="false" />`, so `dotnet build dnSpy.slnx` and solution restore skip them. `./build.sh` explicitly restores/builds the sample fixtures and test projects when tests run (the two sample fixtures build in parallel, then test projects with `--no-dependencies` so shared sample outputs are not built concurrently); `scripts/run-tear-models.sh`, `scripts/smoke.sh` and `scripts/render-screenshots.sh` build their own fixtures. Build tests/samples explicitly when verifying warnings: a clean solution build alone covers only src projects.

When publish runs without tests (`./build.sh --no-tests`, used by `scripts/package-release.sh` and the CI artifact matrix), `build.sh` skips the solution-wide restore/build and lets the App/CLI `dotnet publish` dependency graphs build what they need; `Build/AppHostPatcher` is built on demand. When tests run, `scripts/run-app-tests.sh` defaults to `nproc` shard processes (capped at 8), balances test classes using the measured per-test weight table, and `scripts/smoke.sh` builds the samples and app in parallel before building the CLI with `--no-dependencies`.

## Published layout

`./build.sh` publishes into `artifacts/dnspy/` with the apphost launchers at the top level and
everything else under `bin/`:

- Linux publish: `artifacts/dnspy/dnSpy`, `artifacts/dnspy/dnspy-cli` and `artifacts/dnspy/bin/`.
- Windows publish: `artifacts/dnspy/dnSpy.exe`, `artifacts/dnspy/dnspy-cli.exe` and
  `artifacts/dnspy/bin/`.
- `bin/` contains the managed DLLs, `*.deps.json`, `*.runtimeconfig.json`, `tools/netcoredbg/`,
  `ilasm`/`ilasm.exe`, `README.md` and `LICENSE`.
- Published artifacts exclude example extension output (`DnSpy.Extension.Examples.*` and any
  `Examples` directory). Normal builds and tests still build and load the examples; publish runs
  pass `-p:IncludeExampleExtensions=false` to the App/CLI projects, and `build.sh` prunes and
  verifies `artifacts/dnspy` before finishing. `scripts/package-release.sh` verifies both the
  staged publish tree and each archive listing contain no example extension output.
- The build tool `Build/AppHostPatcher` (built as part of `dnSpy.slnx`) patches each apphost's
  embedded DLL path to `bin/<assembly>.dll` (`bin\<assembly>.dll` on Windows), so the launchers
  can be launched from the top level while the dependencies stay in `bin/`.

Automation scripts run under `xvfb-run` via `dotnet src/DnSpy.App/bin/Debug/net11.0/dnSpy.dll
--automation automation/smoke.txt` (the apphost binary works as well once built). See
`docs/AUTOMATION.md` for the full command reference. The CLI lives at
`src/DnSpy.Cli/bin/Debug/net11.0/dnspy-cli` (`dnspy-cli mcp` starts the stdio MCP server; decompile/export support C#/VB/IL, indent/thread options and legacy decompiler flags; see `src/DnSpy.Cli/README.md`).

The classic extension compatibility contract shims under `src/LegacyCompat/` are project
references of `DnSpy.App` and appear in `dnSpy.slnx`; they are copied next to the app as
`System.ComponentModel.Composition.dll`, `dnSpy.Contracts.Logic.dll`,
`dnSpy.Contracts.DnSpy.dll` and the lightweight `PresentationFramework.dll` control/model shim so
classic `.x.dll` extensions resolve their contract references.

