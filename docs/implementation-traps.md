# Implementation traps

Hard-won lessons that cost an experiment to learn.
If you learn something the next agent would rediscover the hard way — a platform quirk, a
verification trap, a file that owns an unexpected behavior — write it down here in the same change.
Keep it accurate; wrong notes are worse than missing ones.

Add an entry only for a lesson that took repeated failed attempts or a costly experiment to pin down.
Ordinary design choices and behavior changes do not belong here; document those in code comments
instead.

### 1. Avalonia 12 XAML and control quirks (12/19/2026 11:35 AM)
* `ControlTheme x:Key=...` resources must sit inside `<Styles.Resources>` in a `Styles` file; direct
  children of `<Styles>` fail with `AVLN3000`.
* A literal `{` in a XAML attribute value (e.g. a preview block) needs markup-extension escaping
  `Text="{}{{"`; `&#123;` still triggers the markup parser. A plain `}` is fine.
* `TextBox.Watermark` is `PlaceholderText`; `TextBox` scrollbars use attached
  `ScrollViewer.HorizontalScrollBarVisibility` / `ScrollViewer.VerticalScrollBarVisibility`.
* In Avalonia 12 clipboard text uses `using Avalonia.Input.Platform; ... clipboard.SetTextAsync(...)`
  (extension method). Drag/drop files use `DragEventArgs.DataTransfer`,
  `DataTransfer.Contains(DataFormat.File)`, `TryGetFiles()` — `e.Data` and `DataFormats` do not exist.
* `Window.DataContextChanged` must be subscribed explicitly in the constructor; `MainWindow`
  depends on this subscription for `SearchFocusRequested`, `SettingsRequested`,
  `SaveAssemblyAsRequested` and `CodeEditRequested`. Missing it makes menu commands appear to do
  nothing.

### 2. Headless test runner setup (12/19/2026 11:40 AM)
* `Avalonia.Headless.XUnit` 12.2.2 depends on xunit v3 (`xunit.v3.extensibility.core`). Mixing it
  with xunit 2 in one project makes the old visualstudio adapter try to launch a missing apphost.
  `tests/DnSpy.App.Tests` therefore uses `OutputType=Exe`, `xunit.v3` 3.2.2 and
  `xunit.runner.visualstudio` `VersionOverride="4.0.2"`; Core/Extensions tests stay on xunit 2.9.3 +
  runner 3.1.5.
* Real pixel capture needs `UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing =
  false, ShouldRenderOnUIThread = true }).UseSkia()`. `UseHeadlessDrawing=true` yields no real
  bitmap frames.

### 3. ICSharpCode.Decompiler 11.3 reflection and in-memory edits (12/19/2026 11:58 AM)
* `ReflectionDisassembler` needs `AssemblyResolver` assigned (use `UniversalAssemblyResolver` with
  the workspace search dirs) before `DisassembleType`/`WriteModuleContents`. With the resolver null,
  decoding custom-attribute blobs throws `NullReferenceException` inside
  `SecurityDeclarationDecoder.ResolveType` for any type/method with attributes. Whole-module IL and
  `--type`/`--whole` work after this.
* `CSharpDecompiler.DecompileAsString`/`DecompileWholeModuleAsString` on a type/method handle accept
  metadata tokens via `MetadataTokens.EntityHandle(token)`. For standalone type decompilation use
  `DecompileTypeAsString(fullTypeName)` (as the C# editor does) when namespace retention matters.
* dnlib `MDToken.Raw` is `uint` (cast to `int`); `MDToken.ToTable` lives in `dnlib.DotNet.MD.Table`;
  `Module.Mvid` is nullable; `PublicKeyBase.ToString()` gives the token hex.
* Hidden-this parameters (`Parameter.IsHiddenThisParameter`) must be filtered when formatting method
  signatures, otherwise titles show `(, DateTime, ...)`.

### 4. dnSpy baseline and Wine reference runs (12/19/2026 10:24 AM)
* The baseline `dnSpy.exe publish` (self-contained win-x64) runs under Wine/Xvfb for screenshots via
  its own `--automate` scripts. Screenshots of a single window via its automation do not include WPF
  popups/menus; capture the X root (`import -window root`) with xdotool if a baseline menu is needed.

### 5. IL editing and native ILAsm (12/31/2026 10:41 PM)
* `runtime.linux-x64.Microsoft.NETCore.ILAsm` 11.0.1 contains the native `ilasm` at
  `runtimes/linux-x64/native/ilasm`; `runtime.win-x64.Microsoft.NETCore.ILAsm` 11.0.1 contains
  `ilasm.exe` at `runtimes/win-x64/native/ilasm.exe` (linux/win arm64 variants exist with the
  same layout). NuGet does not copy the Linux binary to the project output automatically, so
  the AsmEditor csproj adds a RID-matched `None` copy item and `build.sh` also copies the
  matching binary (`ilasm` or `ilasm.exe`) next to the publish output.
  `ILAssemblyService.FindILAsmPath()` searches env `ILASM_PATH`, app/assembly dirs,
  `ilasm`/`ilasm.exe`, `tools/ilasm`, and the matching NuGet cache package (honoring
  `NUGET_PACKAGES`), fixing the executable bit by copying to temp if needed on Unix.
* ILAsm options use `-` on both platforms: `-dll -quiet -nologo -output=<file> <source.il>`
  (verified with the Windows `ilasm.exe` under Wine). Using `/dll` is interpreted as a source
  path by the Unix option parser. Netcoredbg uses `-` flags too.
* ReflectionDisassembler whole-module IL round-trips through ILAsm cleanly (assembly refs, types,
  fields, methods, custom attributes). `ilasm` may print a warning about "undeclared extern assembly
  System.Runtime" when `.assembly extern` appears after `.assembly`; it still resolves and exits 0.
* Editable IL document titles are `<ModuleName>.il`; saving assembles the whole module, writes
  `<assembly>.bak` when the assembly file exists, atomically swaps the file, reloads without
  prompting (the editable IL document is intentionally still dirty during reload; prompting routes
  back into `SaveAssemblyIlAsync` and overwrites the backup), and keeps the backup path in Output.
  If reload fails, the backup is restored (or a newly written file deleted), the live assembly and
  all documents/tabs stay loaded, and the editable IL document remains dirty for correction.

### 6. In-memory edits must feed every PE consumer (12/31/2026 10:41 PM)
* dnlib renames/edit merge mutate the live module, while `CSharpDecompiler`/`PEFile`/`PEReader`
  normally read the file path and show stale names. `LoadedAssembly.GetInMemoryModuleBytes()`
  serializes the edited module (`Module.Write` with `MetadataFlags.PreserveAll`) and caches it;
  `DecompilerService`, `ProjectExporter` and `MetadataService` use
  `new PEFile(path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage)`.
* `HasInMemoryEdits` is separate from `IsDirty` while editing, but a successful save clears both:
  `LoadedAssembly.MarkSaved(path)` adopts the written path (including a different Save As/Hex path
  and newly created in-memory assemblies), updates module locations and the workspace path index,
  and refreshes path-dependent state. Keeping `IsDirty=false` with `HasInMemoryEdits=true` after a
  save made Save/Reload/CloseMissingFiles disagree with the old path, so no operation leaves that
  split state after a successful write.

### 7. Roslyn C# editing and dnlib merge invariants (01/01/2027 12:56 AM)
* Newly added TypeDefs/MethodDefs in dnlib need nonzero row IDs before serialized/decompiled
  (`UpdateRowId`); missing row IDs produced `0x02000000`/`0x06000000` tokens and CSharpDecompiler
  failed with "definitions contains null element" even though a saved DLL could look valid.
* The merge engine validates on a cloned module + serialized write before touching the live module,
  then merges in place. Existing type/method/field/parameter tokens are preserved; new members and
  compiler-generated nested types are mapped through a custom `ImportMapper` (compiled module and
  original-assembly refs must map to target defs to avoid self-referencing AssemblyRefs).
* `CSharpEditorMergeEngine` matches compiled members to target members in two passes: exact
  signature matches first (fields by name, methods by full signature key, properties by full key,
  events by name), then remaining members by similarity (same name, parameter prefix/suffix, count,
  generic arity, static-ness, return type) so an edited signature replaces the existing member in
  place and keeps its token. Unmatched target members of the editable type are deleted after merge
  (`CSharpEditorMergeEngine.Semantics.cs`), hidden partial `ContextText` members are matched and
  survive, and unmatched source members become new members (genuine overloads are preserved).
* Compiler-generated nested types are paired with old ones by family key (`>d__`,
  `__DisplayClass`, etc.) and renamed in place; unreachable stale target nested types are removed.
  References to deleted definitions inside the module are scrubbed or `nop`-sanitized, and deleted
  metadata row holes are compacted so `PreserveAll` serialization never produces
  `dummy_ptr.{guid}`/`dummy` types. Cross-module references to deleted members are left as-is;
  deleted `MemberRef` rows are metadata-valid but unresolved.
* `CSharpEditorMergeEngine` replaces a merged type's/method's declarative security with the
  compiled module's `DeclSecurity` declarations (clearing declarations removed in source) and
  recomputes the `HasSecurity` flag from declarations plus `SuppressUnmanagedCodeSecurityAttribute`,
  matching baseline `ModuleImporter`; sanitize pass also drops declarations referencing deleted types.
* `AsmEditorExtension` registers `asm-rename`, `asm-save`, `asm-il-roundtrip`, `asm-csharp-edit`;
  tests asserting the exact list live in `AsmEditorExtensionTests`.

### 8. netcoredbg on .NET 11 (12/19/2026 04:05 PM)
* netcoredbg 3.2.0-1092 segfaults at startup on .NET 11 unless system `libunwind-x86_64.so.8` is
  preloaded (`LD_PRELOAD`), because the runtime's `libmscordaccore.so` uses unwinder symbols without
  a `DT_NEEDED` entry. `DapClient` sets `LD_PRELOAD` for the adapter process on Linux.
* The DAP `launch` request must include `"env": {}` (omitting it crashes netcoredbg).
* netcoredbg reports pre-launch breakpoints as pending/unverified; the service marks plausible
  pending lines verified for callers until module load. Live sessions return the adapter's actual
  verification. `stopped` events omit `hitBreakpointIds`; the service derives hits from the top
  frame path/line. Stack frames only carry `moduleId`, so names come from `module` events.
* Natural exit reports exit code 0; explicit terminate while stopped reports 1 from netcoredbg.
* `tools/netcoredbg` is vendored (MIT, LICENSE included) and copied to output/publish by the
  Debugger csproj and `build.sh`. It is a source build of upstream tag `3.2.0-1092` (latest
  release, and upstream `master` is the same commit) plus the local `dap-goto.patch`, which adds
  real DAP `gotoTargets`/`goto` (`ICorDebugILFrame::SetIP`), PR #262-style EnC
  (`launch.hotReload` + `applyDeltas` -> `ICorDebugModule2::ApplyChanges` with vendored
  `ncdbhook.dll` startup hook), active-frame `RemapFunction`, and `freezeThread`/`thawThread`
  (`ICorDebugThread::SetDebugState`); see `tools/netcoredbg/README.md` for build and capability
  details.
* netcoredbg accepts DAP `condition` natively (invalid expressions log an adapter error and still
  stop) but ignores `hitCondition` and `logMessage` (it stops every hit). `DapDebuggerService`
  enforces hit counts (`N`, `>= N`, `% N`) and tracepoints (`{expr}` interpolation, log to Debugger
  output, auto-continue without raising `Stopped`) client-side.
* `tools/netcoredbg-win64/` vendors the official upstream Windows x64 3.2.0-1092 release
  (`netcoredbg.exe`, `dbgshim.dll`, `ManagedPart.dll`, `Microsoft.CodeAnalysis*.dll`, MIT
  `LICENSE`); it lacks the local Linux `dap-goto.patch`, so goto/EnC/freeze/readMemory/disassemble
  stay capability-gated as unsupported on Windows. The Debugger csproj copies the Linux or
  Windows folder to `tools/netcoredbg/` based on target RID/OS, and
  `DapDebuggerService.FindNetCoreDbgPath()` locates `netcoredbg`/`netcoredbg.exe` (also checking
  `tools/netcoredbg-win64` on Windows and accepting a directory in `NETCOREDBG_PATH`). Under
  Wine 11 the Windows app launches a self-contained win-x64 debuggee through the vendored
  `netcoredbg.exe` and observes its clean exit.
* `setExceptionBreakpoints`: netcoredbg supports filters `all` (caught + unhandled) and
  `user-unhandled` (unhandled), and `filterOptions` only when `filterId` is one of those filters
  and `condition` is the exact full exception type name; using an exception type as `filterId` or
  unknown filter fails with `0x80070057`, and `user-unhandled` ignores `condition`. Per-exception
  predicate conditions are unsupported. `setVariable` replies may omit `type`.
* DAP `disconnect { terminateDebuggee: false }` detaches while leaving the debuggee running
  (netcoredbg exits); the `launch` request always includes an `env` object (empty `{}` by default,
  filled with dialog environment variables).

### 9. Xvfb automation and dialogs (12/19/2026 04:15 PM)
* `RenderTargetBitmap` captures only the window's client area; title-bar chrome and X11 popups
  (context menus, tooltips) are absent. Use `import -window root` for menu evidence.
* Avalonia windows center on the screen with no window manager under bare Xvfb, which can place the
  left/top of a 1440x900 window partly outside a 1600x1000 root; window-only screenshots are exact.
* For deterministic visual tests, build dialogs as regular top-level `Window`s that can be shown
  non-modally in automation; modal `ShowDialog` blocks the automation flow. `SettingsDialog`,
  `EditCodeWindow`, and `SaveAssemblyDialog` all expose enough public state for tests and
  `screenshot-dialog`.
* Headless dialog frame captures need `ThemeManager.Apply(...)` before showing the window; without
  an applied theme `Button` controls render with no template (invisible text/background), so a
  capture can hide buttons and footer even though the controls exist and respond to tests.
* The App's `AutomationRunner` creates a temp profile only for `--automation` and `--screenshot`
  runs and deletes it on exit; unit tests should pass their own temp `SettingsService` directory.

### 10. Extension test/package quirks (12/19/2026 04:25 PM)
* `DnSpy.Extensions.Tests` references every extension project plus the two sample projects; a missing
  sibling csproj blocks the whole test project. Add new extension projects to `dnSpy.slnx` and that
  test csproj.
* `StringSearcher` whole-word matching treats punctuation as a boundary (`critical` matches
  `critical: `); use a partial word like `crit` to test rejection.
* BAML conflicting `xmlns` prefixes in real WPF resources (`PresentationFramework.Fluent`) must be
  skipped with a warning rather than serialized as duplicate attributes. Resolver-based type lookup
  cuts large theme BAML decompile time from ~30 s to ~0.6 s; keep the caches.
* MCP tool/resource contract tests use StringReader/StringWriter around `McpServer`; stdout must stay
  pure JSON-RPC (single-line frames), diagnostics go to stderr.

### 11. Fast metadata patching for Roslyn C# compiles (12/19/2026 09:38 PM)
* `CSharpEditorService` prepares Roslyn reference snapshots with
  `FastModuleSnapshotPatcher` (ported from baseline `MDEditorPatcher`/`MDEditor` under
  `FastMetadata/`), not by rewriting a full dnlib module. `PrepareTargetReference` adds
  `[InternalsVisibleTo]`, hides/renames the edited top-level type and nested types to private
  shells, creates an AssemblyRef to the deterministic temp compilation assembly, and remaps
  TypeRefs/TypeDefs/signatures/TypeSpecs/MemberRefs; `AddInternalsVisibleTo` patches friend
  assemblies. Output snapshots are metadata-only PE images meant exclusively for Roslyn
  references; never save or execute them. Timings are ~1-12 ms for friend patches, ~3-60 ms on
  `dnSpy.Decompiler.dll`, ~200 ms on 3.8 MB `dnSpy.dll`.
* Do not seed all TPA assemblies as references (170+ refs slow Roslyn metadata setup). Resolve
  the target's dependency closure from direct AssemblyRefs/target dir, fall back to TPA by name,
  and append only `CommonFrameworkReferenceNames` (core, LINQ, tasks, regex, memory, console).
  Version-aware TPA overrides keep a target-directory 11.0 `WindowsBase` over the .NET 4.0 TPA
  facade; `AssemblyRefUser` for the unsigned temp assembly needs `new PublicKeyToken()` (not
  `new PublicKey()`); the delay-signed temp compile uses the fixed public key in the IVT value.
* `ReferenceCache` clears above 2048 entries (lower limits evict warm references); `FileBytesCache`
  caps at 256; `CompileResultCache` (16 entries) is keyed by SHA-256 of assembly name, target
  bytes, edited top type, add/edit mode and every document's name/text/context, and returns in
  milliseconds for unchanged source. `EditCodeWindowViewModel` starts a best-effort background
  compile prewarm on open so Roslyn JIT/metadata setup happens while the user reads. Profiling
  logs are gated behind `DNSPY_COMPILE_PROFILE=1`.

### 12. Reload live module from merged bytes after C# edits (12/19/2026 09:38 PM)
* dnlib's `MetadataFlags.PreserveAll` writer orders newly added Method/Field rows by TypeDef
  order, so a newly merged member's `Rid` in the old live object model can differ from the
  serialized metadata. After merging in `CSharpEditorService`, serialize the live module and call
  `LoadedAssembly.ReplaceEditedModule(bytes)`, which loads a fresh `ModuleDefMD` from those exact
  bytes, updates the resolver cache and in-memory snapshot, and refreshes the tree. Without the
  reload, an explorer node for a new member decompiles a different metadata token (for example
  `AddedByMembers` showing `IAsyncDisposable.DisposeAsync`).
* Do not clear generated nested-type member lists during merge: orphaned Field/Method rows produce
  dnlib `dummy_ptr.{guid}` synthetic types in saved assemblies.

### 13. Partial Edit Method and Add Class Members sources (12/19/2026 09:38 PM)
* Baseline-style `Edit Method (C#)` returns a partial-class skeleton with only the target
  method; `Add Class Members (C#)` returns an empty partial-class skeleton. Both carry the rest
  of the decompiled type in `CSharpSourceDocument.ContextText`/`ContextFileName` (`main.g.cs`),
  which compilation parses as a second syntax tree in the same Roslyn compilation. Every caller
  that rewrites the visible source must preserve the context fields (`source with { Text = ... }`);
  this applies to compile and to completion.
* In `BuildContextSourceWithMemberRemoved`, remove the member's full span before inserting
  `partial ` at `typeDecl.Keyword.SpanStart`; inserting first shifts the member-removal offsets.
* The partial skeleton path requires the target type's parent to be a compilation unit or
  namespace; nested target types fall back to full-class source.

### 14. Ctrl+click navigation wiring and limits (12/20/2026 05:20 PM)
* `CodeView` raises `NavigationRequested` (`CodeNavigationRequest`: 0-based line/column, line
  text, word) on Ctrl+left-click without changing selection or starting a drag, and switches the
  cursor to a hand over identifiers while Ctrl is held. `CodeDocumentView` forwards it to
  `MainWindowViewModel.NavigateToSymbolAsync(doc, line, column, newTab: true)`, which runs
  `CodeSymbolNavigator` off the UI thread and opens the target in a new tab. When
  `DecompileFullType` is true, member targets decompile their declaring type and reveal the member
  via `DecompileResult.TokenLines` (with `DecompiledMemberLocator` as the comments-disabled
  fallback); pending caret moves are stored on `CodeDocumentViewModel` so they survive view
  attachment. Same-document results raise `CaretNavigationRequested` and move the caret directly.
* `CodeSymbolNavigator` uses the per-assembly type/member indexes and O(1)/path-only node lookup;
  do not reintroduce full-tree `EnumerateAllNodes()` or per-call `Module.GetTypes().ToList()` scans
  in its resolution paths.
* The navigator still resolves only types in loaded assemblies (BCL types not loaded are not
  navigable), has limited `var`/LINQ range inference, and picks the first overload without
  argument-type analysis.

### 15. Metadata editing uses snapshot/reload with compaction on delete (12/19/2026 11:45 PM)
* `MetadataEditor` (Core) runs every create/edit/delete/duplicate/assembly mutation on a freshly
  loaded clone of the current module bytes, serializes and validates it, then swaps the live
  module via `LoadedAssembly.ReplaceEditedModule(bytes)`. Failures never mutate the live assembly.
  Create/edit/duplicate writes use `PreserveAll | KeepOldMaxStack` to preserve tokens; deletes use
  a compact writer so removed rows leave no `dummy_ptr.{guid}` synthetic types. Delete operations
  compact rows, so remaining entities can shift token numbers after reload; undo restores exact
  bytes/tokens through `CaptureSnapshot`/`RestoreSnapshot` (clears/sets dirty and in-memory flags).
* Deleting an entity still referenced by remaining metadata/IL is rejected with an error and no
  mutation (references are not rewritten). Editing a method signature keeps its existing IL body
  (call sites inside the method/other members are not rewritten; `KeepOldMaxStack` lets metadata
  write). Type/field/method/property/event dialogs preserve custom attributes/security/impl-map/
  marshal data on edit even when those values are not editable in the UI.
* `MetadataEditorViewModel`/`MetadataEditorDialog` is the unified non-modal dialog (shown from
  `MainWindow` via `MetadataDialogRequested`, exposed as `MainWindow.ActiveMetadataDialog` and
  `MainWindowViewModel.ActiveMetadataViewModel`/`ApplyMetadataDialogAsync`). Tests/automation call
  `SaveAsync()` directly. Metadata undo history stores per-assembly byte snapshots; C# apply and
  reload clear it; Ctrl+Z/Ctrl+Shift+Z/Ctrl+Y only route to metadata undo when focus is not in a
  text editor.

### 16. Completion engine and popup invariants (12/19/2026 11:45 PM)
* `CSharpEditorCompletion.cs` implements `ICSharpEditorService.GetCompletionsAsync` using the
  same compilation setup as `CompileCore` (context document as `main.g.cs`, fast target snapshot,
  reference caches) without emitting IL. Kinds are `Method`, `ExtensionMethod`, `Property`,
  `Field`, `Event`, `Local`, `Parameter`, `TypeParameter`, `Constant`, `Class`, `Struct`,
  `Interface`, `Enum`, `Delegate`, `Namespace`, `Keyword`, `Alias`; `DisplayText` includes method
  parameter lists, `InsertionText` is the bare symbol name, `ReplaceStart`/`ReplaceLength` cover
  the typed prefix (including `@`), `CaretOffset` is 0. It handles `.`/`?.`/`->` receivers via
  syntax lookup with balanced-expression fallback.
* `EditableCodeView` completion provider receives the full editor text plus 1-based caret
  line/column; `EditCodeWindowViewModel.GetCompletionsAsync` rebuilds `_sourceDocument with { Text = text }`
  so `ContextText` survives. Auto-trigger fires on typed identifier chars/digits/`_`/`.` with a
  150 ms debounce and obsolete-request cancellation/generation checks; Ctrl+Space triggers
  explicitly even with an empty prefix. The popup uses an Avalonia `Popup` with
  `ShouldUseOverlayLayer = true` (so window captures include it), is theme-aware and positioned at
  the caret. When open, Up/Down/PageUp/PageDown select, Enter/Tab/click accept, Escape dismisses
  only the popup (the window tunnel handler routes keys through `Editor.HandleCompletionKey`
  before closing the Edit Code window, while Ctrl+Enter/F5 still compile). Accept uses a
  `TextDocument.Replace` edit (undoable), places the caret after the insertion + CaretOffset, and
  suppresses reopening until new input.

### 17. Read-only viewer parity features (12/19/2026 11:45 PM)
* `CodeView` implements lexical brace matching (`BraceMatcher`: C#/IL/XML/text, skips strings,
  chars, comments), highlights the matching pair and jumps with Ctrl+]; Ctrl+G uses
  `GoToLineParser`/`GoToLineDialog` (`line`, `line,column`); zoom is per-view (`ZoomLevel` percent,
  Ctrl+=/Ctrl+-/Ctrl+0, min 20/max 400) and independent from editor font settings; hover symbol
  tooltips resolve through `CodeSymbolNavigator` and `SymbolTooltipBuilder`; `HighlightCurrentLine`
  and `BraceMatchingEnabled` are toggles. `CodeDocumentView` wires the tooltip provider, find
  whole-word/regex options and incremental search entry, Go to Line and Go to Entry Point/Global
  Cctor context items.
* `CodeView` supports wrapped visual rows (word wrap default on) with monotonic layout/hit-testing
  across wrapped rows (see trap 23); wrapping measures the viewer's monospace cell width. The
  bottom zoom ComboBox and Ctrl+wheel zoom live in `CodeDocumentView`, bound to
  `MainWindowViewModel.TextViewerZoom`/`TextViewerMouseWheelZoom`; `CodeView` exposes
  `MouseWheelZoomEnabled`.

### 18. MCP tool surface and IL patch snapshots (12/19/2026 11:45 PM)
* `DnSpy.Extension.Mcp` exposes 44 tools over stdio JSON-RPC (each result content text, errors
  with `isError: true`; stdout must contain only single-line JSON-RPC frames, diagnostics go to
  stderr). Existing 15 tool names/schemas are stable; `list_types`/`list_assemblies` accept
  optional filters/pagination. Editing tools mutate an in-memory workspace copy; `patch_method_il`
  snapshots the pre-first-patch module bytes per `(assembly, method token)` for `revert_method_il`.
  `save_assembly` writes atomically via `AssemblyEditor.SaveAs` and creates a timestamped `.bak`
  when overwriting. `patch_method_il` rejects `calli`/InlineSig operands; invalid-but-writable IL
  is only validated on execution. Tests use in-process `McpServer` with StringReader/StringWriter.

### 19. Settings model, compiler options and Add Type dialog (12/20/2026 12:20 AM)
* `SettingsService.AppSettings` persists all pages' values in `settings.json` and normalizes/clamps
  on load/save; old profiles with only `ShowLineNumbers` migrate to editor + viewer settings.
  `SettingsDialog` exposes `PageKeys`/`SelectCategoryByKey`/`SelectPageIndex`; legacy
  `SelectCategory(0..4)` maps to Environment General, Code Editor General, Decompiler C#,
  Extensions and About for existing automation. Page keys: `environment.general`,
  `environment.fonts`, `decompiler.csharp`, `decompiler.il`, `compiler.autocompile`,
  `compiler.csharp`, `codeeditor.general`, `codeeditor.advanced`, `textviewer.general`,
  `textviewer.advanced`, `output.general`, `assemblerexplorer.general`, `debugger.general`,
  `baml.general`, `repl.general`, `extensions`, `about`.
* Compiler options cross the extension boundary via `CSharpCompileOptions`,
  `CSharpNullableContext` and `ICSharpEditorService.DefaultCompileOptions` (plus trailing optional
  `CSharpCompileOptions? options = null` on compile/completion methods). `CSharpEditorService`
  maps language version, preprocessor symbols, unsafe, overflow checks, optimization and nullable
  context into Roslyn parse/compilation options for compile, completion, prewarm and auto-compile;
  `CompileResultCache` keys include the option values so option changes invalidate cached results.
  `CreateNewTypeSource(NewTypeOptions)` generates Class/Struct/Interface/Enum/Delegate templates;
  generated edit sources include a type-level `// Token: 0xXXXXXXXX RID: N` comment.
* `AddClassCSharpCommand` opens `AddTypeDialog` (non-modal; `MainWindow.ActiveAddTypeDialog`,
  `ConfirmAddType()`, `CancelAddType()`, `MainWindowViewModel.OpenAddTypeEditor`) instead of going
  straight to Edit Code. Automation `add-class` waits for the Add Type dialog; use `add-type-set`,
  `add-type-accept`, then the Edit Code window appears. `AutoCompileEnabled` defaults to true with
  a 750 ms delay (baseline behavior); `EditCodeWindowViewModel.WaitForAutoCompileAsync()` exists
  for tests. Decompiler C#/IL settings map to `DecompilerSettings` and IL disassembler options in
  `DecompilerService`.

### 20. Per-method IL editing, stubs and Copy IL Bytes (12/20/2026 12:20 AM)
* Core `IlMethodEditor` decodes `CilBody` into an editable model (`IlMethodBodyModel`,
  `IlInstructionModel`, `IlLocalModel`, `IlExceptionHandlerModel`): branch/switch targets are
  instruction references and locals are local references so insertion/removal/move keeps
  references valid; operands support numeric/string/length/token/branch/switch/local/param; the
  builder computes offsets, relaxes short branches when `AutoRelaxBranches` is true, optionally
  compresses macros (`OptimizeMacros`), and validates (operand category, token resolution, branch
  targets, exception-handler ranges, stack analyzer including max stack; unreachable code is a
  warning). Apply clones current module bytes, replaces the body, serializes with `PreserveAll`
  (setting `KeepOldMaxStack` on other bodies), then swaps via `LoadedAssembly.ReplaceEditedModule`;
  failures never mutate live state. Unchanged locals keep their original `TypeSig` (compiler-
  generated names with `<`/`>` cannot round-trip through `TypeNameParser` text).
* `IlStubKind`: `Default` (baseline default CIL body: base ctor call / value-type field init /
  out-param defaults / default return), `ReturnDefault`, `ReturnTrue`, `ReturnFalse`, `ReturnNull`,
  `ThrowNull`. `MethodBodyCommands.CopyILBytes` reads raw bytes from the PE file at
  `method.RVA + HeaderSize + instruction.Offset` (falling back to encoding with `UnknownBytes`).
* UI: `IlInstructionsDialog(assembly, methodToken, editor?)` /
  `(MainWindowViewModel? main, assembly, methodToken, editor?)`, public `ViewModel`, `ApplyAsync()`,
  `OnAppliedAsync` callback and `Applied` event; created from `MainWindow` via
  `MainWindowViewModel.IlInstructionsDialogRequested` (`RequestIlInstructions(node)`), exposed as
  `MainWindow.ActiveIlInstructionsDialog`. Applying routes through
  `CompleteIlBodyEditAsync(request, result)`, which pushes a metadata undo snapshot and refreshes
  explorer/documents. Commands: Edit IL Instructions, Replace Method Body with Stub (variants) and
  Copy IL Bytes (Ctrl+B when a code view is focused, not text editing).

### 21. Extension parity APIs and automation contracts (12/20/2026 12:20 AM)
* StringSearcher: `StringSearcherExtension.SearchReferences(workspace, options)` /
  `AssemblySearchService.SearchStringReferences` return `StringReferenceSearchResponse` with
  IL ldstr hits, constants (fields/properties/parameters) and custom-attribute strings, tokens,
  IL offsets, formatted literal, match spans and filters. Existing `SearchStrings` stays IL-only.
* Analyzer: default `Analyze` keeps the old group contract (existing tests expect one `Callers`
  group for events) while adding extended categories for methods/types/fields/properties; use
  `AnalyzeDetailed`/`AnalyzeReport` for event Accessors/Raised By/Overrides/Implemented By and
  tree metadata (`AnalysisSection.Category`, `CanAnalyzeFurther`, etc.).
* BAML: all baseline record kinds parse/write/convert (ClrEvent, Comment, XmlAttribute,
  ProcessingInstruction, DefTag, EndAttributes, LastRecordType); options live in
  `BamlDecompilerExtension.Options` (`BamlDecompilationOptions`) and `DisassembleBytes`.
* Debugger: extended contracts live in `DebuggerContracts.cs` (`IAdvancedDapDebuggerService`,
  `IExtendedDebuggerExtension`, `DapBreakpointSpec`, `DapLaunchRequest`, `DapExceptionSettings`,
  `DebuggerWindowOptions`, `DapDebuggerService`/`DebuggerExtension` concrete methods).
  `DebuggerWindow(main, assembly, options)` accepts `DebuggerWindowOptions` (stop-at-entry default,
  output category defaults); public helpers open breakpoint/exception/attach/start/environment
  dialogs, toggle breakpoints by file/line, detach/restart/start-without-debugging. MainWindow
  passes `DebuggerWindowOptions(DebuggerStopAtEntryDefault)` and sets Breakpoint/Code view wiring
  still reports via `Breakpoint` APIs on `DebuggerWindowViewModel`.
* Automation additions: `add-class` stops at the Add Type dialog (`add-type-set`,
  `add-type-accept`, `add-type-cancel`); `edit-il-instructions`, `il-instructions-apply`/
  `il-instructions-close`, `replace-method-body-stub [kind]`, `copy-il-bytes`,
  `select-settings-page <key>`, `edit-code-caret <line> <col>`, `edit-code-complete`,
  `edit-code-accept-completion [index]`, `metadata-dialog <kind>`, `metadata-dialog-ok`/`-close`,
  `debugger-open/break/launch/wait-stopped/wait-exit/continue/close`. `screenshot-dialog` captures
  Settings, Save Assembly, Debugger, Edit Code, Metadata, IL Instructions or Add Type dialogs.

### 22. Original-vs-rebuild comparison setup and example extensions (12/20/2026 02:35 AM)
* Baseline dnSpy runs under Wine/Xvfb from a temp symlink copy of the baseline checkout's Windows
  publish directory (the directory pointed at by `DNSPY_BASELINE_DIR` in `.env`); remove
  `Example1.Extension.x.*` and `Example2.Extension.x.*` from that copy before capturing screenshots.
  Normal development builds still include `DnSpy.Extension.Examples.*` for the test suites;
  remove it from any dev output copy used for UI captures. Published artifacts and release
  archives exclude it automatically.
  Leaving the example extensions loaded adds the Extension menu, toolbar `Item #2` combo, and green
  tree colorizer, which contaminates visual comparisons.
* Baseline's green `Types:` document appears when double-clicking the assembly root and is the
  baseline's normal assembly-summary document (also in clean reference screenshots), not example
  output; open a type for normal C# decompilation.
* Comparison scripts/screenshots/report live in a temporary comparison workspace (`REPORT.md`,
  `original/`, `recreate/`, `scripts/`); baseline automation syntax is in the baseline checkout's
  `dnSpy/Automation/README.md`. Rebuild automation lacks window-management
  probes for Wine dialogs; use `xwininfo -root -tree` plus `xdotool windowmove/windowfocus/...`
  under bare Xvfb for real keyboard/pointer tests (Avalonia top-level windows do not appear in
  `xdotool search --name`).
* Key baseline-vs-rebuild parity findings (see the report for detail): Edit Code completion popup
  uses Roslyn trigger/commit/Enter rules, no initial selection, icon+name-only list with separate
  syntax-highlighted description popup and 16 category filters; baseline emits `// Token: ... RVA:
  ... File Offset: ...` comments for every member by default; baseline's read-only viewer has
  word wrap enabled by default and a Replace row/incremental search/zoom combo; baseline tree has
  Assembly → Module → PE/Type References/References/namespace nodes and hides compiler-generated
  members in C#; baseline has a Window menu/Windows dialog and tab context menu; metadata delete
  asks confirmation for Type/Method/Field; settings have 56 pages (incl. disassembler/hex/
  bookmarks/MCP/background image/VB).

### 23. Viewer P0: word wrap, replace, incremental search, zoom, GoTo (12/20/2026 03:10 AM)
* `CodeView` lays out wrapped visual rows over logical lines (`WordWrap` defaults true, bound
  two-way to `DocumentViewModel.WordWrap`). Wrap layout is cached by width/document/font/tab/zoom
  and recalculated on changes; rendering, hit-testing, drag selection, caret movement
  (Left/Right/Up/Down/Home/End/PageUp/PageDown), match scrolling, Ctrl+click and tooltips use
  visual rows; line numbers render on the first row only and continuation rows indent to the
  logical line's leading whitespace. Wrapping uses the viewer's measured monospace cell width.
* `DocumentViewModel`/`CodeDocumentView` support a replace row (`Ctrl+H`, Replace Next/All,
  regex capture expansion, undo/redo/revert, `IsModified`), shared search persistence across
  documents, and a distinct incremental-search mode (`OpenIncrementalSearch`, case-sensitive when
  query contains uppercase, Enter/F3 accepts, Esc/click cancels and restores caret). `CodeView`
  Ctrl+wheel and the bottom zoom ComboBox (`20..400`, `100 %`, Enter commits/Esc reverts, preset
  step table) bind to `MainWindowViewModel.TextViewerZoom`.
* GoTo Line dialog disables OK and tints invalid input live. `GoToTokenDialog` (Ctrl+D) and
  `GoToMetadataTableRowDialog` (Ctrl+Shift+D) validate tokens/rows (`TypeDef 6`, `0x02000006`,
  `02000006`, `0x02 6`) and resolve to loaded definitions or descriptive row info; code context
  menu adds Open in New Tab, Edit Type, Go to MD Token/Table Row, Copy MD/Full Name, Analyze,
  Search MSDN and Replace. `CodeView.ContextPosition`/`HasContextPosition` and
  `CodeDocumentView.TryGetContextToken`/`ResolveContextTarget` expose right-click context for the
  debugger integration.
* `MainWindow` wires the viewer integration: `TextViewerWordWrap` setting plus View menu toggle
  and the `Ctrl+E, Ctrl+W` chord, Ctrl+I incremental search, Ctrl+D
  `CodeDocumentView.OpenGoToTokenDialog`, F3/Shift+F3 find stepping when find is closed, Ctrl+H
  Replace, viewer undo/redo routed to `DocumentViewModel.UndoTextEdit`/`RedoTextEdit` before
  metadata undo, and the status bar zoom text bound to `TextViewerZoom`.
  `CodeDocumentView.ZoomLevel` binds to `TextViewerZoom`; `MouseWheelZoomEnabled` is on `CodeView`.

### 24. Metadata dialog parity and delete safety (12/20/2026 03:10 AM)
* Type/Method/Field deletion asks a Yes/No confirmation (`ConfirmDialog`; baseline messages),
  while Property/Event/Resource delete immediately. `Alt+Enter` opens the matching metadata
  editor for the selected tree node or active document definition; `Del` deletes tree/document
  definitions when focus is not a text editor.
* `MetadataEditorViewModel` validates live and exposes `HasError`/`ValidationError`/`CanSave`; the
  dialog binds OK `IsEnabled` to `CanSave` and shows footer errors before clicking. Duplicate uses
  a compact 450×170 dialog with live duplicate/invalid-name validation and red border.
* Unified dialog tabs/editors cover Type (Main/Base Type/Interfaces/Generic Params/Custom
  Attrs/Sec Decls), Method (Main/Signature/Params/Generic Params/ImplMap/Overrides/Custom
  Attrs/Sec Decls), Field (Main/Field Type/Marshal/ImplMap/Custom Attrs/constant/offset/initial
  value), Property (Main/Signature/Getters/Setters/Other Methods/Custom Attrs), Event
  (Main/Type/Methods/Other Methods/Custom Attrs), Assembly (Main/Custom Attrs/Sec Decls),
  Module (`EditModule`), Resources (embedded/assembly-linked/file-linked create/edit/delete),
  and Namespace (rename/move/delete). Core `MetadataEditor` handles module/resource/namespace
  mutations and preserves CAs/declsecs/implmap/marshal/overrides on edit and duplication.
* Create Assembly / Create NetModule use `AssemblyWorkspace.CreateAssembly`/`CreateNetModule`:
  they serialize an empty dnlib `ModuleDefUser`/`AssemblyDefUser` to PE bytes, load it as a dirty
  in-memory `LoadedAssembly` at a virtual `<name>.dll`/`<name>.netmodule` path (or user path), and
  open the `CreateAssemblyDialog` with live name/path/duplicate validation. Netmodules have no
  assembly manifest, `IsNetModule` is true, and `CSharpEditorService` skips the target module as a
  self metadata reference for netmodules. `MetadataEditor`/`ModuleUtils` implement Convert
  NetModule to Assembly, Convert Assembly to NetModule (single manifest module required), Merge
  with Assembly (`ModuleMerger` with token remapping, rejecting self/dependency merges), and
  multi-module Add/Remove NetModule; Create Assembly/NetModule accept CLR version, MVID, identity,
  culture/public key/hash/attributes and custom attributes/declsecs. Resource `.resources`
  element/image editors and resource create/save variants live in the resources batch (see trap
  45+ notes). CA editor supports primitives/string/bool/type/enum/arrays and byte-level struct
  blobs (C#/CLR reject struct CA arguments at compile/runtime, see trap 37). Module/Resource/
  Namespace automation commands exist via MainWindowViewModel (`EditModuleCommand`,
  `Create*ResourceCommand`, `DeleteResourceCommand`, `RenameNamespaceCommand`,
  `MoveNamespaceTypesToEmptyCommand`, `DeleteNamespaceCommand`).

### 25. Debugger P1: options model, filters, dialogs, Modules (12/20/2026 03:10 AM)
* `DebuggerContracts.cs` defines `DebuggerSettingsOptions` (~42 baseline properties with baseline
  defaults), `DebuggerSettingsKeys` AppSettings property-name constants, extended
  `DebuggerWindowOptions`/`DebuggerWindow` constructor accepting settings, `DapBreakpointSpec`
  trailing fields `Filter`, `ConditionKind` (IsTrue/WhenChanged), `ContinueOnHit`, and DAP module
  events via `IDapModuleDebuggerService`. Wired to real behavior: hex/digit separator formatting
  (`X2/X4/X8/X16`, `_` groups), local/parameter sorting, variable/member filtering and
  formatting options, changed-variable highlighting, client-side step filters (`justMyCode`,
  property/operator/system-module filters), output categories, exception conditions, and
  stop-at-entry default. Adapter-dependent toggles (PropertyEval function calls, JIT
  optimization suppression, MDAs, anti-anti-debug, async debugging, return values, CreateProcess)
  are disabled in the Settings page with "not supported by netcoredbg adapter" notes.
* Breakpoint Settings dialog evaluates `Conditional Expression` (`Is true` or `When changed`
  client-side comparing previous hit value), Hit Count (`=`, `Is a multiple of`, `>=`), `Filter`
  (client-side boolean expression over `MachineName`, `ProcessId`, `ProcessName`, `ThreadId`,
  `ThreadName`, with comparison/arithmetic/string helpers; netcoredbg has no DAP filter field),
  and Log Message + Continue execution (checked = tracepoint logs and continues; unchecked = logs
  and stops). Validation is immediate; errors still stop like baseline.
* Debug Program dialog has engine list (only `.NET` available on Linux and Windows; `.NET Framework`/Unity
  entries explain unavailability), Runtime Version (from `dotnet --list-runtimes`), Break at
  (mapped to `stopAtEntry`; netcoredbg has only one early-stop mode), executor fields
  (`UseHost`/`Host`/`HostArguments`/`Timeout` persisted in `DapLaunchRequest`), environment
  `KEY=value;` preview, red field validation (`Missing filename`/`The file doesn't exist`),
  auto-filled working dir, host launch (`UseHost`/`Host`/`HostArguments`), runtime roll-forward,
  per-file options persisted in AppSettings. Attach dialog is multi-select and has seven columns
  (Process/ID/Title/Type/Architecture/Filename/Command Line; Title from `/proc` comm/status,
  architecture/filename best-effort `/proc`/ELF via `IDebuggerProcessDetailsProvider`), managed
  detection with non-managed rows disabled, and prefix filter syntax `-p/-i/-t/-T/-a/-f/-c` with
  `!` negation. Exception Settings persists categories, conditions, custom COM/HRESULT codes,
  break-all and ignore-unhandled; module equals/not-equals conditions are enforced client-side
  after stop. `ModulesDialog` is fed from DAP `module` events and supports Go to Module/Load/Save/
  open folder/copy/sort/search; Memory/Disassembly panes use ClrMD/Iced real fallbacks when the
  adapter reports `readMemory`/`disassemble` E_NOTIMPL; Autos (derived) and Static Fields evaluate
  real names in the selected frame; multi-process sessions provide a Processes pane and
  Continue/Break/Detach/Terminate All and per-process step commands.

### 26. Assembly Explorer + main shell P0-B (12/20/2026 12:05 PM)
* `AssemblyTree` builds Assembly → Module (`*.dll`/`*.exe`) → `PE` (real dnlib DOS/File/Optional/
  section/CLR/metadata header, stream and table summary nodes via `PeTreeBuilder`), `Type
  References`, `References`, `Resources` and namespaces (`{ }` for empty) → types. Types show
  `Base Type and Interfaces` and `Derived Types` folders then members in configurable order
  (default Methods, Properties, Events, Fields, Nested Types); property/event accessor methods are
  children of the property/event; method labels include return type (`Name(params) : ReturnType`);
  compiler-generated members/types are hidden in C# view and shown in IL view or when
  `ExplorerShowCompilerGeneratedMembers` is set. Base/Derived/TypeRef link nodes use token 0 so
  they never shadow real TypeDefs. `LoadedAssembly.FindNodeByToken` resolves a token by walking
  only the module → namespace → declaring-type path and caches results;
  `FindNodeByTokenIncludingHidden` uses a lazy alternate root with compiler-generated nodes/IL
  visibility and never rebuilds a tree on a lookup. Do not call `EnumerateAllNodes()` or
  `Module.GetTypes().ToList()` for ordinary token/type lookup.
* Explorer expansion is asynchronous: `TreeNodeViewModel.IsExpanded=true`/`BeginExpand()` shows
  an indeterminate `ProgressBar` loading row and runs `AssemblyTreeLoader.LoadChildrenAsync`
  (serialized off the UI thread), then materializes children in batches. `ExpandAndLoad()` stays
  synchronous for programmatic selection/tests. Derived Types computation is lazy inside its
  folder factory. `CollapseAll`/`CollapseUnused`/`CaptureState` walk only already-materialized
  children and never call `LoadChildren`.
* Explorer open semantics: a single tap/click on an actionable node opens it in the active tab
  (replacing a non-modified, non-editable document in place), Ctrl+click opens a new tab, Enter
  opens in the active tab and Ctrl+Enter in a new tab, and double-click does not open a second
  time. Opening a member with `DecompileFullType` (default true) decompiles its whole declaring
  type and reveals the member; context menu "Open in New Tab" and search/analyzer new-tab paths
  pass `forceNewTab: true`. Dirty or editable active documents are never replaced.
* Explorer settings (`ExplorerShowMetadataTokens`, `ExplorerShowAssemblyVersion`,
  `ExplorerShowAssemblyPublicKeyToken`, `ExplorerSingleClickExpandNodes`, `ExplorerSyntaxHighlight`,
  `ExplorerShowCompilerGeneratedMembers`, `ExplorerMemberOrder`, `ExplorerFilterDraggedItems`) are
  persisted; member-order swaps update the live tree; refresh preserves expanded/selected state;
  external `.dll/.exe/.winmd` file/directory drop loads assemblies recursively, top-level node
  drag reorders roots, and `ExplorerFilterDraggedItems` applies the All/AllSupported/DotNetOnly
  drop filter (showing an all-filtered message when nothing remains). Explorer supports
  multi-selection with multi-node context actions, keyboard-selection debounced open, and
  reference resolve-and-load from search paths.
* Shell has File/Edit/View/AsmEditor/Analyze/Debug/Window/Help menus, tab context menu + middle-
  click close + Ctrl+F4/Ctrl+T, fullscreen (`WindowState.FullScreen`, Shift+Alt+Enter), baseline
  themes (`Blue`, `Dark`, `Light`; dark method `#FF8000`, namespace `#FFD700`, comment `#57A64A`,
  current line `#464646`, selection `#3399FF`), `WindowsDialog`, `AboutDialog`,
  `RuntimeAssemblyPickerDialog` (Open from GAC/runtime), `OpenListDialog` (saved assembly lists)
  and `StringReferencesDialog` (Find String References in Module). Save Code (`Ctrl+S` for
  decompiled/resource docs via `MainWindowViewModel` shell commands) and Save All (`Ctrl+Shift+S`
  when dirty docs exist; otherwise Save Assembly As fallback) are wired. Tab groups support any number of
  horizontal/vertical split groups (`MainWindowViewModel.TabGroups.cs`): `TabGroups` owns
  `TabGroupViewModel` instances with independent documents, active document, back/forward stacks
  and tab histories; the document grid is rebuilt dynamically for the current group count. Window
  and tab context menus create/move/close/merge groups, and pointer dragging reorders tabs within
  a group or moves them to another group. Container nodes open lightweight summary documents
  (`MainWindowViewModel.Summaries.cs`), and Back/Forward history is per-group and covers summary,
  resource, metadata and module documents. Merge with Assembly, Edit Assembly Attributes (C#),
  Create/Convert/Add/Remove NetModule, the editable Hex viewer, Bookmarks and the docked String
  References panel are implemented; shell tool windows support hide/show, Explorer placement
  (Left/Right/Bottom), persisted layout and splitter sizes, plus tool-window show/hide CLI flags.
  Single-instance forwarding, window geometry/state persistence, full session restore (tab groups,
  per-tab zoom, navigation state, dependency paths), `--settings`/`--culture`/`--new-tab`/search
  CLI switches, `.dntheme`/high-contrast themes, 15 embedded baseline culture catalogs bound
  through `CultureService` (chrome/menus/settings labels), and the GitHub-releases update checker
  are wired.
* `Documents`, `ActiveDocument`, `_backStack`, `_forwardStack` and `_tabHistories` resolve through
  `ActiveTabGroup`; do not add shadow copies. When a document is replaced in place, transfer its
  group history with `SeedHistoryForNewDocument`; tab activation saves/restores the per-tab stacks.

### 27. Settings P1: search, startup restore, debugger options, BAML options (12/20/2026 12:05 PM)
* `SettingsDialog` has a page search box (`SetSearchQuery`, `FocusSearch`, `FilteredPageKeys`,
  `SearchQuery`, `IsSearchEmptyStateVisible`), Ctrl+F/Ctrl+E focus, filtered/highlighted tree,
  persists last page (`AppSettings.SettingsLastPageKey`), footer `Reset to defaults` + `Cancel` +
  `OK` (public `SaveSettings()` and `SaveButton` name retained), live theme preview reverts on
  cancel. Startup restore uses `SavedAssemblies`/`SavedTabs` (`RestoreLastAssemblyOnStartup`,
  `RestoreTabsOnStartup`, default true) and is posted at `DispatcherPriority.Background` after
  construction so the first frame is not blocked; restored tabs open with `forceNewTab: true`.
  `DecompileFullType` applies to explorer member opening, Ctrl+click/reference navigation and
  token navigation. Applying settings refreshes open BAML tabs and re-decompiles open C#/IL
  documents in place through `ReplaceDecompiledContent` (preserving caret/scroll).
* `AppSettings` carries full baseline debugger options whose property names match
  `DebuggerSettingsKeys` (all ~40 `DebuggerUseHexadecimal`, `DebuggerSortLocals`, … keys);
  `MainWindowViewModel.BuildDebuggerSettingsOptions()` produces `DebuggerSettingsOptions` and
  `MainWindow` passes it to `DebuggerWindowOptions` (wired by the debugger code integration).
  `BuildBamlDecompilationOptions()` and `BamlDecompilerExtension.Options` are updated on startup,
  settings apply and before resource decompile; BAML formatting changes refresh open BAML tabs.
  IL page adds portable-PDB `ShowSequencePoints`/sequence-point comments (`// sequence point:`),
  instruction bytes, opcode comment post-processing, and models sort/hex/XML-doc options that
  ICSharpCode.Decompiler 11.3 does not expose. Output timestamp default format is `HH:mm:ss.fff`.
  Text Viewer/Code Editor tab sizes allow 1..60 (CodeView/EditableCodeView clamps use 60).
  `TextViewerMouseWheelZoom` binds `CodeView.MouseWheelZoomEnabled` in CodeDocumentView.
* REPL settings cover language (C#/VB), font, word wrap, line numbers, highlight current line,
  tab/indent size, convert-tabs, mouse-wheel zoom and zoom in `AppSettings` and the Settings
  dialog; the C# Interactive and Visual Basic Interactive pages bind `Repl*` and `ReplVb*` fields,
  and `MainWindowViewModel.ApplySettings` reapplies the selected language's values. Settings pages cover Hex Editor Default (General,
  `hexeditor.default`)/Scroll Bars/Advanced/Debugger Memory, Background Image, Disassembler (syntax selector + live preview wired to
  `Core/DisassemblerSettings`), per-language Code Editor (default/C#/VB) with
  General/ScrollBars/Tabs/Advanced, Text Viewer, Output, REPL, Debugger (incl. output logger),
  MCP (in-app host enable/host/port/log), BAML, Bookmarks, Assembler Explorer, Extensions and
  About. `compiler.visualbasic` and VB compilation remain omitted because VB compilation is not
  a real path. Text Viewer Advanced wires reference/keyword highlighting, indent guides,
  block-structure lines/kinds, XML documentation quick info, cut/copy-blank-line behavior,
  line separators, margins, minimum spacing, word-wrap glyphs, URL hyperlinks, scrollbars and
  blank/non-alphanumeric line compression. `CodeView` maps compressed visual rows back to
  logical caret/selection lines through its unified cached layout; disable
  `CompressBlankLines`/`CompressLinesWithoutAlphanumeric` in tests that assert raw wrapped-row
  counts. Per-language/localization keys live in `Resources/` (15 baseline catalogs embedded;
  visible chrome/menu/settings labels bound via `Localization.T`).
* Decompiler option parity: `DecompilerLayoutTransform`, `DecompilerAstPostProcessor` and
  `DisassemblerEntityProcessors` implement C# member/system-using sorting, field initializer
  placement, empty default constructor insertion, internal/private modifier post-passes/default
  layout, fully-qualify options, readability parentheses, force-show all members, one custom
  attribute per line, hexadecimal literals, source-code/5-slot decompilation ordering and IL XML
  docs, member sorting and hexadecimal numbers. `DecompilerLayoutSettingsSync.Apply` lets Settings
  apply the C# layout options live; `MainWindowViewModel.ApplyDecompilerPreferences` and
  `ApplyOwnedDecompilerSettings` also map them for normal startup/settings apply. Calli output
  toggles between baseline pseudo `calli(...)` syntax and function-pointer invocation expressions
  through `EmitCalliAsInvocationExpression` (`CSharpEmitCalliAsInvocationExpression`).
* Visual Basic decompilation uses `DecompilerLanguage.VisualBasic` and the native AST printer
  (`VisualBasicAstPrinter`, Core): it decompiles to the C# AST once and prints VB directly,
  preserving `' Token: ...` comments/token-line mapping. There is no C#-text conversion fallback:
  custom events, operator overloads, pattern matching, switch expressions, throw expressions,
  `await using`, async foreach, iterator local functions, `goto case/default`, `sizeof`,
  `stackalloc` and unsafe constructs are all printed natively (with VB-specific lowering where VB
  lacks a matching syntax). `DecompilerLanguageUi`/`SelectedLanguageIndex` map C#=0, IL=1, VB=2, Mixed=3;
  Explorer context menu, View → Language and View expose VB and Mixed `IL with C#`; and
  `VisualBasic`/`VB` profile language values normalize to the same language.

### 28. Debugger code-view integration: glyph margin, PDB mapping, breakpoint store (12/20/2026 12:05 PM)
* `DebugCodeMappingService` maps displayed decompiled C#/IL lines to original source file/line:
  decompiles with `CSharpDecompiler.CreateSequencePoints`, resolves IL offsets through the
  assembly's portable PDB via System.Reflection.Metadata, re-applies token comments and maps line
  numbers (matches PDB points by generated IL range and associates folded continuation points
  with the previous visible statement). Documents without PDB/source mapping report a status and
  never create bogus breakpoints; PDB-less/IL lines fall back to real DAP function breakpoints
  (`setFunctionBreakpoints`) labeled as method-entry. The vendored patched netcoredbg implements
  DAP `gotoTargets`/`goto` via `ICorDebugILFrame::SetIP` (capability-gated Set Next Statement;
  see trap 36); Unwind to Frame stays honestly capability-gated with engine evidence (trap 36).
  Breakpoint store persists in AppSettings, supports labels, reset hit counts, temporary
  breakpoints for Run To Cursor, module breakpoints, tracepoint caller keywords, and hover popup
  buttons in CodeView and editable IL glyph margins.
* `DebugCodeIntegrationService` (lives on `MainWindow.DebugIntegration`, auto-resolved by
  `CodeDocumentView`) owns a session-wide breakpoint store persisting across DebuggerWindow
  close/reopen, mirrors `DebuggerWindowViewModel.Breakpoints` changes, tracks current stopped
  frame (`CurrentSourceLocation`), maps add/toggle/remove/update/enable-disable/clear-all/class
  breakpoints, exception type enabling and Start/Attach/Start-Without-Debugging dialog requests.
  Class breakpoints are implemented as real method-entry source breakpoints resolved from PDB.
* `CodeView` renders a glyph margin (`CodeGlyphMargin.cs`) before line numbers with enabled/
  pending/disabled/advanced breakpoint, tracepoint, warning/error and current-statement arrow
  markers; click toggles mapped breakpoint, double-click opens Breakpoint Settings, Ctrl+F9
  toggles enable/disable, hover tooltip shows file:line/status/options. `CodeDocumentView` has a
  top debug context group (Start Debugging F5, Add/Delete Breakpoint F9, Add Tracepoint, Enable/
  Disable Ctrl+F9, Breakpoint Settings, Add Class Breakpoint/Tracepoint, Break When Exception
  Thrown, Show Next Statement, Go To Disassembly) and exposes `DebugGlyphMarkers`,
  `CurrentDebugMap`, `ResolveContextTarget`. MainWindow routes F9/Ctrl+F9/Ctrl+Shift+F9, F5/
  Ctrl+F5/F10/F11/Shift+F11/Shift+F5/Ctrl+Shift+F5/Ctrl+Alt+Break/Alt+Multiply to the active
  debugger/store, and passes full `DebuggerWindowOptions` built from settings. Hover popup
  buttons (Delete/Enable/Disable/Edit Settings/Tracepoint) and editable-IL glyph margins
  (`EditableGlyphMargin` in `EditableCodeView`) are implemented.

### 29. Panels parity, Export to Project and Save Module wiring (12/31/2026 11:05 PM)
* Search uses `AssemblySearchService.SearchAdvanced` (`AdvancedSearchOptions`/`AdvancedSearchResult`):
  baseline target kinds, locations (All/Selected/Same folder/Selected type), match-any-term,
  `/pattern/` implicit regex, resource text/name scanning, framework filtering
  (`FrameworkAssemblyDetector`, loaded assemblies only), compiler-generated filtering, 10,000-result
  cap with `Truncated` status and live 500 ms debounce. Result context menu supports Open/New Tab,
  Copy MD Token/Full Name, Analyze and Search MSDN. `Ctrl+Shift+K` focuses search (Ctrl+Shift+F alias).
* Analyzer supports multiple roots (`AnalyzerPanelViewModel.Roots`, dedupe, remove-root, Del),
  `AnalyzeReport` extended categories, token suffix toggle, syntax-highlight toggle, tab-indented
  copy, context menu (Go to Reference/New Tab/Analyze/Copy/Remove/Show Tokens/Syntax Highlight/
  Single-click Expand) and Ctrl+Shift+R. Output has real sources (`Application`/`Extensions`/
  `Debugger`/dynamic), Clear All Ctrl+L, Save Ctrl+S, Word Wrap Ctrl+E,Ctrl+W, line numbers
  (`AppSettings.OutputShowLineNumbers`), timestamps (`HH:mm:ss.fff` default), context-menu copy.
  String References is a docked bottom panel (`StringSearcherPanelViewModel`/
  `StringReferencesPanelView`, thin dialog host kept for compatibility) over
  `SearchStringReferences` with multi-module explorer selection scope, live filtering, sortable
  colored columns, filter syntax help, persisted options, exact-offset follow and refresh hooks.
  Analyzer adds lazy expandable nested children, PDB-backed `SourceLine`/`SourcePath`, exact
  "Go to Reference in Code" navigation, live refresh and persisted panel options.
* REPL uses `ReplEditorView` (AvaloniaEdit semantic-highlighted input) + `ReplHistory` (max 100,
  Alt+Up/Down, Ctrl+Alt+Up/Down same-text), combined transcript prompt/runs with continuation
  mode, `IsCompleteSubmission` gating, streaming output with cancel/reset, first-run Roslyn logo
  and help, `.rsp` config/`#r`/`#load` search paths, `#reset noconfig`, and both C# and Visual
  Basic interactive sessions (`ReplLanguage`). `ReplWordWrap` defaults true; per-language REPL
  settings are persisted.
* Export uses `ProjectExporter.Export(..., ProjectExportOptions, IProgress, CancellationToken)`
  (multi-module overload preserved alongside the old flat API): solution creation, VS2005..VS2022
  versions, legacy csproj (SDK props/targets imports for modern targets so it builds) and SDK-style
  csproj, project GUID/root namespace/nullable/project references, unpack resources, `.resx`
  creation, BAML→XAML via an injectable callback. `ExportToProjectDialog`/`ExportToProjectViewModel`
  are shown non-modally from `MainWindow` (`ActiveExportToProjectDialog`); `ExportWithDialogAsync`
  raises `ExportToProjectDialogRequested` when a dialog host is attached and falls back to the old
  folder-picker export otherwise. The view model receives the workspace `DecompilerPreferences`
  and thread count (the dialog's Export builds `ProjectExportOptions` with both), starts from the
  workspace C#/VB language and persists its project version in
  `AppSettings.ExportToProjectVersion`. Automation: `export-dialog [directory]`,
  `export-dialog-run`, `export-dialog-close`.
* Visual Basic project conversion is transactional: all C# sources and the project XML are
  converted in memory first; any conversion or designer-split failure throws and is reported as an
  export error (CLI exit 1) with no placeholder `.vb` and no deleted C# sources. On success the
  `.vbproj`, `.vb` sources and removed `.cs` files are committed together. CLI and UI exports use
  the same canonical project tree under `<output>/<assembly>/`; the single-module CLI path keeps
  that tree only and reports `ProjectExportResult.Files.Count` from the actual files on disk.
* Save Module uses `ModuleSaveOptions` (real dnlib fields only: `MetadataFlags`, heap order,
  `MetadataHeaderOptions`, `TablesHeapOptions`, `Cor20HeaderOptions`, `PEHeadersOptions`,
  `ModuleKind`, `ShareMethodBodies`, checksum/MVID section, PDB state, mixed mode for non-IL-only
  modules) via `AssemblyEditor.SaveAs(assembly, path, options?)`. `SaveModuleDialog`
  (Main/MD Writer Options/Metadata/Cor20/PE) is shown from `MainWindow` via
  `SaveModuleDialogRequested`/`SaveModuleCommand`, saved through
  `MainWindowViewModel.SaveAssemblyWithOptionsAsync`; the existing simple Save Assembly dialog
  (`SaveAssemblyDialog`, `.bak` default on) is unchanged. PDB output is only written when the
  module has `PdbState`; mixed-mode on IL-only modules is a validation error. Automation:
  `save-module-dialog [path]`, `save-module-dialog-confirm`, `save-module-dialog-close`.
* Bookmarks: `Bookmarks.cs`/`BookmarkPanelViewModel` persists `AppSettings.Bookmarks`
  (`SavedBookmark`) per profile, resolves token→line through `TokenLines`/`DecompiledMemberLocator`,
  merges enabled/disabled glyphs with debug markers in `CodeDocumentView`, and exposes the
  Bookmarks bottom dock (`BookmarksPanelView`) plus Edit/View menus, Ctrl+F2 toggle, F2/Shift+F2
  navigation, Ctrl+K/Ctrl+B chords, same-label/in-document navigation, search filter syntax
  (`-n/-l/-o/-m`), sortable multi-select columns, export/import JSON/XML, copy formatted,
  enable/disable all/matching, and persisted display options (tokens/module/parameter/declaring/
  return types/namespaces/intrinsic keywords).
* Hex viewer: `Controls/HexView.cs` (`HexDocument`) is an editable hex/ASCII buffer (overwrite/
  insert, undo/redo, paste/fill, dirty state, save with PE reload validation) hosted by
  `CodeDocumentView` for `CodeDocumentKind.Hex`; `MainWindowViewModel.OpenHexAsync` opens module/
  file/resource/method-body bytes and offsets in a tab, records Back/Forward history and disposes
  the `HexDocument` on tab close. Hex search finds byte patterns/ASCII, GoTo supports
  file/RVA/current/percentage/token/table-row/range, copy formats cover hex/ASCII/C-style/C#/VB
  arrays/offset/RVA/value/UTF8/Unicode, paste/paste-special and metadata-blob paste, PE/metadata
  structure tooltips and clickable references work, and metadata table sort covers the baseline's
  19-table allowed set.

### 30. Test/automation speed: no fixed sleep-like delays (12/20/2026 03:50 AM)
* `AutomationRunner.SettleAsync` yields only one short (≤16 ms) delay between two render-priority
  dispatcher passes; commands already await their real work. Polling loops in tests use 5–10 ms
  intervals (condition-checked, exit early); fixed waits use event-driven waits (`WaitUntilAsync`,
  `WaitForAutoCompileAsync`, breakpoint-count waits) or an intervening click at a different
  position instead of waiting out the double-click interval. Showcase `wait` steps exist only around the debugger stops.
* Remaining `Task.Delay(250)` calls in `CSharpCompletionUiTests` are negative assertions that must
  outlast the 150 ms completion debounce timer before asserting no popup/provider call; do not
  shorten them below the debounce. DAP tests still launch netcoredbg per test (the dominant cost);
  do not add shared-session state between tests.
* Absolute line numbers in automation scripts are fragile: token/RVA comments added a line before
  the class members, so `edit-code-caret` targets must be rechecked against generated source
  (showcase completion caret is line 13).
* The Avalonia headless xUnit runner serializes tests on one UI session per process. Use
  `scripts/run-app-tests.sh <DnSpy.App.Tests.dll> [shards]` (called by `build.sh` with the
  script's default of `nproc`, capped at 8) to run test classes in parallel processes;
  `-class` filters are balanced by tested weighted method counts. Whole-suite timings remain
  CPU-bound because Avalonia/Skia tests consume the available cores.

### 31. Debug C# maps mirror decompiler post-processing (12/21/2026 01:30 AM)
* `DebugCodeMappingService.BuildCSharpMap` must call `DecompilerService.ConfigureDecompiler` and
  `DecompilerAstPostProcessor.Apply` before rendering the tree; otherwise layout/option transforms
  change displayed lines relative to the raw decompiler output and the line map produces no source
  mappings. `AstPostProcessor` is public so the mapping service can use the same pipeline.

### 32. Tab switches recreate CodeDocumentView instances (12/21/2026 01:30 AM)
* The tab-group document `ContentControl` recreates its `CodeDocumentView` when switching between
  documents. Tests must call `GetDocumentView(doc)` again after activating a different tab instead
  of holding an earlier view reference; view state (caret/scroll) is restored from the document,
  not from object identity. `session.GetDocumentView(doc)` looks up the visible view bound to the
  requested document.

### 33. Compression scales rows, explorer selects on press (12/21/2026 05:49 AM)
* Baseline line compression (`LineCompressor`, SCALE = 0.75) shrinks blank/non-alphanumeric lines
  to 75% height/font; it never removes rows. `CodeView` mirrors this with per-row
  `IsCompressed` + prefix-sum `RowTopScales`: use `GetRowTop`/`GetRowHeight`/`GetRowAtY` for every
  Y calculation (render, hit-testing, scrolling, caret, glyphs) instead of `row * _lineHeight`,
  which hides `{`/`}` lines when rows are skipped. Long (>150 chars) lines stay uncompressed.
* Explorer row presses run in the Tunnel phase with `handledEventsToo` on `ExplorerTree`:
  TreeViewItem marks pointer presses handled before they bubble to the TreeView, so a bubble-only
  handler never expands rows or updates selection. `ExplorerTree_Tapped` also selects/expands as a
  backstop. Rapid member clicks share one decompilation through the per-key semaphore in
  `DecompilerService.Decompile`; stale completions must not call `SelectNodeIfLoaded`.
* Explorer label colors follow baseline `MetadataTextColorProvider`: constructors take their
  declaring type's color, properties/events/fields split static vs instance (and enum/literal
  fields), interfaces/enums/value types/delegates/static types have distinct palette entries in
  `ThemePalette` (from the `.dntheme` files). `SyntaxHighlighter` additionally colors constructor
  declarations as type names, `=>`/`{ get; }` properties as `PropertyName`, and interface
  declarations as `InterfaceName` lexically.
* Implicit constructors have no declaration in decompiled C# text and no token-comment line;
  `DecompiledMemberLocator` falls back to a declaration-shaped line, then the type declaration
  line, instead of landing on a `new Type(...)` call site.

### 34. Edit Method targeting and caret navigation (12/21/2026 07:02 AM)
* Whole-type decompiled documents store the Type node in `CodeDocumentViewModel.Node`, so code-view
  Edit Method/Class/Add Members/IL actions, Ctrl+Shift+E and command enablement resolve the
  enclosing member from `ResolveContextTarget` or nearest `TokenLines` entry at the caret/context
  line. Code-view member actions prefer the enclosing token-line member over a referenced symbol
  under the pointer, so clicking a property/field name inside a method body targets that method.
  Never target `ActiveDocument.Node` directly for member actions. Prefer `Explorer.SelectedNode`
  when it is a member; when it is a Type, consult the active document's caret member only if that
  document belongs to the selected type (otherwise a stale tab wins).
* `EditCodeWindow` binds `Editor.Text` to `CodeText` and initializes the source asynchronously;
  `ApplyInitialNavigation` syncs `Editor.Text` directly and moves the caret to
  `TargetLine`/`TargetColumn`. Initialization can complete before `Opened`, so `OnWindowOpened`
  reapplies the caret position. AvaloniaEdit's `ScrollToLine` before the text view has measured
  its lines does not persist; `EditableCodeView` retries at `DispatcherPriority.Background` after
  `EnsureVisualLines()`.
* Edit Method targets the clicked line inside the member, not the member declaration: the code
  view/command computes `MemberLineOffset = sourceLine - memberTokenLine` via
  `GetMemberSourceLineOffset`, `CodeEditRequest`/`EditCodeWindow` forward it through
  `ICSharpEditorService.CreateTypeSource(..., memberLineOffset)`, and `CSharpEditorService` adds
  it to the generated declaration line and clamps the caret column to that line's indentation.
  Edit Class deliberately keeps the type declaration line (offset zero). A second Edit Code
  request for the same member at a different offset counts as a different target.
* A second Edit Code request for the same target reuses the visible window; a different target
  replaces an unmodified window and otherwise surfaces the open one with a status message. Compare
  `Assembly`, tokens, mode, source line offset and normalized AddType options so different
  entities are not treated as the same target. Dialog hosts (IL Instructions, metadata) surface
  the existing dialog and warn only when the requested entity differs.

### 35. Explorer highlight reverts to stale reveal token (12/21/2026 07:31 AM)
* `OpenEntityAsync` calls `ActivateDocument`, whose `SyncExplorerToDocument` selects the
  document's `RevealToken`. Selecting the clicked node before `ActivateDocument` and updating
  `RevealToken` afterwards makes a single click highlight the previously revealed member (the
  lag disappears on a second click once `RevealToken` has caught up). Existing/concurrent/new
  document paths activate first, then `ApplyMemberReveal`, then `Explorer.SelectNodeIfLoaded(node)`
  so the clicked row is the final selection. The regression test must wait for the first open's
  document/reveal state before clicking the next member, otherwise the async decompile hides the
  ordering bug.

### 36. Debugger memory/disassembly fallbacks and engine capability limits (12/22/2026 01:35 PM)
* Vendored netcoredbg 3.2.0-1092 is the latest upstream release (upstream `master` is the same
  commit `9744e1f`; no newer release exists). The vendored binary carries `dap-goto.patch`,
  which advertises `supportsGotoTargetsRequest=true` and implements DAP `gotoTargets` (PDB/source
  resolution matching line breakpoints) and `goto` (real `ICorDebugILFrame::CanSetIP`/`SetIP`
  on the active IL frame, rejecting cross-method targets). Live proof:
  `ExtendedDebuggerLiveTests.NetCoreDbg_SetNextStatementWorksLive_UnwindReportsUnsupported`
  jumps from `int sum = a + b;` to `return sum;` and the program prints `sum=0` (assignment
  skipped), while a cross-method jump fails without moving the IP.
* Edit and Continue is live through real Roslyn deltas and the patched adapter's PR #262-shape
  DAP request (`launch.hotReload=true`, `applyDeltas` with module/metadataDelta/ilDelta/pdbDelta/
  lineUpdates files -> `HotReloadApplyDeltas`/`ICorDebugModule2::ApplyChanges`, plus
  `FunctionRemapOpportunity` calling `ICorDebugILFrame2::RemapFunction(oldILOffset)`).
  `RoslynEnCDeltaBuilder` builds baseline/edited compilations with `Compilation.EmitDifference`
  using the debuggee module's on-disk metadata for the baseline MVID; a delta with a different
  MVID fails CoreCLR `ApplyChanges` with `0x80070057`. Live proof:
  `ExtendedDebuggerLiveTests.NetCoreDbg_EditAndContinueWorksLive` stops in active
  `Program.Add`, edits `return sum;` to `return sum + 100;`, applies the delta, continues, and
  prints `sum=105` / `total=6` with exit code 0; `DebuggerWindow_EditAndContinue_AppliesWorkspaceEditedIlLive`
  proves the UI command with a workspace IL edit (`IlMethodEditor` stub applied via
  `MethodBodyCommands`) prints `sum=0` and exits 0. `NCDB_DOTNET_STARTUP_HOOK` is compiled into
  `netcoredbg` and `ncdbhook.dll` is vendored; the hook path resolves next to the executable.
  EnC scope: single-file method-body edits only; signature/type/member/usings/attribute/new-type
  changes return real Roslyn diagnostics; no original source on disk falls back to decompiling
  the original disk module whole for the baseline source.
* The adapter advertises `supportsReadMemoryRequest=false` and
  `supportsDisassembleRequest=false`; real errors are
  `Failed command 'readMemory' : 0x80004001` and
  `Failed command 'disassemble' : 0x80004001` (E_NOTIMPL). ClrMD/Iced fallbacks supply real
  bytes/disassembly. Unwind to Frame has no DAP request/capability and stays capability-gated
  with its exact honest error text; never simulate with temporary breakpoints or fake state.
* Unwind to Frame engine blocker: `ICorDebugThread` has no `SetActiveFrame` member (trying
  `pThread->SetActiveFrame(pFrame)` fails to compile with `no member named 'SetActiveFrame' in
  'ICorDebugThread'`); `ICorDebugStackWalk::SetContext` only moves the walker and does not alter
  the thread's context. Calling `ICorDebugILFrame::CanSetIP` on a caller/non-leaf frame returns
  `HRESULT 0x80131311` (`CORDBG_E_SET_IP_NOT_ALLOWED_ON_NONLEAF_FRAME`) and leaves the stack/IP
  unchanged. ClrMD (Microsoft.Diagnostics.Runtime 4.2) is read-only diagnostics with no
  thread/stack control API.
* Upstream references: netcoredbg DAP goto issue https://github.com/Samsung/netcoredbg/issues/84,
  EnC issue https://github.com/Samsung/netcoredbg/issues/214 and PR
  https://github.com/Samsung/netcoredbg/pull/262 (the local patch mirrors the PR's `applyDeltas`
  request shape and startup hook handling).
* Thread freeze/thaw uses the debugger-core client names `freezeThread`/`thawThread` with
  `{ "threadId": int }` and advertises `supportsFreezeThread`/`supportsThawThread=true`. The real
  CoreCLR API is `ICorDebugThread::SetDebugState(THREAD_SUSPEND/THREAD_RUN)` plus `GetDebugState`
  verification (`ICorDebugThread` has no `Suspend`/`Resume` method in `cordebug.idl`; it is staged
  only while the process is stopped and persists across continue). Live proof:
  `ExtendedDebuggerLiveTests.NetCoreDbg_FreezeAndThawThreadWorksLive` launches SampleConsole
  `--freeze-test`, stops in `RunFreezeTest`, freezes the `FreezeWorker` thread, asserts
  `after - before == 0` after a 250ms sleep, thaws it, and asserts `freeze-resumed=True` and
  process exit code 0. SampleConsole's normal no-argument path and line 13 `AddBreakpointLine`
  stay unchanged.
* netcoredbg stack frames omit `instructionPointerReference`; `ClrMdMemoryService` resolves the
  real native IP through ClrMD's managed stack walk keyed by netcoredbg's DAP thread id (OS thread
  id). When no native IP exists, the Disassembly pane decompiles the frame method to managed IL
  and labels it `IL (managed)`, never native.
* ClrMD `DataTarget.AttachToProcess(Environment.ProcessId, ...)` throws
  `Attaching to the current process is not supported. Use CreateSnapshotAndAttach instead.` and
  `CreateSnapshotAndAttach` is Windows-only. `ClrMdMemoryService` falls back on Linux to the
  internal `LinuxLiveDataReader` via reflection plus the public `DataTarget(IDataReader, options)`
  constructor, so the offline self-read test exercises real process bytes.
* `ClrMdMemoryService` uses `AttachToProcess(pid, suspend:false)` and preloads
  `libunwind-x86_64.so.8` before loading the DAC, matching `DapClient`'s netcoredbg requirement on
  .NET 11. Memory reads are capped at 16 MiB request size; module ranges come from
  `DataTarget.EnumerateModules()`.
* DebuggerWindow exposes Memory/Disassembly panes toggled from the toolbar and via
  `OpenDebuggerToolWindow(name)` / `FocusDebuggerPane(name)`. Show in Memory stays disabled for
  variables without a parseable DAP `memoryReference`/`memoryAddress`; failures show the real
  adapter/ClrMD error text with `adapter error:` included. The UI Set Next Statement command
  prompts for a target source line and refreshes the stack/scopes after `SetIP` invalidates the
  thread's frames.
### 37. dnlib v2 drops GenericParam.Kind and File rows (12/22/2026 06:44 PM)
* In v2 metadata `GenericParam.Kind` is not serialized; `MetadataEditor.EnsureGenericParamKindConstraints`
  emits an equivalent `GenericParamConstraint` before writes and sets
  `NotNullableValueTypeConstraint` for `System.ValueType`. It runs in
  `MetadataEditor.Serialize`/`SerializeClone`, `ModuleUtils.SerializeModule` and
  `AssemblyEditor.WriteAssembly`; skipping any of these paths loses Kind on save.
* dnlib's writer does not copy File table rows from a loaded module.
  `ModuleUtils.AddManifestFileRows` adds netmodule rows through reflection to protected
  `dnlib.DotNet.Writer.Metadata.AddFile` during `ModuleWriterEvent.MDMemberDefsInitialized`; the
  manifest must also write sibling `.netmodule` files with matching names and hashes, and
  `AssemblyWorkspace.LoadAssembly` autoloads only `FileDef` rows whose `ContainsNoMetadata` flag is
  clear and whose file loads as a netmodule.

### 38. C#/CLR custom attribute structs and enum serialization (12/22/2026 06:44 PM)
* C# rejects struct custom-attribute arguments (`CS0181` constructor parameter, `CS0182` boxed
  argument, `CS0655` named argument), and the CLR rejects handcrafted `0x11`/`0x51 0x11` blobs with
  `CustomAttributeFormatException`; dnlib's CA parser supports only enum `0x55` for value types.
  Non-enum struct support relies on byte-level encoding in `CustomAttributeBlob` and raw
  preservation, not a csc-generated blob.
* Real csc enum blobs store enum type names unqualified (`Namespace.Enum`, nested `Outer+Nested`)
  after tag `0x55`; `System.Type` values are assembly-qualified except for types defined in the
  current module, and named/object field/property types use tag `0x51` while plain `object`
  signature serialization uses `0x1C`. `GetReflectionTypeName` and `WriteFieldOrPropType` in
  `CustomAttributeBlob` encode these rules; mismatches show up as non-byte-identical blobs versus
  csc.

### 39. Multi-module node/token routing (12/22/2026 06:44 PM)
* Each module has its own metadata token space, so `FindNodeByToken`, `DecompilerService.Decompile`
  and `MetadataEditor` take an optional owning `ModuleDef`; `MetadataEditorViewModel.TargetModule`
  carries the explorer node module through dialogs. `LoadedAssembly.ReplaceEditedModule` reloads
  every module object, and `ActiveModule` resolves a stale `TargetModule` by module name.

### 40. Completion MRU resets across closed editor sessions (12/22/2026 05:40 PM)
* `EditableCodeView` shares completion MRU across concurrently attached editors and clears the
  list when the first editor attaches after the attached-view count reached zero. A permanent
  process-wide MRU leaks accepted names between headless tests, and existing tests expect index 0
  on the first open of a fresh editor. Headless tests that check sharing keep both editors open
  at once; `RefreshSemanticTokens` runs semantic classification on a worker with a generation
  check so Roslyn setup does not starve explorer/search UI tests under parallel shards.
* Visual Basic decompilation uses native `VisualBasicAstPrinter` with no
  `ICSharpCode.CodeConverter` dependency; there is no cold Roslyn/MEF conversion setup.

### 41. Roslyn completion simple items use the typed prefix span (12/22/2026 05:40 PM)
* Roslyn `CompletionItem.Span` can point outside the typed prefix (including an empty-prefix
  position in the middle of the file). Simple Roslyn completion items map to
  `CompletionPrefix.Start/Length` and `DisplayText`; only complex edits read
  `CompletionService.GetChangeAsync`. Add-using complex edits are skipped so the manual provider
  keeps the empty-prefix `ReplaceStart == caret` invariant.

### 42. Native VB AST printer boundaries (12/22/2026 06:55 PM; updated 12/30/2026 03:57 PM)
* `DecompilerService` decompiles a VB token/module to the C# syntax tree once and prints VB directly
  through `VisualBasicAstPrinter`; `VisualBasicDecompiler` only parses token comment lines and
  there is no CodeConverter or whole-document text-conversion fallback. Do not reintroduce one.
* ICSharpCode.Decompiler 11.x AST declaration symbols expose metadata tokens through
  `IEntity.MetadataToken`; `VisualBasicAstPrinter` maps those to dnlib `IMemberDef` for
  `' Token:` comments. VB attributes must immediately precede the declaration, so emit token
  comments before attribute blocks. VB generic constraints are inline in `(Of T As {Class, New})`,
  not a `Where` clause, and a typed `Catch` with no variable needs a synthesized variable name.

### 43. Avalonia InputGesture and XAML shell quirks (12/22/2026 12:00 PM)
* `MenuItem.InputGesture` / `KeyGesture.Parse` accepts a single gesture only; chord strings such as
  `Ctrl+K, Ctrl+L` or `Shift+Esc` throw `ArgumentException` while loading `MainWindow.axaml`. Put
  chord descriptions in `ToolTip.Tip` and handle them in `OnPreviewKeyDown`; use `Escape` (not `Esc`)
  for the key name.
* `SettingsService` / `MainWindowViewModel` are shared by several feature batches; keep additions
  grouped by feature and never copy interleaved WIP from the shared tree when rebuilding a branch.

### 44. Localization catalog embedding and ContextMenu headers (12/22/2026 05:35 PM)
* When merging branches into AXAML, re-run `LocalizationFollowupTests.OwnedAxaml_HasNoHardcodedLocalizableAttributes`:
  merge-resolved literals reappear in owned views. Add a `Recreated_NNNN` entry to
  `Resources/Locales/dnSpy.Resources.en.xml`, use `{DynamicResource Loc_<key>}` for normal
  controls and `Tag="<key>"` (or `Tag="<headerKey>|<tooltipKey>"`) for popup ContextMenu
  items localised by `LocalizeContextMenuItems`; command data that used `Tag` (hex paste
  specials) moves to `CommandParameter`.

* The XML files in `src/DnSpy.App/Resources/Locales/` need `WithCulture="false"` on the
  `EmbeddedResource` item alongside `LogicalName="Locales/%(Filename)%(Extension)"`. Without it,
  MSBuild applies satellite-resource naming to files such as `dnSpy.Resources.de.xml`, and
  `CultureService.EnsureLoaded()` sees no catalog (`CultureService.KeyCount == 0`). Check
  `Assembly.GetManifestResourceNames()` for `Locales/dnSpy.Resources.*.xml`.
* `{DynamicResource Loc_*}` on `MenuItem.Header` inside a `ContextMenu` stays unresolved (`null`)
  until the popup attaches to a resource host, which breaks headless header assertions and leaves
  menu items blank. Store keys on `MenuItem.Tag` (`Key` or `Key|TipKey`) and populate
  `Header`/tooltip from `CultureService.GetString` in a loaded/culture-change helper. In
  `CodeDocumentView`, `Tag` carries localization keys and the stub-kind value lives in
  `CommandParameter`.

### 45. ClrMD default DAC locator hangs on traced debuggee (12/23/2026 04:10 AM)
* `ClrInfo.CreateRuntime()` with ClrMD's default DAC locator can block indefinitely on Linux when
  the target process is already traced by netcoredbg (observed in the live Go To Disassembly
  test: `ResolveInstructionPointerAsync` never returned and the App test suite stalled with a
  live netcoredbg child). Always pass the runtime directory's explicit
  `libmscordaccore.so` (`FindMatchingDacPath(info)` -> `info.CreateRuntime(dacPath,
  ignoreMismatch: true)`); that returns immediately. `ClrMdMemoryService` does this.
* `scripts/run-app-tests.sh` streams `[shard N]` prefixed output live, balances classes by the
  measured per-test cost table in the script, launches each shard in its own process group with
  `-longRunning`, and kills a shard after `DNSPY_APP_TEST_SHARD_TIMEOUT` seconds (default 900) so
  a hung live-debugger test cannot stall the whole run silently.

### 46. Tear tooltip models and headless DispatcherTimer quirk (12/23/2026 05:05 AM)
* `tests/tear/*.tear.ts` model the real `CodeView` symbol/glyph tooltip lifecycle through
  `tests/DnSpy.App.TearHost` (a line-oriented headless Avalonia console) wrapped by a local
  Tear host (`tests/tear/harness.ts`); run `./scripts/run-tear-models.sh` (or
  `cd tests/tear && ./node_modules/.bin/tear test --runs 80`). The models assert:
  moving within the same word/URL keeps the symbol tooltip open with the same header, moving
  to another symbol closes it immediately and delays the next tooltip until the hover timer
  fires, clicks/leave close it; glyph hover is delayed, same-glyph hover keeps the popup,
  leaving the glyph view keeps the popup open until the hide timer tick (so the pointer can
  reach the action buttons), returning to the same glyph stops the hide timer, and moving
  over a glyph-less line closes it.
* A headless standalone Avalonia process (and the Tear host) does not tick `DispatcherTimer`
  via `Dispatcher.UIThread.RunJobs()` + `ForceRenderTimerTick`; the harness advances the
  tooltip state machine by invoking `CodeView.OnHoverTimerTick` / `OnGlyphHoverTimerTick`
  (only when that timer `IsEnabled`) and simulates the hide-timer tick, so model runs are
  deterministic and fast. Keep the real pointer events (`window.MouseMove`) for hover
  transitions; do not replace them with direct state mutation.

### 47. Windows cross-publishing and platform tool/content selection (12/23/2026 07:00 AM)
* `dotnet publish -r win-x64` does not flow `RuntimeIdentifier` to project references by
  default (libraries are `IsRidAgnostic=true`), so project-reference content conditions see
  an empty RID and select the Linux `ilasm`/`netcoredbg` while NuGet native assets select the
  Windows ones. `DnSpy.Extension.AsmEditor`, `DnSpy.Extension.Debugger` and
  `DnSpy.Extension.Mcp` set `<IsRidAgnostic>false</IsRidAgnostic>` so the target RID flows
  through the project-reference graph; otherwise both Linux and Windows tools land in the
  publish directory.
* The tools/content copy conditions match `RuntimeIdentifier` starting with `win` (falling
  back to `OS == Windows_NT` only when no RID is set); the AsmEditor package reference and
  `None` copy item pick `runtime.linux-x64`/`runtime.win-x64` (and arm64) plus
  `ilasm`/`ilasm.exe` and `runtimes/<rid>/native/...` accordingly. `build.sh` passes
  `-r "$RUNTIME" --self-contained true|false` to both publishes and copies the matching
  `tools/netcoredbg*` and `ilasm*` files.
* Cross-platform app behavior: `SingleInstanceService` uses `NamedPipeServerStream` /
  `NamedPipeClientStream` (with a `WaitNamedPipeW` existence probe so first launch is fast)
  on Windows and Unix-domain sockets on Unix; `MainWindow` folder opening uses `xdg-open` only
  on Linux and `UseShellExecute` elsewhere; CLI profile uses
  `%APPDATA%\dnSpyNext\cli-profile` on Windows instead of `~/.config`.
* Wine verification on Linux hosts with Wine installed: publish `-r win-x64 --self-contained true`
  and run `WINEPREFIX=<tmp> WINEDEBUG=-all xvfb-run -a -s "-screen 0 1600x1000x24" wine dnSpy.exe
  --automation Z:/tmp/.../script.txt --profile Z:/tmp/.../profile`. Windows .NET accepts `Z:/...`
  paths and the app's C# edit, IL assemble/save, single-instance named pipe and netcoredbg launch
  of a self-contained win-x64 debuggee work under Wine. `scripts/smoke.sh` assumes Linux tools,
  absolute `/tmp` paths and an Xvfb `dotnet` apphost; do not assume its script paths work
  unchanged under Wine.

### 48. Scripting console redirection and cancellation test (12/23/2026 07:45 AM)
* `ScriptingSession.ExecuteCoreAsync` restores `Console.Out`/`Console.Error` unconditionally in its
  finally blocks; guarding restoration with `ReferenceEquals(Console.Out, writer)` can skip it on
  .NET 11, leaving `Console.Out` pointed at a stale collector. Automation logs then keep working
  while stdout stops after the first `script` command, so `scripts/smoke.sh` cannot find
  `RESULT: OK` in the piped UI output.
* `McpCliReplParityTests.Scripting_CancelAndReset_PreservePriorState` runs a synchronous loop;
  the script must call `Token.ThrowIfCancellationRequested()` inside the loop. Otherwise fast
  warmed runs enter the synchronous loop on the caller thread before `CancelAsync` is reached
  and hang the Extensions suite.

### 49. Solution build rules exclude tests and samples (12/29/2026 08:49 AM)
* `dnSpy.slnx` sets `<Build Solution="*|*" Project="false" />` on the test projects,
  `DnSpy.App.TearHost` and both sample projects. `dotnet build dnSpy.slnx` and solution restore
  skip them, and solution graph builds do not pull them in through project references.
* Scripts/tests that need samples must build them explicitly: building a test project directly pulls
  samples via ProjectReference; `build.sh` builds sample fixtures first then test projects with
  `--no-dependencies` so parallel test builds do not race on shared sample outputs. A clean
  solution build does not verify test/sample warnings.

### 50. Concurrent scripting sessions steal console output (12/29/2026 01:29 PM)
* `Console.Out`/`Console.Error` are process-global. Calling `Console.SetOut` per
  `ScriptingSession.ExecuteCoreAsync` run makes concurrent sessions (for example
  `ScriptingExtensionTests` and `McpCliReplParityTests` running in parallel collections)
  overwrite each other's writers, losing `Console.WriteLine` output and mixing it across results.
  `ScriptingSession` installs one shared dispatcher writer while any session executes and routes
  writes through an `AsyncLocal` capture, falling back to the original writers outside script
  execution; keep it that way rather than adding per-run `Console.SetOut` calls.
* `ConcurrentSessions_CaptureOwnConsoleOutput` guards this by running two sessions synchronized
  through ready files and asserting each result contains only its own marker.

### 51. Deferred startup restore clobbers a newly opened workspace (12/29/2026 05:26 PM)
* `MainWindowViewModel` posts `RestoreSessionOnStartupAsync` at `DispatcherPriority.Background`
  from its constructor when `RestoreLastAssemblyOnStartup` is enabled. Tests that construct the VM
  with default settings, open a sample, and then pump the dispatcher let the deferred restore run
  after the user work, which can re-select the assembly root and reset explorer selection (this
  made `NavigationAndEditCommandsTests.EditMethodCommand_DoesNotUseCaretMemberFromDifferentType`
  fail intermittently on CI). `RestoreSessionOnStartupAsync` returns when
  `Workspace.Assemblies` or `AllDocuments` already has work, and
  `DeferredStartupRestore_DoesNotResetSelectionAfterAssemblyOpened` invokes the private restore
  path directly to pin the guard. Pass `suppressStartupRestore: true` to test VMs when startup
  restore is not under test.

### 52. Roslyn unimported-type complex edits report stale spans (12/29/2026 06:39 PM)
* Roslyn's import completion can return unimported types (for example
  `System.Buffers.Text.Utf8Formatter`) whose `CompletionService.GetChangeAsync` text change points
  at a stale mid-file span (observed as `ReplaceStart=62` instead of the caret at 282) once the
  import-completion cache is warm. `MapRoslynCompletionItemAsync` keeps Roslyn's replacement text but
  maps any complex edit span that does not match the typed prefix back to `prefix.Start/Length`
  (with `CaretOffset = 0`); add-using edits are still skipped as in trap 41. This keeps the
  empty-prefix `ReplaceStart == caret` invariant used by `CSharpCompletionTests`.

### 53. Debugger tests must wait for program output events (12/29/2026 07:04 PM)
* netcoredbg can deliver the `exited`/`terminated` event and raise `DapDebuggerService.Terminated`
  before the debuggee's stdout/stderr `output` events reach `OutputReceived`/`OutputEntryReceived`.
  Tests must wait until the expected tracepoint or program output substrings are present before
  asserting; checking immediately after the terminated wait is a race under loaded CI runners.
  `DapDebuggerParityTests`, `DapDebuggerTests` and `ExtendedDebuggerLiveTests` use
  `WaitUntilAsync`/`WaitForOutputAsync` helpers for this.

### 54. Resource saves are node-scoped, not container-scoped (12/30/2026 02:21 PM)
* Baseline dnSpy never maps a selected `.resources` element save to its parent resource: element
  `GetSerializedData`/deserialized data is the element payload (serialized image extracts image
  bytes, ImageListStreamer extracts wrapper `Data`, BAML decompiles to XAML), sorted through
  `ResourceOperations`; only raw container saves write the full `.resources` bytes and only
  deserialized container saves enumerate child elements. Keep that split in both Core and the
  explorer commands to avoid silently saving the wrong scope.
* `CodeDocumentViewModel.IsModified` follows `HexDocument.DirtyChanged`; without that hook a hex
  edit is dirty in `HexDocument` but `SaveAll`/DocumentSaver never see it.

### 55. TearHost synchronous VM setup must pump the dispatcher (12/30/2026 02:21 PM)
* Calling `MainWindowViewModel.OpenAssemblyAsync(...).GetAwaiter().GetResult()` inside a TearHost
  request deadlocks because the async continuation posts to the Avalonia dispatcher captured on the
  host thread. Use a `Wait(Task)` helper that loops `Dispatcher.UIThread.RunJobs()` + short sleep
  before `GetAwaiter().GetResult()`; direct `Task.Wait`/blocking getters hang the host request.

### 56. Classic dnSpy XML schema and .x.dll extension contracts (12/30/2026 04:29 PM)
* The real `dnSpy.xml` schema is `<settings><section _="GUID" Attr="value"><section _="Name">`,
  not `<section guid="..."><attribute ...>`; values escape control characters as `©XXXX`, old
  `File` entries store document types as GUIDs (`file`, `gac`, `refasm`; omitted means file),
  and old settings pages call `RecreateSection`, which replaces every attribute in that GUID section.
* Classic `.x.dll` extensions reference `dnSpy.Contracts.*` plus `System.ComponentModel.Composition`
  and are loaded by `LegacyExtensionHost` in an isolated `AssemblyLoadContext` sharing the
  `src/LegacyCompat` contract shims from the default context. `ExtensionRegistry` checks metadata
  assembly references and skips `*.x.dll` files that reference `dnSpy.Contracts*`; otherwise the
  native loader logs partial type-load failures for files the compatibility host handles. Old
  extensions also keep `.dntheme` files in `<app>/Themes` and `%APPDATA%/dnSpy/Themes`;
  embedded classic `.xaml`/`.g.resources` `.baml` visuals load through `WpfXamlCompatLoader` into
  the programmatic WPF shim and are adapted by `LegacyUiObjectAdapter` (code-built WPF visuals and
  `MergedResourceDictionaries` resource dictionaries remain supported only within that shim).
* Windows JIT `--jdinfo` is a bare hexadecimal address (the baseline prepends `0x`), while
  classic GAC directory versions/public-key tokens come from the directory name
  (`Name/Version_Culture_PublicKeyToken`) rather than the file's assembly metadata; use
  `GacCatalog` for GAC/FileLists lookups and inject a registry store (`WindowsShellIntegrationService`)
  for cross-platform tests.

### 57. Detaching DocumentArea re-instantiates CodeDocumentView (12/30/2026 05:46 PM)
* Calling `MainAreaGrid.Children.Clear()` (or otherwise detaching `DocumentArea` from the visual
  tree) before re-adding it makes the ContentControl inside the tab-group DataTemplate recreate its
  `CodeDocumentView`; test/automation variables that captured the old view become stale and
  `TopLevel.GetTopLevel(view)` returns null (so `CodeDocumentView.Main` is null and status looks
  unchanged). Tool-window layout changes must remove only non-document children from
  `MainAreaGrid` and keep `DocumentArea` attached in place.
* `MoveToolWindowContentToPool` must skip controls already parked in the pool; reparenting an
  already-pooled control on every layout refresh also detaches live views unnecessarily.

### 58. Avalonia KeyGesture cannot represent multi-key chords (12/30/2026 05:46 PM)
* Avalonia `KeyGesture` is sealed and parses only one key plus modifiers, so baseline chords such as
  `Ctrl+E, Ctrl+W` cannot be assigned directly. The app represents them with `ChordMenuHeader`, a
  `StackPanel` whose `ToString()` returns the plain chord label so existing header lookups and
  visual rendering both work; do not replace it with `KeyGesture.Parse`.

### 59. dnlib flag types are static classes, not enums (12/30/2026 06:00 PM)
* dnlib attribute definitions such as `dnlib.DotNet.TypeAttributes`, `MethodAttributes` and
  `MethodImplAttributes` are static classes containing public `const` fields, not enums.
  Calling `Enum.GetNames()`/`Enum.Parse()` on them throws and aborts hex metadata field catalog
  construction (the surrounding metadata-map catch can silently drop all fields). Enumerate
  public static literal fields with `GetRawConstantValue()` (which also works for real enums)
  and filter to single-bit flags; System.Reflection enum names collide with dnlib names, so use
  aliases/qualified type names inside the catalog.

### 60. Avalonia InputGesture cannot parse chord syntax (12/30/2026 06:00 PM)
* Avalonia 12's `KeyGesture` parser expects a single gesture; chord strings such as
  `InputGesture="Ctrl+E, Ctrl+F"` or `"Ctrl+K, Ctrl+8"` throw `ArgumentException` inside
  XAML population and prevent `CodeDocumentView` from constructing. Keep the visual menu labels
  in resource text/ToolTips and implement multi-key chords in the view's key handler instead of
  putting comma-separated gestures in AXAML.

### 61. TearHost copies every RID Skia runtime (12/30/2026 06:00 PM)
* `tests/DnSpy.App.TearHost` has no RID filter, so `dotnet build` copies all SkiaSharp native
  assets (win-x86/x64/arm64, macOS, Linux musl/arm/bionic, ~300 MB) into its `bin`. On a
  machine where `/tmp` is a shared tmpfs this can fill the filesystem and fail the build with
  `MSB3021 No space left on device`. If that happens, delete unused runtime folders only inside
  your own worktree's `tests/DnSpy.App.TearHost/bin/Debug/net11.0/runtimes` (keep
  `linux-x64`), or clean your own `bin`/`obj`; do not remove sibling worktrees.

### 62. Visual Basic syntax gaps in C# AST printing (01/01/2027 01:24 AM)
* VB has no async iterator syntax, so `Async Iterator Function` parses but fails compilation
  (BC36936); project export and VB edit-source decompilation (`VisualBasicEditorService`) disable
  `AsyncEnumerator` and emit the state machine so VB compiles, while the live decompiler printer
  lowers async foreach to `GetAsyncEnumerator` / `MoveNextAsync` and lowers async using to
  `DisposeAsync` (Await is forbidden inside VB Finally: BC36943, so async-foreach dispose uses
  `.AsTask().GetAwaiter().GetResult()`).
* C# object initializers with a collection member (`New T(...) { Prop = x, Items = { ... } }`) are
  lowered by `VisualBasicAstPrinter` to a temporary plus statements. Simple named properties stay
  in the VB `With { .Prop = x }` initializer so init-only properties are legal (BC37311 otherwise);
  only collection `Add` calls become statements.
* VB cannot represent compiler-generated names containing angle brackets even as bracketed
  identifiers; `EscapeIdentifier` sanitizes invalid characters consistently so declarations and
  references still match. Real explicit-interface implementations need distinct method names plus
  `Implements Interface.Member`; implicit interface clauses belong only on public members.
* VB requires `Is`/`IsNot` for reference comparisons under Option Strict On, `RaiseEvent` for event
  invocation, `Catch ex As Exception` (object catch types become Exception), and nested C#
  assignment expressions (`num = (state = -1)`) must be lowered to statements. VB `Group By`
  queries do not yield an `IGrouping` with a `.Key` member, so C# group/continuation queries are
  printed as `System.Linq.Enumerable.GroupBy(...).OrderByDescending(...)`; extension methods need
  `Imports System.Runtime.CompilerServices` for `<Extension>` to compile.
* VB project export uses native per-type decompilation (plus VB syntax splitting for designer
  files). Single-type decompilation emits the type's `Namespace ... End Namespace` wrapper,
  because the project's `RootNamespace` cannot be relied on for all namespaces: VB prepends it to
  namespaces that do not already start with it (for example a decompiled
  `Namespace System.Windows.Forms` would become `SampleNs.System.Windows.Forms`). VB projects also
  set `RootNamespace` empty, `GenerateTargetFrameworkAttribute=false` (because `AssemblyInfo.vb`
  already carries the attribute), and must be verified with a real `dotnet build` of the exported
  `.vbproj`.

### 63. CLI legacy options and startup cost (12/30/2026 06:06 PM)
* `dnspy-cli` accepts the legacy dnSpy.Console generated decompiler flags alongside
  `--option key=value`; bool flags generate `--no-*`/`--dont-*` variants, IL-only flags such as
  `--bytes`/`--pdb-info` expand to two `DecompilerPreferences` properties, and
  `--option member-order=mpeft` maps `t/f/e/p/m` to nested/field/event/property/method order.
* `Program.Run` initializes `CliExtensions.GetHost()` lazily: doing it for every command loads all
  extension assemblies on decompile/export startup (several seconds cold) and made the CLI Tear
  model miss Tear's 10 s host-call timeout. Commands that need extensions (`analyze`, `export` BAML,
  `mcp`) request them on demand.
### 64. Background image top-left hidden behind CodeView gutter (12/30/2026 06:20 PM)
* `CodeView` paints its gutter/left margin over the left edge of the code surface and `HexView`
  paints rows over the surface. A tiny top-left background image (for example 16x16) can be completely
  covered, making a rendered-frame test look identical to the no-background baseline even though
  `BackgroundImageService.Draw` works. Render tests should use a Fill profile or a visible placement
  or sample pixels beyond the gutter; reset `BackgroundImageService` before capturing a baseline so a
  previous profile does not leak into it.
* `BackgroundImageService.TryLoadPreviewImage` and `Draw` share the same loader; use a real PNG
  (not a transparent window capture) when checking rendered background pixels.

### 65. AvaloniaEdit/XAML bindings need StyledProperty; Controls.axaml overrides window fonts (12/30/2026 06:20 PM)
* Avalonia XAML compiled bindings reject plain CLR properties (`AVLN3000`); add
  `AvaloniaProperty.Register`/`StyledProperty` on controls such as `ReplEditorView` and handle changes
  in `OnPropertyChanged` rather than binding auto-properties.
* `Styles/Controls.axaml` is included after the app styles and sets `Window` `FontFamily`/`FontSize`.
  If those setters use literal values, `ThemeManager.ApplyUiFont` resources never reach windows; keep
  the `Window` style on `{DynamicResource UiFontFamily}`/`{DynamicResource UiFontSize}`.
* AvaloniaEdit has no public `TextView.LineHeightFactor` to map the baseline minimum-line-spacing
  option; apply visible padding/row metrics instead of trying to set that internal property.


### 66. Signature conventions, function pointers and generic call pops (12/30/2026 07:43 PM)
* dnlib `CallingConvention` low values are a nibble enum, not independent flags;
  `StdCall | VarArg` evaluates to `LocalSig`. A vararg sentinel is carried by
  `ParamsAfterSentinel`; only set `VarArg` when no other convention bits are set instead of OR-ing
  it on top of `StdCall`/etc.
* `TypeNameParserContext.SplitAssemblyQualifier` must track `( )` nesting as well as `< >` and
  `[ ]`; otherwise explicit `fnptr[...](void, int, ...)` is truncated at the first parameter comma.
  Array shapes with sizes but no explicit lower bounds leave `ArraySig.LowerBounds` empty.
* `IlMethodEditor.EditTypeSpec` on a plain `TypeDef`/`TypeRef` signature must reuse the existing
  clone row by full name/resolution scope. A freshly parsed corlib `TypeRefUser` added with
  `UpdateRowId` gets an unreferenced token that dnlib drops on write, so validation fails unless the
  row is parked or preferably resolved to the existing row.
* `RemoveInstructionsAndAddPops` must resolve `TypeSpec` generic arguments and `MethodSpec` generic
  method arguments before reading a call's return type. Otherwise a call to a generic method such
  as `Interlocked.CompareExchange<T>` pushes a `!!0` default local into a non-generic method,
  creating validation errors and an unresolvable `TypeSpec` token.
* Signature/token editors swap `assembly.Module` to a newly loaded clone. An `IlMethodBodyModel`
  loaded before the swap still points its `SourceModule` at the disposed old module, so
  `IlMethodEditor.Validate` cannot resolve tokens created in the new module until
  `IlInstructionsViewModel.RecomputeValidation` reattaches `_body.SourceModule = _assembly.Module`.
* Debugger/App tests that resolve the repository root or source paths from `AppContext.BaseDirectory`
  must run with the test output physically under the worktree: redirecting `bin` via symlink to a
  shared build directory makes `FindRepoRoot`/PDB source-path lookups miss `samples/*/Program.cs`.
  Also keep redirected `TMPDIR` paths short: Unix-domain socket paths are limited to 108 characters,
  so `SingleInstanceServiceTests` fails if `TMPDIR` points to a long `/home/...` directory.

### 67. Metadata editor view-model derived state order (12/30/2026 07:43 PM)
* `MetadataEditorViewModel` runs `Restore`/method-choice population in its constructor before
  `MainWindow` assigns `Workspace`; the `Workspace` setter must rebuild `DeclarationChoices` and
  remap existing override rows, or external workspace override targets never appear in the
  dialog's declaration list.
* `ErrorMessage` prefers an operation error from a failed `Apply` over the live validation error;
  `Revalidate` must clear that operation error whenever fields change, otherwise fixing an invalid
  value leaves the stale `Apply` error and `CanSave=false`.
* Moving/adding/removing metadata parameter rows must renumber `ParameterRowViewModel.Sequence` in
  row order. Edit-method rows load explicit sequences, while new rows have no sequence; after a
  move the core assigns the new row `i+1`, colliding with the loaded row's old sequence and
  throwing `Duplicate parameter sequence 1`.
* `tests/DnSpy.App.Tests`/Tear hosts write build artifacts under `/tmp`; when `/tmp` is a small
  tmpfs shared with other worktrees, redirect `TMPDIR` (and bun caches) to a directory on the
  large disk before building/testing.

### 68. CorDebug Windows compile check and debugger Tear determinism (12/30/2026 09:54 PM)
* The Windows-only `CorDebugDebuggerService` uses ClrDebug, whose package reference is conditioned
  on `DnSpyTargetsWindows`. Compile-check it from Linux with
  `dotnet build src/Extensions/DnSpy.Extension.Debugger/DnSpy.Extension.Debugger.csproj -p:DnSpyTargetsWindows=true`;
  passing only `-p:DefineConstants=WINDOWS` does not restore ClrDebug. ICorDebug callbacks run on
  the CLR debugger thread; schedule engine work onto the dedicated MTA dispatcher and resume
  through the dedicated continue pump rather than from the dispatcher (see trap 55).
* `DebuggerWindowViewModel` assigns a fresh GUID as a fallback process-row id, so Tear snapshots
  must expose deterministic indices/ids (`p0`, `p1`, ...) rather than those GUIDs; random ids
  diverge in `--twice` replays.
* `DapDebuggerService` tests resolve the sample source through `AppContext.BaseDirectory`; when
  test `bin` symlinks live outside the repo, copy the sample DLL/PDB built from that tree (for
  example `/home/.../.build-debugger/samples/...`) so PDB source paths match the source file the
  test sets breakpoints in, otherwise live launch tests time out waiting for a breakpoint stop.


### 69. Debugger engine callback pumps and symbol-load timing (12/30/2026 09:54 PM)
* `Mono.Debugger.Soft.VirtualMachine.GetNextEventSet()` only waits on the local queue; holding
  the service `_vmLock` around it deadlocks every inspection call while stopped. Mono also
  indexes a newly loaded assembly's source symbols only after the `AssemblyLoad` event set is
  resumed, so bind its pending breakpoints after `vm.Resume()` (and flush deferred assembly binds
  on the next Continue). Setting a variable requires a VM-bound `PrimitiveValue` created from the
  frame's `VirtualMachine`; synthetic evaluator literals with a null VM throw `VMMismatchException`,
  and arguments must use `StackFrame.SetValue(ParameterInfoMirror, ...)` rather than the locals scope.
* ICorDebug `Continue` blocks while the debuggee runs; never call it on the engine dispatcher
  thread that processes callbacks. Use a dedicated pump thread signaled by the dispatcher. Every
  managed callback stops the process until `Continue` is called: unhandled callback kinds
  (`CreateAppDomain`, class/assembly events, GC notifications, etc.) must auto-continue through
  `CorDebugManagedCallback.OnAnyEvent`, otherwise the process silently stalls at the first one.
* When constructing `ClrDebug.CorDebug` from a raw `ICorDebug` interface, call `Initialize()`
  before `SetManagedHandler`, and resolve the desktop CLR explicitly (`v4.0.30319`) instead of
  `RuntimeEnvironment.GetSystemVersion()`, which returns a CoreCLR version string on .NET 11.
  Suspend active breakpoints around `ICorDebugEval` FuncEval calls so a breakpoint inside the
  evaluated method does not block `EvalComplete`. Wine 11 with a `winetricks dotnet48` prefix runs
  the published `win-x64` probe against a real .NET Framework 4.8 CLR and exposes these paths.

### 70. Tool-window group order needs explicit persistence and item renumbering (12/30/2026 10:17 PM)
* `SavedToolWindowState.GroupIndex` alone stores per-side group membership, while restore builds
  groups from `ToolWindowItem.Order`; moving groups changes group `Order` but not item `Order`, so
  saving and restarting reorders groups by stale item positions. Persist `GroupOrder` and renumber
  item `Order` after group create/move/show/hide (and after restore) so saved item order matches
  the visible group order.
* `RebuildToolWindowGroupsFromItems` clears `ToolWindowGroups`; reset `ActiveToolWindowGroup` to
  null first or a restore with no visible group on the previously active side leaves a stale
  group reference, and a later `ShowToolWindow` attaches items to a group absent from the
  collection.

### 71. Multi-key chord prefixes need expiry, focus/document clearing and modifier checks (12/30/2026 10:17 PM)
* Track a timestamp for every two-key chord prefix (Ctrl+K/Ctrl+R/Ctrl+E) and ignore/clear it when
  the second key arrives after the two-second window; otherwise an arbitrarily later plain key
  (w/8/U/F/N/S) completes the chord and is swallowed.
* Clear chord state on focus loss and document switches, and require the second key to have no
  Alt/Shift modifiers (for example Ctrl+E then Ctrl+Alt+S must run Save Selection, not chord
  Select Structure). Expose an injectable `UtcNowProvider` so tests advance time deterministically.
* Editable-code Ctrl+R/Ctrl+E prefixes stay unhandled so bare window Reload/Export shortcuts still
  work when no chord completes; completed chords consume the second key only.

### 72. Every document close path needs the async DocumentSaver prompt (12/30/2026 10:17 PM)
* Menu commands and context-menu handlers that call sync VM loops (`CloseDocument`,
  `CloseAllTabsEverywhereButThis`, `CloseAllTabGroupsButThis`, `WindowsDialog.TryCloseSelected`)
  bypass Save/Don't Save/Cancel prompts. Route all of them through async `DocumentSaver` /
  `Close*Async` methods and make the commands `AsyncRelayCommand`; a single prompt for all target
  documents keeps Cancel atomic.
* Resource settings dialog Reset buttons must recreate the opening snapshot stored in the view
  model, not construct a fresh VM from already-mutated current row/options state.

### 73. Classic WPF shim and programmatic UI adapter (12/30/2026 11:55 PM)
* `src/LegacyCompat/PresentationFramework` is a lightweight programmatic control/model shim named
  `PresentationFramework`; `LegacyAssemblyLoadContext` maps `PresentationFramework`, `PresentationCore`
  and `WindowsBase` to it. It supports code-built controls (TextBox/Button/CheckBox/ComboBox/ListBox/
  StackPanel/Grid/etc.) through `LegacyUiObjectAdapter`, and `WpfXamlCompatLoader` implements a
  real `Application.LoadComponent` path for embedded `.xaml` and BAML (`.g.resources`) controls,
  `{Binding}` paths, event handlers, named fields/`FindName`, window dialogs and MessageBox. This
  covers common classic extension UI constructs; unsupported XAML elements/properties emit visible
  warnings instead of claiming full WPF parity.
* In the shim, `UIElementCollection.Add/Insert(object?)` must call `base.Add`/`base.Insert`; calling
  `Add(ui)` recursively resolves to the same overload and stack-overflows when a classic extension
  builds a panel in code.
* Fixtures compiled at test time against the classic contracts must reference
  `PresentationFramework.dll` explicitly (the contract `IMessageBoxService`/`ToolWindowContent`
  signatures expose shim `Window`/`IInputElement` types); add
  `typeof(System.Windows.Controls.StackPanel).Assembly.Location` to Roslyn fixture references in both
  App tests and App TearHost.

### 74. LineSeparators are member-boundary rules, not per-line borders (12/31/2026 06:06 PM)
* Baseline dnSpy's `LineSeparators` option draws horizontal rules only at decompiler member/
section boundaries (after the using/Imports block, between non-grouped declarations, with
consecutive fields grouped) using token-comment/indentation metadata; it is not a border under
every text line. Drawing a rule after every visual row makes the whole code view look spaced
out/highlighted. `CodeLineSeparators` computes the boundary line set from `// Token:`/`' Token:`
comments and the leading using block, and `CodeView`/`EditableCodeView`/`ReplEditorView`
render separators only at those rows (code area, not over the gutter); current-line highlight
stays restricted to the clicked/caret line.

### 75. Avalonia IPlatformSettings cannot be faked, use theme override hook (12/31/2026 11:41 PM)
* `IPlatformSettings` is marked not-implementable by user code, so headless tests cannot replace
  `Application.Current.PlatformSettings` with a fake high-contrast source. `ThemeManager` exposes
  `SetSystemHighContrast(bool?)` (null resumes reading PlatformSettings) and subscribes to
  `ColorValuesChanged`; tests simulate runtime OS changes through the setter, and
  `ApplyConfiguredTheme(savedTheme, showAllThemes)` centralizes OS-high-contrast precedence.
* Classic `.dntheme` themes store many semantically-foreground UI colors (tab text, checkbox text,
  toolbar submenu backgrounds) in the `bg` attribute of old BrushColorInfo keys, and syntax colors
  inherit `text` -> `defaulttext` when omitted. `LegacyThemeColorTable` resolves the old
  ColorInfos defaults, `SystemColors.*` (Avalonia's `Color.TryParse` rejects them) and named/hex
  colors; `ThemeManager.CurrentThemeId` must not be persisted while OS high contrast is forced —
  use `ConfiguredThemeId` so the saved explicit preference survives.

### 76. Shared assets race for Windows-targeted compile checks (01/01/2027 12:00 AM)
* Building `DnSpy.Extension.Debugger` with `-p:DnSpyTargetsWindows=true` restores the
  Windows-only ClrDebug package into the shared `obj/project.assets.json`; a concurrent normal
  Linux build overwrites that asset file, so the next `--no-restore` Windows build reports every
  ClrDebug type as missing. Run the Windows restore+build in one invocation without
  `--no-restore`, or use an isolated intermediate path; rebuild the Linux target afterwards.
* CorDebug callbacks must not double-stop: both legacy `OnException` and `OnException2` are hooked,
  so `StopExecution` sets `_stopped` before raising and `ContinueAfterCallback` refuses to resume
  while stopped; guard each exception callback with `_stopped` so a second callback for the same
  event never raises another stop or silently resumes.

### 77. Debugger Tear model random actions and shared disassembler store (01/01/2027 01:07 AM)
* Tear explores action subsets/steps randomly, so model reply assertions for stateful debugger
  actions must guard preconditions that depend on earlier actions (module-breakpoint rename only
  when breakpoints existed before, object-ID actions only while stopped, Reload All Method Bodies
  only when the capability is present); otherwise a valid no-op action fails the model instead of
  a regression. Read `w.state.before` (or snapshot fields) instead of assuming action order.
* `DisassemblerSettingsStore` is process-wide static state shared across Tear trials and tests;
  `DebuggerTearHost.Reset` must reset it (and tests should restore it in `finally`) or a prior
  trial's Gas/hidden-column settings leak into the next trial's disassembly expectations.
* `DebuggerWindowViewModel` owns the Modules pane's `ModulesDialogViewModel` instance; construct
  it with `subscribe: true` (or forward service module events itself) so module events update the
  pane's row list even before the pane is first shown, otherwise a later pane open shows stale
  modules.

### 78. Programmatic dock size changes must rebuild layout before close capture (01/01/2027 01:17 AM)
* `MainWindowViewModel.SetToolWindowSideSize` changes the persisted side width; if it does not raise
  `ToolWindowLayoutChanged`, the live window keeps the old Grid column/row bounds and
  `MainWindow.SaveWindowGeometry` -> `CaptureToolDockSizesFromLayout` overwrites the new width with
  the stale bounds on save/reload. View-side capture from `CaptureToolDockSizesFromLayout` passes
  `notifyLayout: false` to avoid recursive rebuilds while other callers rebuild the dock layout.
* Tear working copies of `DnSpy.App.TearHost` need the rebuilt `dnSpy.dll` copied/updated (or the
  TearHost rebuilt) after a `--no-dependencies` App build; otherwise Tear keeps running the old App
  binary. Keep search Tear models on a narrow target kind (e.g. Types); all-kinds searches over
  loaded DnSpy.Core can exceed TearHost's 10s request timeout.

### 79. dnlib PDB and marshal-presence APIs have platform/bit traps (01/01/2027 01:38 AM)
* dnlib reads Windows PDB files on Linux (`ModuleCreationOptions.PdbFileOrData` with the
  `Microsoft C/C++ MSF 7.00\r\n` magic sets `PdbState.PdbFileKind == WindowsPDB` and exposes
  documents/sequence points), but writing Windows PDB symbols throws
  `ModuleWriterException: Could not create a PDB symbol writer. A Windows OS might be required.`
  Detect the magic for merge, create a portable `PdbState` when the target has none, and on
  non-Windows skip `WritePdb` for WindowsPDB targets with a durable warning. `ModuleDef.PdbState` is
  read-only; use `CreatePdbState`/`SetPdbState` and `PdbState.Add(doc)` (Documents is IEnumerable).
* In dnlib 4.5 `FieldDef.HasFieldMarshal`/`ParamDef.HasFieldMarshal` are explicit metadata/parameter
  attribute bits, not a test for whether `MarshalType` is present. Gate marshal copying on
  `MarshalType is not null` (`HasMarshalType`), otherwise unmarshaled descriptors are silently
  dropped during type cloning/merging.

### 80. Classic .x.dll facades and contract metadata must match old identities (01/02/2027 02:18 AM)
* Returning the `PresentationFramework` assembly from `LegacyAssemblyLoadContext.Load` for a request for
  `PresentationCore`, `WindowsBase` or `System.Xaml` fails old extensions with type-load errors.
  Provide facade assemblies with the requested simple name and version 11.0.0.0 whose
  `TypeForwardedTo` attributes point at the public types in the shared `PresentationFramework` shim;
  the same applies to the `System.Windows.Forms` facade used by classic contracts/dialogs.
* Old contract fields declared `static readonly` (`MenuConstants.GUIDOBJ_*`,
  `AppToolWindowConstants.DEFAULT_CONTENT_ORDER_*`) must be non-literal fields: old binaries load
  them with `ldsfld` and throw `MissingFieldException` if the shim declares `const`. Match old type
  kinds too (`GuidObject`, `CaretPosition`, `EditorOptionKey<T>` are value types; `TagSpan<T>` is a
  class; `RuntimeAssemblyResolverResult` is a struct).

### 81. Classic BAML resources carry a length prefix and dot-normalized keys (01/02/2027 02:18 AM)
* WPF compiled `.g.resources` BAML streams start with a 4-byte length (0x0C) followed by UTF-16
  `MSBAML`, not ASCII `MSBAML`; detect that prefix before feeding the stream to `BamlDecompiler`
  (otherwise XML parsing sees control characters). `Application.LoadComponent` URIs use
  `;component/path.xaml` while the manifest resource is `path.baml` or a dot-normalized key in
  `<Assembly>.g.resources`; normalize both forms when locating resources.

### 82. TearHost settings dialogs need explicit open state and fresh extension providers (01/02/2027 02:18 AM)
* Avalonia `Window.Close` does not reliably make `IsVisible` false in headless TearHost; relying on
  `IsVisible` double-closes the window or skips reopening and can spin `Dispatcher.UIThread.RunJobs`.
  Track an explicit `_settingsDialogOpen` flag and clear it after Save/Cancel/Shutdown.
* Reusing a `MainWindowViewModel` to build a second `SettingsDialog` fails to add extension pages
  because classic/native providers cache Avalonia controls that still have a logical parent from the
  closed dialog. Call `vm.Extensions.Discover()` (or create a fresh VM) before constructing the next
  dialog so provider/control instances are recreated; clear the event log after discovery when
  resetting a Tear trial.

### 83. TearHost legacy fixture compilation and model steps must stay bounded (01/02/2027 04:01 AM)
* Compiling the Roslyn classic-extension fixture in every TearHost process costs ~5s and concurrent
  trials exceed the 10s request timeout; cache the built `.x.dll` in a hash-named temp directory
  guarded by a named `Mutex`, copy it into each process's private extension directory, and reset only
  the profile/log between opens.
* Keep the heavy settings-lifecycle model's `maxSteps` small (4) and fast-path repeated opens while a
  dialog is already open; 80-run Tear batches otherwise spend minutes recompiling/recreating dialogs.
* The real classic-extension model's cold process startup plus VM/dialog realization is ~3.5s standalone
  and exceeds Tear's 10s host-call timeout when parallel models saturate the CPU; `open` calls the
  lightweight `legacyRealPrime` op (VM creation only) so the first timed step only creates/shows its
  dialog or window while `open` absorbs the cold shell work. `scripts/run-tear-models.sh` and the
  full Tear package scripts keep `TEAR_CALL_TIMEOUT_MS`/`TEAR_OPEN_TIMEOUT_MS` at 30s because four
  concurrent Avalonia TearHosts can still stall a reset/show step past 10s.

### 84. WPF shim static initialization must avoid recursive collection factories (01/02/2027 02:18 AM)
* `ResourceDictionary.MergedDictionaries { get; } = new ResourceDictionary()` recursively constructs
  itself during `Application.Current` static initialization and stack-overflows the test process;
  initialize `MergedDictionaries` as `Collection<ResourceDictionary>`. Keep WPF shim property types
  binary-compatible when adding collections (for example `ItemCollection.Add` returns `int`).

### 85. Real classic Example1/Example2 exports include ambiguous context commands (01/02/2027 02:24 AM)
* Old `Example1.Extension.x.dll` exports several `MenuItemBase` classes with the same header
  (`Command #1`, dynamic `Copy token ...`): a tree-view context command (`TVCtxMenuCommand`, whose
  `CreateContext` returns null when the explorer selection is empty, so `Execute` no-ops) and a
  main-menu command (`ExtensionCommand1`). Tests selecting a classic command by `Title` alone can
  pick the context command and see no `MsgBox` call; resolve the command id from
  `ExtensionMenuItems` (`Extension/Command #1`) or filter by the type/command id.
* Real old `Example2` `ModuleChildNode.Decompile` calls `Thread.Sleep(2000)` and writes tooltip
  reference data (`StringInfoReference`); the legacy host prints decompiler output as plain text,
  so assertions should check the produced text/comment rather than the reference payload text
  (`The real secret is actually 42 not 1234` does not appear in the document).

### 86. Parallel Tear models must use process-scoped temp working dirs (01/02/2027 03:26 AM)
* Tear runs model files concurrently, and each model gets its own TearHost process. Fixed paths such as
  `Path.Combine(Path.GetTempPath(), "dnspy-tear-sr")` are shared by `save-resources` and
  `resources-baml-merge`; one host deletes/recreates the directory while the other saves or resets,
  producing flaky duplicate-resource errors and missing temp save files. Include
  `Environment.ProcessId` in every TearHost working/profile directory name.

### 87. .NET 11 framework WindowsBase conflicts with LegacyCompat facade (01/02/2027 05:58 AM)
* .NET 11's `Microsoft.NETCore.App.Ref` ships a `WindowsBase` 4.0.0.0 reference assembly while
  `src/LegacyCompat/WindowsBase` builds the classic-extension facade with version 11.0.0.0. Projects
  consuming that facade (`DnSpy.App` directly, and `DnSpy.App.Tests`/`DnSpy.App.TearHost` through
  it) get MSB3243 during RAR unless the framework reference is removed. `Directory.Build.targets`
  drops the framework `WindowsBase` `Reference` before `ResolveAssemblyReferences` for those
  consumers; keep the facade's simple name/version because classic extensions bind it (trap 80).
* Ported Mono.Debugger.Soft files in `src/Extensions/DnSpy.Extension.Debugger/MonoDebug/` keep CRLF
  line endings. `.gitattributes` sets `whitespace=cr-at-eol` for them so `git diff --check` treats
  CR as part of the line ending instead of trailing whitespace; avoid normalizing whole CRLF files
  just to silence that check.

### 88. LegacyCompat facade projects must live in dnSpy.slnx (01/02/2027 07:20 AM)
* `PresentationCore`, `WindowsBase`, and `System.Xaml` are `src/LegacyCompat` type-forwarder
  assemblies referenced by `DnSpy.App`, with `AssemblyVersion` 11.0.0.0 for classic extensions.
  They must be listed in `dnSpy.slnx` alongside the other LegacyCompat projects. When they are only
  transitive project references outside the solution, `dotnet build dnSpy.slnx -c Release` binds
  their pre-existing Debug outputs, and the subsequent `build.sh` Release test-project builds with
  `--no-dependencies` fail with CS0006 on missing `obj/Release/net11.0/ref/*.dll` files.
* Keep every `src/LegacyCompat/*/*.csproj` referenced by `DnSpy.App` in `dnSpy.slnx` so solution
  restore/build produces matching configuration ref assemblies for Release CI and packaging.

### 89. Version bumps must not break version-coupled tests (01/02/2027 07:30 AM)
* `Directory.Build.props` drives the shared `<Version>` for the app, CLI, MCP server, and sample
  fixtures. Tests that hardcode `1.0.0` or `1.0.0.0` for `DnSpy.SampleLibrary` titles/versions,
  `ProductInfo`, or `McpDispatcher.ServerVersion` fail on the first release after a bump even when
  the product is correct.
* Derive expected versions from the loaded assembly (`typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.GetName().Version`)
  or `DnSpy.Core.ProductInfo.Version`; keep literal versions only for synthetic fixtures. Run the
  full suites in Release before publishing a version bump.
* `scripts/smoke.sh` also asserts the CLI banner version; read `<Version>` from `Directory.Build.props`
  instead of hardcoding it so the release smoke step survives future bumps.
* Product version text shown in the UI comes from several places: `MainWindowViewModel.VersionText`
  (Welcome badge), the `Recreated_0531` locale value (About and Settings dialogs, formatted with
  `ProductInfo.Version`), built-in `IExtension.Version` properties, `McpDispatcher.ServerVersion`,
  and the CLI help banner. Keep all of them derived from `ProductInfo.Version`; do not bake a
  release number into locale XML or XAML, and refresh the formatted locale label on
  `CultureService.Changed`.

### 90. Localization resource writes are quadratic per key (01/02/2027 08:36 AM)
* Avalonia's `ResourceDictionary` indexer setter calls `RaiseResourcesChanged()` on every
  assignment. Writing all ~1600 `Loc_*` keys one by one re-evaluates every `DynamicResource`
  binding in the visual tree ~1600 times, so a single culture switch took tens of seconds in
  tests and in the About/Settings dialogs.
* `Localization.ApplyToResources` must batch the update: build an unowned `ResourceDictionary`
  containing existing entries plus the new `Loc_*` values (preserving merged/theme dictionaries)
  and assign `app.Resources` once so Avalonia raises a single change notification. Keep the early
  no-change check to avoid replacing the dictionary on repeated `EnsureResources()` calls.

### 91. Debugger output can arrive after the exit signal (01/02/2027 09:12 AM)
* The debug service posts stdout/stderr lines through `PostToUi`, while `WaitForExitAsync`
  completes from the terminated event. Under parallel shard load the awaited continuation can run
  before the queued output callback, so asserting on `DebuggerWindowViewModel.OutputText`
  immediately after `WaitForExitAsync` is racy (observed as a missing `sum=0` in the EnC test).
* After `WaitForExitAsync`, pump the dispatcher and poll `OutputText` until the expected line
  arrives (with a short timeout) before asserting; keep the assertion message carrying the
  captured output for diagnostics.

### 92. Background image rotation races deterministic render assertions (01/02/2027 09:16 AM)
* `BackgroundImageService` keeps rotating profile images on its interval timer after
  `Configure`/`ApplySettings`. Tests that assert the first (`red`) image path or capture a
  baseline after re-applying settings flake under load if the profile interval is short (80 ms)
  because the timer can advance to the second image before the assertion/render completes.
* Use a long interval for deterministic assertions and rendering; shorten the interval only in
  the isolated rotation section, reconfigure to reset the index, and restore the long interval
  before continuing.
