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
- UI copy describes the app as an independent cross-platform rebuild (Welcome, About dialog,
  Settings > About), not Linux-only or built from scratch. Settings notes and debugger
  memory/disassembly hints describe the ClrMD/Iced fallbacks instead of claiming memory reads are
  unavailable; the Visual Basic Interactive settings page binds `ReplVb*`. Owned AXAML labels stay
  localized through `Recreated_NNNN` keys in `Resources/Locales/dnSpy.Resources.en.xml`.
- Settings: `SettingsService` persists the flat `AppSettings` model plus nested per-target
  `BackgroundImageProfiles` and Masm/Nasm/Gas `DisassemblyCodeStyleSettings`. `ThemeManager`
  provides built-in Dark/Light/Blue/HighContrast palettes; High Contrast is hidden from menus and
  the Options theme combo unless `ShowAllThemes` is set (or the OS requests high contrast) and is
  selectable by `HighContrast`, `hc` or its baseline GUID. `ThemeManager.ApplyUiFont` drives the
  `UiFontFamily`/`UiFontSize` resources consumed by `Styles/Controls.axaml` so the UI font category
  applies app-wide, while Output and Hex fonts have their own persisted families and sizes.
- Background images: `BackgroundImageService` holds one profile per target (`DocumentViewer`,
  `REPL`, `CodeEditor`, `Logger`, `Hex Editor`, `Default`), resolves files/folders and theme
  filters (`d|path`, `l|path`, `theme=Name|path`), rotates on a DispatcherTimer when configured,
  and renders via `Draw(context, bounds, target)` from `CodeView`, `EditableCodeView`,
  `ReplEditorView`, `BackgroundImageHost` (Output/REPL) and `HexView`. The Options page previews
  the selected profile through the same renderer.
- Disassembler: `DisassemblerSettings` carries the active syntax plus full Masm/Nasm/Gas style
  objects, content flags (`ShowCode`, `ShowILCode`, address/bytes/labels/blank-line) and
  `OpenNewTab`. `X86DisassemblyFormatter` maps them to Iced `MasmFormatter`/`NasmFormatter`/
  `GasFormatter`; `NativeDisassembler` (Debugger disassembly pane) formats decoded instructions
  through `DisassemblerSettingsStore.Current`, and `DebugCodeIntegrationService.GoToDisassemblyAsync`
  consumes `ShowCode`/`ShowILCode`/`OpenNewTab` when falling back to a managed code/IL document.
- File loading: `AssemblyLoadOptions.UseMemoryMappedIO` selects memory-mapped vs in-memory
  `ModuleDefMD` loading in `AssemblyWorkspace` (exposed as `LoadedAssembly.LoadedWithMemoryMappedIO`);
  `HexDocument.FromFile(path, useMemoryMappedIO)` mirrors the same choice for hex views
  (`HexDocument.IsMemoryMapped`, bound through `HexView.UseMemoryMappedIO`). Both read the
  Environment > General setting.
- Compiler: C# options come from `MainWindowViewModel.CreateCSharpCompileOptions()`; Visual Basic
  options use `VisualBasicCompileOptions` (Abstractions) from
  `MainWindowViewModel.CreateVisualBasicCompileOptions()`, backed by the persisted
  `VisualBasicCompiler*` settings page for the VB edit/compile path.

