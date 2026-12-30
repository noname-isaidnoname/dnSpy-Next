# Architecture

## Repository layout

- `src/DnSpy.Core/` — UI-free engine: metadata/workspace (`AssemblyWorkspace`, `LoadedAssembly`,
  lazy explorer tree), C#/IL decompilation (`DecompilerService`), metadata overview/resources
  (`MetadataService`), search (`Search/AssemblySearchService`), analysis
  (`Analysis/AssemblyAnalyzer`), project export (`Export/ProjectExporter`), syntax highlighting and
  text search (`Text/`), metadata rename + in-memory edit tracking + Save As
  (`Editing/AssemblyEditor`).
- `src/DnSpy.Extensions.Abstractions/` — extension contracts (`IDnSpyExtension`, capability
  interfaces for analyzer, string searcher, IL assembly, C# editor, scripting, BAML, debugger, MCP)
  and `ExtensionRegistry`.
- `src/Extensions/DnSpy.Extension.*/` — one project per rebuilt extension:
  - `Analyzer` (wraps Core analyzer), `StringSearcher` (IL string literals via Core search),
    `AsmEditor` (Microsoft ILAsm 11 wrapper, Roslyn C# compile/merge engine, rename/Save As),
    `Scripting` (stateful Roslyn C# Interactive), `BamlDecompiler` (ported BAML reader ->
    XAML writer), `Debugger` (process explorer/launch/diagnostics plus full DAP client backed by
    platform-matching vendored `tools/netcoredbg` / `tools/netcoredbg-win64`), `Mcp` (stdio JSON-RPC MCP server), `Examples` (two SDK samples).
- `src/DnSpy.App/` — Avalonia desktop app: `ViewModels/`, `Views/`, `Controls/` (`CodeView` custom
  read-only renderer, `EditableCodeView` AvaloniaEdit wrapper), `Services/ThemeManager` +
  `ExtensionHost`, `Automation/AutomationRunner` (headless scripted UI automation), `Assets/Icons`.
- `src/DnSpy.Cli/` — `dnspy-cli` headless CLI: info/list/decompile/il/metadata/search/analyze/
  export/tokens/mcp.
- `src/DnSpy.App.Tests` (Avalonia.Headless + xunit v3) and `tests/DnSpy.Extensions.Tests` and
  `tests/DnSpy.Core.Tests` (xunit 2).
- `samples/DnSpy.SampleLibrary` (rich C# sample), `samples/DnSpy.SampleConsole` (debuggee).
- `automation/*.txt` scripts + `docs/screenshots/`; `scripts/smoke.sh`,
  `scripts/render-screenshots.sh`, `build.sh`.
- `Build/AppHostPatcher/` — build tool that rewrites published apphosts (`dnSpy`,
  `dnSpy.exe`, `dnspy-cli`, `dnspy-cli.exe`) to load their DLLs from the `bin/` subdirectory.
- `tools/netcoredbg/` vendored Linux MIT netcoredbg 3.2.0-1092 and `tools/netcoredbg-win64/`
  official Windows x64 netcoredbg 3.2.0-1092; NuGet packages
  `runtime.linux-x64.Microsoft.NETCore.ILAsm` and `runtime.win-x64.Microsoft.NETCore.ILAsm`
  (plus arm64 variants) supply `ilasm`/`ilasm.exe`.


## Architecture notes

- `LoadedAssembly` owns a dnlib `ModuleDefMD` and lazy `AssemblyTreeNode` tree. `IsDirty` means
  unsaved metadata edits; `HasInMemoryEdits` means the live dnlib module differs from the file on
  disk. Renames and C#/IL edits set both/refresh the tree. `GetInMemoryModuleBytes()` serializes a
  cached snapshot; all PE consumers (`DecompilerService`, `ProjectExporter`, metadata overview) must
  use it when non-null, otherwise they silently read stale disk metadata.
- C# editing flow: `EditCodeWindow` -> `ICSharpEditorService.CreateTypeSource` (decompile target
  type with ICSharpCode.Decompiler) -> `EditableCodeView` (AvaloniaEdit, code colorizer driven by
  Core `Text.HighlightedDocument`) -> `CompileAndApplyAsync` (Roslyn compilation with TPA + target
  snapshot + direct dependency refs) -> `CSharpEditorMergeEngine` clones/merges fields, methods, IL
  bodies, exception handlers, properties/events, nested compiler-generated types and attributes into
  the live dnlib module while preserving existing tokens -> `HandleCodeEditAppliedAsync` refreshes
  explorer/documents. Save via Save Assembly dialog / `AssemblyEditor.SaveAs`.
- Whole-module IL editing flow: F6 opens editable IL from `DecompilerService.DecompileAssembly(IL)`;
  Ctrl+S runs `SaveAssemblyIlAsync`: AsmEditor `ILAssemblyService` invokes native Microsoft ILAsm,
  writes a `.bak` next to the assembly, atomically replaces the file and reloads the workspace.
- DAP debugging: `DnSpy.Extension.Debugger.DapDebuggerService` spawns
  `tools/netcoredbg/netcoredbg` (`netcoredbg.exe` on Windows) `--interpreter=vscode`, speaks LSP-style `Content-Length` framed JSON DAP over stdio, and exposes
  launch/attach, breakpoints, stepping, threads, stack, scopes, variables, evaluate, set variable.
  `DebuggerWindow` (App) is the UI on top of `IDapDebuggerService`.
- Extension discovery: `ExtensionHost.Discover()` loads known `DnSpy.Extension.*` assemblies,
  scans `DnSpy.Extension.*.dll` next to the app and `extensions/*.dll`, and initializes every
  `IDnSpyExtension` through `ExtensionRegistry`. Features appear in Settings/Extensions and Output.
- BAML: `IBamlDecompilerExtension` detects `.baml` / `.g.resources` bundles on dnlib resources and
  converts real BAML records to XAML; `MainWindowViewModel.OpenResourceAsync` opens a XAML document
  when decompilation succeeds and falls back to the raw resource preview with a warning otherwise.
  Advanced search parses `.resources` containers through `ResourceElementCodec` (strings, byte/stream
  text, serialized payload text, DateTime/TimeSpan ticks, element/container names) and uses an
  injected `AdvancedSearchOptions.ResourceDecompiler` delegate so Core stays independent of the BAML
  extension while App supplies real BAML decompilation.
- Shell tool windows: `MainWindowViewModel.ToolWindows` is a generic dock model
  (`ToolWindowItem` + `ToolWindowGroupViewModel`) with four sides (Left/Right/Top/Bottom), arbitrary
  groups per side, per-side orientation, group movement/splitting/merging, persisted `GroupIndex`,
  and `MainWindow.ToolWindows.cs` rendering tab strips, splitters, and context menus dynamically.
  Inactive views stay attached in the hidden `ToolWindowPool` so control state survives side/group
  changes and automation can still query them. Legacy `Is*TabVisible`/`SelectedBottomTab` members
  route through the same model.
- REPL: each language has an independent `ReplSessionViewModel` (`CSharpRepl`, `VisualBasicRepl`)
  owns script text, history, output, wrap state, and running state; `ReplPanelView` binds its inner
  panel to its session, and `MainWindowViewModel` exposes the legacy `Script*/Repl*` properties as
  compatibility aliases for the active session. Ctrl+Alt+N shows C# Interactive and Ctrl+Alt+I shows
  Visual Basic Interactive.
- Portable PDB/source link: `PortablePdbFile` loads embedded Portable PDBs
  (`DebugDirectoryEntryType.EmbeddedPortablePdb`), external `.pdb`/`.dll.pdb` files, and Source
  Link JSON custom debug info (`CC110556-A091-4D38-9FEC-25AB9A351A6A`); local-name search, the
  analyzer source map, and the IL disassembler share it. Resource accessor navigation resolves
  generated `Properties.Resources` getters/properties to the target resource through
  `ResourceAccessorResolver`, including Assembly Explorer and code-document context menus.
- UI copy describes the app as an independent cross-platform rebuild (Welcome, About dialog,
  Settings > About), not Linux-only or built from scratch. Settings notes and debugger
  memory/disassembly hints describe the ClrMD/Iced fallbacks instead of claiming memory reads are
  unavailable; the Visual Basic Interactive settings page binds `ReplVb*`. Owned AXAML labels stay
  localized through `Recreated_NNNN` keys in `Resources/Locales/dnSpy.Resources.en.xml`.

