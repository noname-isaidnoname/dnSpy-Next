# Architecture

## Repository layout

- `src/DnSpy.Core/` — UI-free engine: metadata/workspace (`AssemblyWorkspace`, `LoadedAssembly`,
  lazy explorer tree), C#/Visual Basic/IL decompilation (`DecompilerService`, `VisualBasicAstPrinter`), metadata overview/resources
  (`MetadataService`), search (`Search/AssemblySearchService`), analysis
  (`Analysis/AssemblyAnalyzer`), project export (`Export/ProjectExporter`), syntax highlighting and
  text search (`Text/`), metadata rename + in-memory edit tracking + Save As
  (`Editing/AssemblyEditor`).
- `src/DnSpy.Extensions.Abstractions/` — extension contracts (`IDnSpyExtension`, capability
  interfaces for analyzer, string searcher, IL assembly, C# editor, scripting, BAML, debugger, MCP)
  and `ExtensionRegistry`.
- `src/LegacyCompat/` — classic dnSpy extension compatibility shims: `System.ComponentModel.Composition`
  MEF attributes, `dnSpy.Contracts.Logic`/`dnSpy.Contracts.DnSpy` contracts (extension lifecycle,
  menus/contexts, toolbars/tool windows, tree nodes, document tabs, app window/status/info bar,
  output/settings/dialogs, theme/service locator, metadata node types, `IWpfCommandService`) and a
  lightweight `PresentationFramework.dll` programmatic WPF control/model shim (TextBlock, TextBox,
  Button, CheckBox, ComboBox, ListBox, StackPanel, Grid, etc.). It does not implement XAML/BAML
  `Application.LoadComponent` loading.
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
  export/tokens/mcp, including C#/VB/IL languages, `--spaces`, `--threads`, `--option` and
  dnSpy.Console-compatible decompiler flags.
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
- Debugging: `DnSpy.Extension.Debugger.MultiEngineDebuggerService` routes each target to a real
  engine: .NET launches through `DapDebuggerService` (spawns `tools/netcoredbg/netcoredbg`,
  `netcoredbg.exe` on Windows, `--interpreter=vscode`, LSP-style `Content-Length` framed JSON DAP
  over stdio), .NET Framework/Unity/Unity Connect use `MonoDebuggerService` over the ported
  `Mono.Debugger.Soft` soft-debugger protocol on Unix, and Windows .NET Framework uses
  `CorDebugDebuggerService` over the native ICorDebug API through the Windows-only ClrDebug
  package. `DebuggerExtension.CreateDebugSession(engineId)` creates independent sessions.
  Services implement launch/attach, breakpoints (conditions, hit counts, tracepoints, labels,
  function and module breakpoints, XML import/export in the baseline `<settings>` format),
  stepping, threads, stack with function offset/language display, scopes/variables, C# and
  translated Visual Basic evaluation, set variable/expression, memory read/write, disassembly,
  modules, exception settings and Edit and Continue where the engine supports it.
  `DebuggerWindowViewModel` owns multiple editable `MemoryBufferViewModel` windows per process
  (HexView buffer write-back through DAP `writeMemory`/ICorDebug with OS process-memory fallback,
  find/copy/save and background image), per-process stepping/attach/detach/terminate, Autos and
  Static Fields from live engine scopes/static fields, Process/Threads/Modules panes, call stack
  options, evaluator language selection and categorized Output filtering. `DebuggerWindow` (App)
  is the UI on top of `IDapDebuggerService`; settings round-trip runtime/language selections,
  debugger memory font/grouping/ASCII/lower-case/background options and output categories.
- Extension discovery: `ExtensionHost.Discover()` loads known `DnSpy.Extension.*` assemblies,
  scans `DnSpy.Extension.*.dll` next to the app and `extensions/*.dll`, and initializes every
  `IDnSpyExtension` through `ExtensionRegistry`. Features appear in Settings/Extensions and Output.
  Classic dnSpy extensions (`*.x.dll` in the app directory, `Extensions/`, `Extensions/*/` and
  extra directories; gated by `*.x.dll.xml`) are routed to `LegacyExtensionHost`: it loads each
  assembly in an isolated `AssemblyLoadContext` sharing the contract shims, reads MEF-style
  `[Export]`/`[Import]`/`[ImportingConstructor]` metadata and adapts `IExtension`, `IAutoLoaded`,
  `IMenuItem`/`IMenu`, toolbar buttons/objects, `IToolWindowContentProvider`, `IAppSettingsPageProvider`,
  `ITreeNodeDataProvider`, `IDocumentTabContentFactory`, `IDecompilerProvider` and
  `IAppCommandLineArgsHandler` exports into real commands, menus, panels, explorer nodes,
  documents, decompilers and legacy per-extension settings. Context-menu items receive the live
  `ExtensionContextMenuContext` and bridged `GuidObjects` (selected `TreeNodeData[]`/`IMDTokenNode`,
  `GUIDOBJ_TREEVIEW_NODES_ARRAY_GUID`, document node/token `TextReference`, and `IDocumentViewer`).
  Classic toolbars render real `IToolBarObject.GetUIObject` controls (or a visible diagnostic for
  unsupported objects), `IDsToolWindowService.Close` hides the docked tool window, and classic
  settings/tool-window UI objects adapt to interactive Avalonia controls (Avalonia controls,
  programmatic WPF shim controls, or interactive property grids; unsupported objects produce a
  visible warning instead of a silent placeholder). `IMessageBoxService` uses the host dialog service
  (`Ask` prompts even without a default; non-interactive hosts log and return the default/first
  button). Host services include `IAppWindow`, `IDocumentTreeView`, `IDocumentTabService`,
  `ITreeViewService`, `IWpfCommandService`, `IThemeService`, `ISettingsServiceFactory`,
  `IServiceLocator`, `IOutputService`, `IMessageBoxService`, `IDsToolWindowService`, settings,
  output and command-line services. Old `.dntheme` files are loaded from the app `Themes` folder and
  classic `%APPDATA%/dnSpy/Themes`.
- Legacy XML migration: `LegacySettingsImporter` reads the real classic `dnSpy.xml` schema
  (`<settings><section _="GUID" ...>`, `©XXXX` escapes) and maps themes, fonts, language,
  explorer/search/analyzer/string-searcher/UI/window/tool-window layout, saved file lists/tabs,
  bookmarks, debugger settings/breakpoints/module breakpoints/exceptions/watches/call stack/output
  logger, and old C#/IL decompiler options. Classic saved `<Tab>` entries from `<Path>/<Content>`,
  `<UI>` and `<TabUI>` map NodePathName chains to assembly/node/token/language/document kind/zoom
  and caret/top-line character offsets that are converted to line/column/scroll after the documents
  reopen; auto-loaded `<File>` entries remain accepted. Old High Contrast imports as the selectable
  `hc` theme id. `SettingsService.Load` auto-imports the legacy XML
  once for the default first-run profile (and a `dnSpy.xml` placed in the active profile), then
  persists `settings.json`; `--import-settings <path>`, `--settings-file <dnSpy.xml>` and
  `SettingsService.ImportLegacySettings` provide explicit imports. Classic exported bookmark XML
  (`<settings><section _="EAA1BE38-...">`) is accepted by bookmark import.
- Windows parity: `JitDebugService` implements the AeDebug `-p/-e/--jdinfo` contract (bare-hex
  `--jdinfo` address, Windows `ReadProcessMemory` of `JIT_DEBUG_INFO` and event signaling, graceful
  warnings elsewhere) and still attaches through the DAP debugger. File ▸ Restart as Administrator
  prompts through `DocumentSaver` (aborting on Cancel/failed save), then launches through
  `WindowsElevationService` (ShellExecute `runas`, hidden when elevated on Windows, graceful
  unsupported message elsewhere) and force-closes only after a successful launch. `GacCatalog`
  scans runtime/TPA/shared frameworks on all platforms plus classic .NET Framework/Mono GAC roots
  (including `<root>/<AssemblyName>/<version>__<publicKeyToken>/<Assembly>.dll`), reference
  assemblies and `FileLists` on Windows; non-managed DLLs are skipped unless the classic GAC
  directory layout provides the fallback identity. It backs Open from GAC, Add Assembly Reference
  (GAC) and Open List built-in lists. `SettingsDialog` registers each classic extension settings
  page once and calls each provider's `Save`/`OnApply` once.
  `WindowsShellIntegrationService` registers/removes `HKCU\Software\Classes\.{exe,dll,netmodule,winmd}\shell\Open with dnSpy\command`
  (recording/restoring ProgIds it creates) and is exposed by the Environment ▸ General
  "Windows Explorer integration" checkbox.
- BAML: `IBamlDecompilerExtension` detects `.baml` / `.g.resources` bundles on dnlib resources and
  converts real BAML records to XAML; `MainWindowViewModel.OpenResourceAsync` opens a XAML document
  when decompilation succeeds and falls back to the raw resource preview with a warning otherwise.
- Save/close safety: `Services/DocumentSaver` (port of AsmEditor's `DocumentSaver`) asks
  Save / Don't Save / Cancel for modified documents and assemblies and routes saves through
  `SaveModuleDialog`, the modal Save Multi-Module dialog (per-item `ModuleSaveOptions` editor and
  validation), the Save Hex options dialog, or Save Code. File/Window menu Close and Close Tab
  (`CloseDocumentCommand`), tab context close / close-others / close-all-tabs / close-all-groups,
  tab group close, `WindowsDialog` Close Window, close/remove assembly/netmodule, reload, close all
  documents/assemblies and window close all go through it; `SaveAllAsync` saves modified documents
  then routes dirty assemblies through the same options dialogs.
- Resources: the explorer tree enumerates `.resources` children as `ResourceElementRef` nodes.
  Saving follows baseline node accessors: selected elements save only their own payload (raw =
  BinaryWriter-style serialized bytes, deserialized = extracted serialized-image/ImageListStreamer
  data, BAML -> XAML, or text/primitive bytes), while container deserialized saves enumerate child
  elements and raw saves the `.resources` bytes. Serialized images (`SerializedImageUtilities`)
  and ImageListStreamer payloads (`ImageListStreamerCodec`) are created/validated cross-platform;
  resource previews decode images/ImageList frames and JSON/text/XML into the document viewer with
  an inline Save button. Resource element/image settings dialogs keep the opening element snapshot
  in their view models; Reset restores those original values instead of the current edits.
- Advanced search parses `.resources` containers through `ResourceElementCodec` (strings, byte/stream
  text, serialized payload text, DateTime/TimeSpan ticks, element/container names) and uses an
  injected `AdvancedSearchOptions.ResourceDecompiler` delegate so Core stays independent of the BAML
  extension while App supplies real BAML decompilation.
- Shell tool windows: `MainWindowViewModel.ToolWindows` is a generic dock model
  (`ToolWindowItem` + `ToolWindowGroupViewModel`) with four sides (Left/Right/Top/Bottom), arbitrary
  groups per side, per-side orientation, group movement/splitting/merging, persisted `GroupIndex`
  plus explicit `GroupOrder` with renumbered item `Order` values, and `MainWindow.ToolWindows.cs`
  rendering tab strips, splitters, and context menus dynamically.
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
- Hex editor: `HexView` renders the full baseline value-format catalog (33 byte/uint/int/float/
  bit formats), offset formats (Hex/0x/&H/h/Decimal), fit-to-width or 8/16/32/48/64 bytes per row,
  local view settings (base/relative offsets, offset bit size, column visibility), show-only/
  show-all byte filtering, column/group separator lines, selection/glyph margins, zoom control and
  Ctrl+wheel zoom, colorization, current line/value/active column/hover-structure highlights,
  encoding-aware ASCII, and optional background image. Keyboard commands cover Go To Position
  (Ctrl+G), Go To Metadata (Ctrl+M), Select (Ctrl+L), Save Selection (Ctrl+Alt+S), Select File/
  Nested File/Structure chords, relative positions (Ctrl+R), Show Only Selected/All Bytes, Refresh
  (F5), Go To Code or Structure (F12), Follow Field Value Reference (Ctrl+F12), incremental search
  (Ctrl+I), and full Copy/Paste Special formats and chords (including 7-bit length-prefixed strings
  and ECMA-335 compressed metadata blobs). Multi-key chords expire after two seconds, clear on
  focus loss/document switch, and only complete with compatible second-key modifiers; expired
  keys pass through normally. `HexStructureMap` builds PE headers, sections,
  metadata streams/tables/heaps, resources and method/field ranges, resolves field references and
  provides Editable flags/enum metadata/PE fields used by the context Edit Field submenu.
  `HexMetadataTableWindow`/`HexMetadataTableView` expose metadata table rows with table selection,
  selection-aware sort, copy/paste records, Go to RID and Show in Hex Editor. Hex Editor settings
  live on General (`hexeditor.default`), Scroll Bars (`hexeditor.scrollbars`) and Advanced
  (`hexeditor.advanced`) pages in `SettingsDialog`; `HexLocalSettingsDialog` edits per-view
  options.
- Disassembly tooltips use exact reference spans (`BamlDisassembler.Build` returns `Text` plus
  `References` for record names, resolved Type/Attribute/Assembly/String/Resource IDs and literal
  values); missing target records resolve to deterministic placeholder text instead of failing.
- Metadata/AsmEditor parity: `TypeNameParser`/formatter round-trip every `TypeSig` shape (modreq/
  modopt, pinned, pointers/byrefs, array ranks/sizes/lower bounds, generic instantiations,
  `delegate*` and explicit `fnptr`, generic calling conventions/sentinels); Metadata/IL signature
  editor dialogs share those models and `IlSignatureEditors` creates/updates MemberRef,
  MethodSpec, TypeSpec and StandAloneSig rows in a cloned module before swapping. `ModuleMerger`
  imports all resources, complex marshal descriptors, declarative security/custom attributes,
  exports/overrides, initializes embedded types and copies portable PDB/sequence points.
  `IlMethodEditor.RemoveInstructionsAndAddPops` resolves generic method instantiations before
  emitting default-value pushes. Visual Basic edit-code uses the shared edit window/decompiler/
  compile/merge flow through `IVisualBasicEditorService`/`VisualBasicEditorAdapter`; the Add New
  NetModule flow validates name/MVID/CLR version through `NetModuleOptionsDialog`.
- UI copy describes the app as an independent cross-platform rebuild (Welcome, About dialog,
  Settings > About), not Linux-only or built from scratch. Settings notes and debugger
  memory/disassembly hints describe the ClrMD/Iced fallbacks instead of claiming memory reads are
  unavailable; the Visual Basic Interactive settings page binds `ReplVb*`. App UI text uses
  `Localization.T` or `{DynamicResource Loc_*}` catalog keys in
  `Resources/Locales/dnSpy.Resources.en.xml`; all 14 non-English locale catalogs have complete
  5,146-key and placeholder parity with English, and `LocalizationCatalogTests` enforces key
  completeness, placeholders, translation ratios and an explicit technical-identical allowlist.
  Remaining literal AXAML values are intentional technical identifiers/placeholder examples
  (metadata flag names, PE/header field names, token/type examples).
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

