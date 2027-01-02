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
  `PresentationFramework.dll` WPF control/model compatibility shim (TextBlock, TextBox, Button,
  CheckBox, ComboBox, ListBox, StackPanel, Grid, bindings, windows/dialogs, MessageBox and a real
  XAML/BAML `Application.LoadComponent` loader backed by `WpfXamlCompatLoader`), `PresentationCore`,
  `WindowsBase`, `System.Xaml` and `System.Windows.Forms` facades (type forwarders, host-routed
  dialogs, and serialized image/ImageList resource codecs), and `Microsoft.VisualStudio.CoreUtility/Text.Data/Text.Logic/Text.UI/
  Text.UI.Wpf` 15.0.0.0 editor contract shims. `LegacyAssemblyLoadContext` maps all shim simple
  names to the default context so real old Example1/Example2 and bundled classic `.x.dll`
  assemblies bind against the rebuilt contracts.
- `src/Extensions/DnSpy.Extension.*/` — one project per rebuilt extension:
  - `Analyzer` (wraps Core analyzer), `StringSearcher` (IL string literals via Core search),
    `AsmEditor` (Microsoft ILAsm 11 wrapper, Roslyn C# compile/merge engine, rename/Save As),
    `Scripting` (stateful Roslyn C# Interactive), `BamlDecompiler` (ported BAML reader ->
    XAML writer), `Debugger` (process explorer/launch/diagnostics plus full DAP client backed by
    platform-matching vendored `tools/netcoredbg` / `tools/netcoredbg-win64`), `Mcp` (stdio JSON-RPC MCP server), `Examples` (two SDK samples used by development builds/tests; excluded from published artifacts).
- `src/DnSpy.App/` — Avalonia desktop app: `ViewModels/`, `Views/`, `Controls/` (`CodeView` custom
  read-only renderer, `EditableCodeView` AvaloniaEdit wrapper), `Services/ThemeManager` +
  `ExtensionHost`, `Automation/AutomationRunner` (headless scripted UI automation), `Assets/Icons`.
- `src/DnSpy.Cli/` — `dnspy-cli` headless CLI: info/list/decompile/il/metadata/search/analyze/
  export/tokens/mcp, including C#/VB/IL languages, `--spaces`, `--threads`, `--option`,
  classic GAC lookup (`--gac-file`, `--user-gac`, `--no-gac`), export flags (`--sdk-project`,
  `--no-sln`, `--sln-name`, `--slnx`, `--vs`, `--project-guid`, `--no-resources`, `--no-resx`,
  `--no-baml`, `--no-stdlib`, `-r`/`--recursive`, `--output-dir`) and dnSpy.Console-compatible
  decompiler flags (including `--member-order`, `--max-array-elems`, `--max-string-length`, IL
  `--comments`/`--bytes`/`--pdb-info`). Target syntax accepts `--type`/`-t`, `--method`,
  `--field`, `--property`, `--event`, `--token`/`--md`, `--whole`; member tokens after
  `Type::` must belong to the declaring type and requested member kind.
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
  use it when non-null, otherwise they silently read stale disk metadata. `MarkSaved(path)` clears
  both flags, adopts the saved path (updating module locations, workspace path index, resolver
  search directories and the explorer tree), and refreshes path-dependent state such as bookmarks,
  metadata history snapshot paths and open hex-document paths; `SaveAs`/Save Module to a different
  path and Hex save to a different path both adopt that path, including for newly created in-memory
  assemblies.
- C# editing flow: `EditCodeWindow` -> `ICSharpEditorService.CreateTypeSource` (decompile target
  type with ICSharpCode.Decompiler) -> `EditableCodeView` (AvaloniaEdit, code colorizer driven by
  Core `Text.HighlightedDocument`) -> `CompileAndApplyAsync` (Roslyn compilation with TPA + target
  snapshot + direct dependency refs) -> `CSharpEditorMergeEngine` clones/merges fields, methods, IL
  bodies, exception handlers, properties/events, nested compiler-generated types and attributes into
  the live dnlib module while preserving existing tokens -> `HandleCodeEditAppliedAsync` refreshes
  explorer/documents. Save via Save Assembly dialog / `AssemblyEditor.SaveAs`.
- Whole-module IL editing flow: F6 opens editable IL from `DecompilerService.DecompileAssembly(IL)`;
  Ctrl+S runs `SaveAssemblyIlAsync`: AsmEditor `ILAssemblyService` invokes native Microsoft ILAsm,
  writes a `.bak` next to the assembly (when it exists), atomically replaces the file, and reloads
  through the non-prompting atomic reload path while the editable IL document is still dirty. The
  dirty document is never routed through `DocumentSaver` recursively, so the backup cannot be
  overwritten by a nested save. Reload failure restores the backup (or removes a newly written
  file) and leaves the live assembly, its documents and all unrelated tabs untouched.
- Debugging: `DnSpy.Extension.Debugger.MultiEngineDebuggerService` routes each target to a real
  engine: .NET launches through `DapDebuggerService` (spawns `tools/netcoredbg/netcoredbg`,
  `netcoredbg.exe` on Windows, `--interpreter=vscode`, LSP-style `Content-Length` framed JSON DAP
  over stdio), .NET Framework/Unity/Unity Connect use `MonoDebuggerService` over the ported
  `Mono.Debugger.Soft` soft-debugger protocol on Unix (Mono accepts `mono [options] target [args]`,
  and Unity Connect launches without a program file), and Windows .NET Framework uses
  `CorDebugDebuggerService` over the native ICorDebug API through the Windows-only ClrDebug
  package. Attach routing uses the full `DebuggerAttachRequest` (engine id, Mono/Unity agent
  address/port, suspended flag, Mono executable) supplied by the Attach to Process dialog or
  detected portably from process modules (Windows `coreclr.dll`/`clr.dll`/`mono.dll`/`UnityPlayer.dll`)
  and `/proc` on Linux; `DebuggerExtension` shares one `DebuggerConfigurationHub` across all
  sessions so line/function/module breakpoints and exception settings propagate to live processes
  and new engines. Services implement launch/attach, breakpoints (enabled state, conditions,
  WhenChanged, filters, hit counts, tracepoints, labels, function and module breakpoints with true
  module-load/entry pause semantics, XML import/export in the baseline `<settings>` format),
  stepping (Just My Code honored by DAP/CorDebug), threads, stack with function offset/language
  display and file-name module identity, separate Locals/Arguments scopes, C# and translated Visual
  Basic evaluation, set variable/expression, memory read/write, disassembly, modules, baseline
  exception filtering (per-type filters/conditions, ignore-unhandled, break-on-all), capability
  flags for goto/EnC/freeze/memory/disassembly, Reload All Method Bodies (supported on DAP/CorDebug,
  honest unsupported on Mono) and Edit and Continue (DAP patched adapter, CorDebug ApplyChanges with
  PDB delta/line-update symbol remap and active-frame RemapFunction; exact managed entry/global
  .cctor break-at semantics on CorDebug).
  `DebuggerWindowViewModel` owns multiple editable `MemoryBufferViewModel` windows per process
  (HexView buffer write-back through DAP `writeMemory`/ICorDebug with OS process-memory fallback,
  find/copy/save and background image), per-process stepping/attach/detach/terminate, Autos and
  Static Fields from live engine scopes/static fields, Process/Threads/Modules panes, call stack
  options, evaluator language selection and categorized Output filtering. `DebuggerWindow` (App)
  is the UI on top of `IDapDebuggerService`; settings round-trip runtime/language selections and
  propagate live from `MainWindowViewModel.DebuggerWindowOptions` to open windows (value
  formatting, SyntaxHighlight, HideDeprecatedError, call stack options, output categories,
  exception/unhandled settings, evaluator/runtime language map, memory background) and launch
  flags are passed through `DapLaunchRequest` including anti-debug/engine options. Modules is a
  docked tool pane bound to `ModulesDialogViewModel` with module/process/AppDomain edit commands
  (F2/Ctrl+D1/D3/D4), and module breakpoints sync to `IDapModuleBreakpointService` for engines
  with true pause-on-load. `DebuggerWindowViewModel` also tracks client-side baseline object IDs
  (`$1`, `$2`, ... with display annotation and evaluate/delete commands) backed by real engine
  evaluation, and wires Disassembler display options through `DisassemblyPresentation` (address/
  bytes columns, labels, blank lines, IL fallback gating and live style refresh).
- Extension discovery: `ExtensionHost.Discover()` loads known `DnSpy.Extension.*` assemblies,
  scans `DnSpy.Extension.*.dll` next to the app and `extensions/*.dll`, and initializes every
  `IDnSpyExtension` through `ExtensionRegistry`. Features appear in Settings/Extensions and Output.
  Classic dnSpy extensions (`*.x.dll` in the app directory, `Extensions/`, `Extensions/*/` and
  extra directories; gated by `*.x.dll.xml`) are routed to `LegacyExtensionHost`: it loads each
  assembly in an isolated `AssemblyLoadContext` that maps `PresentationFramework`/
  `PresentationCore`/`WindowsBase`/`System.Xaml`/`System.Windows.Forms`, all
  `Microsoft.VisualStudio.*` text shims and the `dnSpy.Contracts.DnSpy`/`dnSpy.Contracts.Logic`
  contract shims to the default context and probes companion `.x.dll` dependencies, reads
  MEF-style `[Export]`/`[Import]`/`[ImportingConstructor]` metadata (including field/property
  exports for VS `ClassificationTypeDefinition`/`ContentTypeDefinition` and
  `EditorFormatDefinition` format subclasses, registered in the VS text registries/format maps)
  and adapts `IExtension` (registering its `MergedResourceDictionaries`), `IAutoLoaded`,
  `IMenuItem`/`IMenu`, toolbar buttons/objects, `IToolWindowContentProvider`, `IAppSettingsPageProvider`,
  `IAppSettingsModifiedListener`, `ITreeNodeDataProvider`, `IDocumentTabContentFactory`,
  `IDecompileNode`/`IDecompileNodeCollection`, `IDecompilerProvider` and
  `IAppCommandLineArgsHandler` exports into real commands, menus, panels, explorer nodes,
  documents, decompilers and legacy per-extension settings. Classic tree nodes receive an attached
  `TreeNode`, are initialized and grouped/sorted by `ITreeNodeGroup` order/comparer, and open real
  documents through `IDecompileSelf`/`IDecompileNode` or classic document factories (including
  `IDocumentTabService.TryCreateContent`); unsupported classic export contracts are reported as
  Output warnings and `Unsupported classic exports` features instead of being silently dropped.
  Context-menu items receive the live
  `ExtensionContextMenuContext` and bridged `GuidObjects` (selected `TreeNodeData[]`/`IMDTokenNode`,
  `GUIDOBJ_TREEVIEW_NODES_ARRAY_GUID`, document node/token `TextReference`, and `IDocumentViewer`).
  Classic toolbars render real `IToolBarObject.GetUIObject` controls (or a visible diagnostic for
  unsupported objects), `IDsToolWindowService` show/close drives real tool-window
  `Added`/`Visible`/`Hidden`/`Removed` visibility events with the content's live title, and classic
  settings/tool-window UI objects adapt to interactive Avalonia controls (Avalonia controls,
  programmatic WPF shim controls, or interactive property grids; unsupported objects produce a
  visible warning instead of a silent placeholder). `IMessageBoxService` uses the host dialog service
  (`Ask` prompts even without a default; non-interactive hosts log and return the default/first
  button). Host services include `IAppWindow`, `IDocumentTreeView`, `IDocumentTabService`,
  `ITreeViewService`, `IWpfCommandService`, `IThemeService`, `ISettingsServiceFactory`,
  `IServiceLocator`, `IOutputService`, `IMessageBoxService`, `IDsToolWindowService`, settings,
  `Application.LoadComponent` loads classic embedded `.xaml` or `.g.resources` `.baml`
  resources (decompiled with the BAML decompiler when needed) into the programmatic WPF shim
  tree, wiring `{Binding}` paths (one-way/two-way + `INotifyPropertyChanged`), XAML event
  handlers, `x:Name` fields/`FindName`, Grid attached properties and common layout controls;
  `Window.ShowDialog` shows an Avalonia window/dialog and syncs `DialogResult`/close,
  `MessageBox.Show` and classic `System.Windows.Forms` file/folder dialogs route to the host
  dialog service, and `IExtension.MergedResourceDictionaries` register classic XAML/BAML
  `DataTemplate` entries used when adapting content objects. Unresolvable XAML/BAML resources or
  unsupported elements produce visible warning controls plus host output instead of crashing.
  Unknown desktop command-line options in classic forms
  (`--name:value`, bare `--name` or `-name`) are preserved in `AppOptions.UserArgs` and exposed to
  `IAppCommandLineArgsHandler` through `HasArgument`/`GetArgumentValue`/`GetArguments` without
  weakening validation of real options. Old `.dntheme` files are loaded from the app `Themes` folder and
  classic `%APPDATA%/dnSpy/Themes`.
- Legacy XML migration: `LegacySettingsImporter` reads the real classic `dnSpy.xml` schema
  (`<settings><section _="GUID" ...>`, `©XXXX` escapes) and maps themes, fonts, language,
  explorer/search/analyzer/string-searcher/UI/window/tool-window layout, saved file lists/tabs,
  bookmarks, debugger settings/breakpoints/module breakpoints/exceptions/watches/call stack/output
  logger, and old C#/IL decompiler options. Classic saved `<Tab>` entries from `<Path>/<Content>`,
  `<UI>` and `<TabUI>` map NodePathName chains to assembly/node/token/language/document kind/zoom
  and caret/top-line character offsets that are converted to line/column/scroll after the documents
  reopen; auto-loaded `<File>` entries remain accepted. Old High Contrast imports as the selectable
  `hc` theme id; unknown custom theme GUIDs are preserved in `AppSettings.Theme` and resolved
  against the profile's `Themes/*.dntheme` files (with matching theme font settings). `SettingsService.Load` auto-imports the legacy XML
  once for the default first-run profile (and a `dnSpy.xml` placed in the active profile), then
  persists `settings.json`; `--import-settings <path>`, `--settings-file <dnSpy.xml>` and
  `SettingsService.ImportLegacySettings` provide explicit imports. Unknown classic sections
  (extension-defined `ISettingsService` GUIDs, attributes and nested sections) migrate into the
  profile's `legacy-extensions/settings.json` so classic extensions read their old settings; the
  importer also maps the baseline C#/IL decompiler options (object/collection initializers,
  increment/decrement, assignment expressions, typed catch variables, delegate-class removal,
  max array elements/string length). Classic exported bookmark XML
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
  (GAC) and Open List built-in lists; `GacCatalog` scans Windows `%WINDIR%\assembly` and
  `%WINDIR%\Microsoft.NET\assembly` layouts (also when `WINDIR` is supplied on non-Windows hosts),
  Mono GAC culture/version directories, and resolves reference-assembly/user FileList entries
  relative to their list directory. `WorkspaceAssemblyResolver` and `ClassicGacCatalog` back
  classic GAC lookups for references and the CLI's `--gac-file`/`--user-gac`/`--no-gac` flags:
  full display names match version, culture and public key token (`PublicKeyToken=null` only
  matches unsigned entries), simple names choose the highest version, partial versions fall back
  by major version with the baseline .NET Framework 2.x/3.x -> 4.x redirect, Mono flat version
  directories are searched after the GAC layout, and the resolver's `UseClassicGac=false`
  disables only classic GAC lookup (dnlib's own GAC search is disabled). Reference resolution for
  classic `mscorlib` requests resolves the real GAC assembly when present and otherwise maps to
  the running CoreLib instead of the runtime mscorlib facade; simple-name `mscorlib` and
  `System.Runtime`/`netstandard` map to CoreLib as a fallback, while an explicit CLI
  `--gac-file` versioned `mscorlib` request fails when GAC lookup is disabled or finds no
  match. `SettingsDialog` registers each classic
  extension settings page once, places top-level pages and `ParentGuid` children by baseline
  `Order`/`GUID` categories, calls `Load` once, calls `OnApply` or `OnApply(IAppRefreshSettings)`
  once, dispatches the merged refresh keys to `IAppSettingsModifiedListener` exports once, detaches
  cached classic page views so reopened dialogs keep extension pages, and always calls
  `OnClosed` when the dialog closes (OK or Cancel).
  `WindowsShellIntegrationService` registers/removes `HKCU\Software\Classes\.{exe,dll,netmodule,winmd}\shell\Open with dnSpy\command`
  (recording/restoring ProgIds it creates) and is exposed by the Environment ▸ General
  "Windows Explorer integration" checkbox.
- BAML: `IBamlDecompilerExtension` detects `.baml` / `.g.resources` bundles on dnlib resources and
  converts real BAML records to XAML; `MainWindowViewModel.OpenResourceAsync` opens a XAML document
  when decompilation succeeds and falls back to the raw resource preview with a warning otherwise.
  BAML resource lookup/read/decompilation accepts the owning module (manifest or additional
  netmodule) and falls back to searching every module; initial disassembly opens with Text
  highlighting while XAML opens with Xml highlighting. Inline XAML saves mark the preview saved;
  saving a disassembled BAML document writes the raw BAML payload (not the record listing) to the
  `.baml` file.
- Save/close safety: `Services/DocumentSaver` (port of AsmEditor's `DocumentSaver`) asks
  Save / Don't Save / Cancel for modified documents and assemblies and routes saves through
  `SaveModuleDialog`, the modal Save Multi-Module dialog (per-item `ModuleSaveOptions` editor and
  validation), the Save Hex options dialog, or Save Code. File/Window menu Close and Close Tab
  (`CloseDocumentCommand`), tab context close / close-others / close-all-tabs / close-all-groups,
  tab group close, `WindowsDialog` Close Window, close/remove assembly/netmodule, reload, close all
  documents/assemblies and window close all go through it; `SaveAllAsync` saves modified documents
  then routes dirty assemblies through the same options dialogs. `ReloadAssemblyAsync` prompts only
  for the target assembly's documents/assembly, swaps in a fresh module atomically through
  `AssemblyWorkspace.ReloadAssembly` (load failure leaves the old assembly and every tab intact),
  closes/reopens only the target assembly's tabs in their original groups/active state, and leaves
  unrelated documents and split groups untouched. Saving a Hex document back to its module path or
  to another module path updates the live module, adopts the saved path, clears dirty/in-memory
  state, clears stale metadata/navigation history and refreshes open documents and sibling hex
  views.
- Resources: the explorer tree enumerates `.resources` children as `ResourceElementRef` nodes.
  Saving follows baseline node accessors: selected elements save only their own payload (raw =
  BinaryWriter-style serialized bytes, deserialized = extracted serialized-image/ImageListStreamer
  data, BAML -> XAML, or text/primitive bytes), while container deserialized saves enumerate child
  elements and raw saves the `.resources` bytes. Serialized images (`SerializedImageUtilities`)
  and ImageListStreamer payloads (`ImageListStreamerCodec`) are created/validated cross-platform;
  ImageListStreamer source frames are scaled to the declared Width/Height, mismatched raw frame
  buffers and zero-frame lists are rejected instead of blanking/corrupting frames. Resource element
  editing, saving and previews operate on the owning module for resources in additional netmodules.
  Resource previews decode images/ImageList frames and JSON/text/XML into the document viewer with
  an inline Save button. Resource element/image settings dialogs keep the opening element snapshot
  in their view models; Reset restores those original values instead of the current edits.
- Advanced search parses `.resources` containers through `ResourceElementCodec` (strings, byte/stream
  text, serialized payload text, DateTime/TimeSpan ticks, element/container names) and uses an
  injected `AdvancedSearchOptions.ResourceDecompiler` delegate so Core stays independent of the BAML
  extension while App supplies real BAML decompilation. `SearchPanelViewModel` keeps results fresh:
  it subscribes to workspace assembly load/unload, each `LoadedAssembly.TreeChanged`, and Explorer
  selection changes. Document/model edits and explicit assembly loads/removals restart the active
  search without activating the panel; auto-loaded dependency loads skip the restart; workspace
  clear/Close All Assemblies clears the query and results; and selection changes restart only for
  the scoped locations (CurrentAssembly, SameFolder, SelectedType) when the scope signature changes.
  Search runs carry a generation token so stale completions are discarded, and `Clear` empties the
  query/results like baseline. The String Searcher panel likewise refreshes on model changes and on
  unloading an assembly even in the empty-scope all-assemblies mode.
- Shell tool windows: `MainWindowViewModel.ToolWindows` is a generic dock model
  (`ToolWindowItem` + `ToolWindowGroupViewModel`) with four sides (Left/Right/Top/Bottom), arbitrary
  groups per side, per-side orientation, per-group star sizes, group movement/splitting/merging,
  persisted `GroupIndex`/`GroupOrder` with renumbered item `Order` values, saved side
  `Orientation` (including empty sides via `ToolWindowSideOrientations`), `GroupSize`, active tab
  (`IsActive`) and active group (`GroupActive`), and
  `MainWindow.ToolWindows.cs` rendering tab strips, splitters, drag/drop targets and context menus
  dynamically. Tool-window tabs support pointer drag/drop between groups and dock sides; splitters
  update group weights and side sizes. Left/Right dock widths persist independently in
  `LeftDockWidth`/`RightDockWidth` (with `ExplorerWidth` kept mirrored and accepted as the legacy
  left-dock fallback), and Top/Bottom dock heights persist in `TopDockHeight`/`BottomDockHeight`.
  Close All Tab Groups But This closes groups on every dock side except the active group, and
  tool-window titles refresh through `RefreshToolWindowLocalization()` after UI culture changes.
  Inactive views stay attached in the hidden `ToolWindowPool` so control state survives side/group
  changes and automation can still query them. Legacy `Is*TabVisible`/`SelectedBottomTab` members
  route through the same model.
- REPL: each language has an independent `ReplSessionViewModel` (`CSharpRepl`, `VisualBasicRepl`)
  owns script text, history, output, wrap state, and running state; `ReplPanelView` binds its inner
  panel to its session, and `MainWindowViewModel` exposes the legacy `Script*/Repl*` properties as
  compatibility aliases for the active session. Ctrl+Alt+N shows C# Interactive and Ctrl+Alt+I shows
  Visual Basic Interactive. `ReplPanelView` applies every persisted REPL option to
  `ReplEditorView` (including word-wrap visual glyphs, blank-line cut/copy suppression and
  forced ClearType) and owns the line copy/cut behavior when there is no selection.
- Output window: `OutputPanelView` renders each `OutputEntry` through `OutputMessageText`,
  which honors reference/related-keyword highlighting, brace matching, block-structure indent
  guides and line kind, URL hyperlinks, wrap glyphs, line compression, minimum line spacing,
  selection/glyph margins and forced ClearType. Ctrl+C with no entry selection copies the current
  line unless it is blank and `CutOrCopyBlankLineIfNoSelection` is disabled.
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
  encoding-aware ASCII, and optional background image. Hex search/replace uses the baseline
  data-kind catalog (masked Hex bytes with `?` nibble wildcards, UTF-8 and UTF-16/Unicode
  strings with case sensitivity and big-endianness, Byte/SByte/Int16/UInt16/Int32/UInt32/Int64/
  UInt64/Single/Double values), Find Next/Previous, Find Next/Previous Selected, Replace
  Next and non-overlapping Replace All that preserves matched byte lengths, with highlight markers,
  active match count/status and persisted search/replace options (`HexSearchString`,
  `HexReplaceString`, `HexSearchMatchCase`, `HexSearchBigEndian`, `HexSearchDataKind`).
  Keyboard commands cover Go To Position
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
  exports/overrides, initializes embedded types and copies portable/windows PDB sequence points
  (creating a portable PDB state when the target has none). Malformed custom attributes,
  declarative security, marshal descriptors and unknown resources abort the merge instead of being
  dropped; duplicate resource names and non-Windows Windows-PDB write limitations are returned as
  durable warnings logged by Merge with Assembly.
  `IlMethodEditor.RemoveInstructionsAndAddPops` resolves generic method instantiations before
  emitting default-value pushes. Visual Basic edit-code uses the shared edit window/decompiler/
  compile/merge flow through `IVisualBasicEditorService`/`VisualBasicEditorAdapter`: VB Edit Method
  and Add Class Members return Roslyn VB partial-type skeletons with hidden `main.g.vb` context
  (existing members survive compile/merge), Edit Class returns the full type, and Add Class uses the
  VB type template. VB edit-source decompilation disables `AsyncEnumerator` and keeps simple
  object-initializer properties in `With { ... }` so async-iterator and init-only members compile;
  VB compile, completion, quick info and signature help receive full
  `VisualBasicCompileOptions`; VB edit windows read the per-language `CodeEditorVb*` profile (font
  override, line numbers, wrapping, highlight, tabs/indent, whitespace, scrollbars, margins and
  block structure), the badge follows the editor language, and VB Edit Method/Class/Add Class
  Members/Add Class commands are wired in menus, context menus and the toolbar. The Add New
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
- Culture/localization: `CultureService` keeps the selected UI culture code (`""` means the
  operating system language) and a separate resolved catalog code so system locales such as
  `de-DE` or `zh-Hans-CN` resolve to their embedded catalog (falling back to English only when
  no catalog matches); `AvailableCultures` always lists the explicit `en` entry. Changing
  culture updates `Localization` application resources, shell menus/context menus and cached
  tool-window titles through `MainWindowViewModel.RefreshCultureDependentStrings()` and a
  tool-window layout refresh.
- Decompiler options and classic GAC: `DecompilerPreferences` carries the full baseline C#
  and IL option set including object/collection initializers, increment/decrement operators,
  assignment expressions, typed catch variables, delegate-class removal and
  `MaxArrayElements`/`MaxStringLength`/`ILMaxStringLength`; `DecompilerAstPostProcessor` and
  IL post-processing apply the options that ICSharpCode.Decompiler 11.3 does not expose, and
  `SettingsService`, the Options Decompiler pages, `LegacySettingsImporter` and the CLI
  `--option`/legacy flags all drive the same preferences. `ClassicGacCatalog` resolves
  `.NET Framework`/Mono/user GAC layouts for the workspace resolver and the CLI
  `--gac-file`/`--user-gac`/`--no-gac` flags, keeping versioned classic `mscorlib` requests
  on the classic GAC (falling back to CoreLib only when no GAC assembly exists instead of the
  runtime `mscorlib` facade). `AppOptions` parses the baseline desktop command line plus
  direct actions; unknown `--name:value`/`--name=value`/`--name`/`-name` options are kept in
  `UserArgs` and exposed to classic extensions through `LegacyCommandLineArgs` (backed by
  `Program.Options`), while real options still require values. Baseline `--search` is the query
  text; `--search-for` and `--search-in` map the baseline search-type and search-location
  aliases onto the Search panel kind/scope. MCP protocol handling supports `2025-06-18`,
  `2025-03-26` and `2024-11-05`, 44 tools and six embedded BepInEx documentation resources;
  `McpTargetResolver` accepts type metadata tokens and validates member token ownership/kind.
  `InAppMcpHost` exposes the same dispatcher over loopback-only Streamable HTTP (`/`/`/mcp`),
  legacy SSE (`/sse`, `/message?sessionId=`), status (`/health`, `/status`) and plain JSON-RPC
  endpoints with a 20-port fallback.
- Settings: `SettingsService` persists the flat `AppSettings` model plus nested per-target
  `BackgroundImageProfiles` and Masm/Nasm/Gas `DisassemblyCodeStyleSettings`. `AppSettings.CopyFrom`
  (used by Clone/Save/ApplySettings) skips `[JsonIgnore]` compatibility aliases so canonical
  fields such as the Code Editor/Text Viewer scroll-bar `Visibility` integers round-trip unchanged.
  `ThemeManager` provides built-in Dark/Light/Blue/HighContrast palettes; High Contrast is hidden
  from menus and the Options theme combo unless `ShowAllThemes` is set (or the OS requests high
  contrast) and is selectable by `HighContrast`, `hc` or its baseline GUID. `ThemeManager`
  subscribes to `PlatformSettings.ColorValuesChanged`; OS high contrast takes precedence over
  explicit saved/selected themes (stored via `ConfiguredThemeId` so saving settings while OS high
  contrast is on does not overwrite the saved preference) and turning OS high contrast off restores
  that preference. Classic `.dntheme` files are parsed by `LegacyThemeColorTable`, which resolves
  `SystemColors.*`, WPF named/hex colors, ColorInfos defaults and `text`/`defaulttext` syntax
  inheritance; legacy custom theme GUIDs import into `AppSettings.Theme` and resolve from profile
  `Themes` files. `ThemeManager.ApplyUiFont` drives the
  `UiFontFamily`/`UiFontSize` resources consumed by `Styles/Controls.axaml` so the UI font category
  applies app-wide, while Output and Hex fonts have their own persisted families and sizes.
- Background images: `BackgroundImageService` holds one profile per target (`DocumentViewer`,
  `REPL`, `CodeEditor`, `Logger`, `Hex Editor`, `Default`), resolves files/folders and theme
  filters (`d|path`, `l|path`, `theme=Name|path`), rotates on a DispatcherTimer when configured,
  and renders via `Draw(context, bounds, target)` from `CodeView`, `EditableCodeView`,
  `ReplEditorView`, `BackgroundImageHost` (Output/REPL) and `HexView`. The shared Hex Editor
  profile is gated per surface by `BackgroundImageApplyToHexEditor` (main hex editor) and
  `BackgroundImageApplyToHexViewer` (Debugger Memory hex views, `HexView.IsDebuggerMemoryView`);
  `BackgroundImageService.Configure(settings)` is authoritative and the legacy `ConfigureHex`
  helper never overwrites an already configured profile. The Options page previews the selected
  profile through the same renderer.
- Disassembler: `DisassemblerSettings` carries the active syntax plus full Masm/Nasm/Gas style
  objects, content flags (`ShowCode`, `ShowILCode`, address/bytes/labels/blank-line) and
  `OpenNewTab`. `X86DisassemblyFormatter` maps them to Iced `MasmFormatter`/`NasmFormatter`/
  `GasFormatter`; `NativeDisassembler` formats decoded instructions through
  `DisassemblerSettingsStore.Current`, and `DisassemblyPresentation` turns native or managed-IL
  instructions into display rows honoring address/bytes columns, labels, empty-line block
  separators and IL comments. `DebugCodeIntegrationService.GoToDisassemblyAsync` consumes
  `ShowCode`/`ShowILCode`/`OpenNewTab` when falling back to a managed code/IL document.
- File loading: `AssemblyLoadOptions.UseMemoryMappedIO` selects memory-mapped vs in-memory
  `ModuleDefMD` loading in `AssemblyWorkspace` (exposed as `LoadedAssembly.LoadedWithMemoryMappedIO`);
  `HexDocument.FromFile(path, useMemoryMappedIO)` falls back to an in-memory read when mapping is
  unavailable, and `MainWindowViewModel.OpenHexCoreAsync` opens unedited file-backed assemblies
  through it (`HexDocument.IsMemoryMapped`, also bound through `HexView.UseMemoryMappedIO`) while
  edited assemblies use the serialized in-memory bytes. Hex structure maps build lazily so mapped
  files stay unmaterialized until structure data is requested. Both read the Environment > General
  setting.
- Compiler: C# options come from `MainWindowViewModel.CreateCSharpCompileOptions()`; Visual Basic
  options use `VisualBasicCompileOptions` (Abstractions) from
  `MainWindowViewModel.CreateVisualBasicCompileOptions()`, backed by the persisted
  `VisualBasicCompiler*` settings page for the VB edit/compile/IntelliSense path (preprocessor
  symbols, optimize, Option Explicit/Infer/Strict, Option Compare Binary, embedded VB runtime and
  additional references). VB edit windows pick up changed settings live and the C#/VB
  `DecompilerPreferences` are both propagated by `ApplyOwnedDecompilerSettings`.

