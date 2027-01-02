# Testing and verification rules

- Run the narrowest relevant test filter while iterating, then all three test suites before
  claiming completion. UI-only changes need a rendered frame check (`CaptureRenderedFrame` in
  headless tests, or automation screenshots under Xvfb) and someone must actually look at the PNG.
- `tests/DnSpy.App.Tests` renders real pixels: `TestAppBuilder` uses `UseHeadless` with
  `UseHeadlessDrawing=false` + `UseSkia()`. Artifacts land in `/tmp/dnspy-next-headless-tests/`.
- **Use Tear for UI and stateful core/engine logic changes and for bugs that are hard to
  reproduce.** Tear models live in `tests/tear/*.tear.ts` and drive the real app through hosts:
  headless Avalonia controls via `tests/DnSpy.App.TearHost` (`tests/tear/harness.ts` is the local
  host wrapper; the tooltip and `shell-docking` models are reference examples), and core/engine behavior through
  the CLI or another headless host process when no UI is involved. Install once with
  `(cd tests/tear && bun install)`; Bun and the installed `./node_modules/.bin/tear` CLI are
  required. Run `./scripts/run-tear-models.sh`, which defaults to 5 trials per model for a ~2 minute
  pass; set `TEAR_RUNS=80` for the exhaustive stress run.
  - Use Tear for stateful or sequence-dependent behavior in UI **and** core/engine code:
    workspace/explorer/tree/tab/document state, metadata editing and undo/save/reload sequences,
    C#/IL edit-and-merge and object-model invariants, search/find/replace/incremental search
    state, analyzer/string-searcher result refresh and navigation, debugger/session/breakpoint
    state, settings/theme/session persistence, export lines, and parsers/transformers/state
    machines with history. Pure one-input validation or simple single-call CRUD stays in ordinary
    unit tests; Tear targets multi-step sequences, invariants, timing/order, concurrency and
    intermittent failures.
  - Any UI interaction/state change (hover/tooltip lifetimes, focus, menus, dialogs, panes/tabs,
    keyboard shortcuts, debounced or timer-driven transitions) or stateful core/engine change
    includes a Tear model addition or update covering the changed behavior. Rendered-frame and
    unit checks complement it; they do not replace a multi-step model.
  - Settings/theme/background Tear model: `tests/tear/settings-theme-background.tear.ts` drives
  TearHost's `settings*`, `theme*` and `background*` operations through multi-step persistence,
  High Contrast visibility/selection and per-target background profile invariants.
- Ordering: for a new feature or logic fix, make the focused unit/headless tests pass first
    (they pin the expected behavior and localize import/compile/assertion errors), then
    add/extend and run a quick Tear model after that baseline passes and before the full test
    suites; keep both. For a bug whose reproduction needs many steps, specific event ordering,
    timing, or intermittent sequences, start with a quick Tear model to reproduce and shrink it
    before changing product code, then pin the minimal case as a fast unit/headless regression
    test. A quick model has one target, 3-6 actions, named assertions, small `maxSteps` (around
    10), and grows only when the small model finds nothing. Tear prints a `tpbt1_...` replay
    token; include the replay command in the report and confirm it with `--twice`.
  - Model tests talk to the real app through hosts and observe snapshots. Track optional
    `test.state` only for the minimal oracle the snapshot cannot express (for example an
    expected open/pending/hide-timer-armed flag); change state only in `act`/`reply` and keep
    `choices`/`check` read-only. Never re-implement the feature or a shadow state machine in
    the model.
  - Keep models deterministic: no wall clock, sleeps, or randomness in assertions. Add an
    explicit host action for timer advancement (`hoverTick`, `glyphTick`, `glyphHideTick`, ...)
    and drive real pointer/keyboard events (`window.MouseMove`, `KeyPress`, ...) for the rest.
    Extend `tests/DnSpy.App.TearHost` (or add another headless host process/CLI host for another
    surface) when new actions are needed; see trap 46 for the headless `DispatcherTimer` quirk.
  - Prove every model can fail before relying on it: plant the regression (temporarily break
    the real code, or support `bug` variants in the host and run `--plant-bug`), observe the
    shrunk failure and replay token, replay it, revert the plant, and confirm the model passes.
    Wire the model's run command into `tests/tear/package.json` and
    `scripts/run-tear-models.sh`; `.tear-failures/` and `node_modules/` stay ignored.
- Docking/search Tear models: `shell-docking.tear.ts` (tool-window docking/REPL plus saved
  orientation/side sizes), `toolwindow-layout-drag.tear.ts` (tab drag/drop across groups/sides,
  group size/orientation and independent dock width persistence, close-all-groups-but-this), and
  `search-panel-refresh.tear.ts` (search auto-refresh on document/assembly changes, explicit vs
  auto-loaded loads, removals, workspace clear and scoped selection changes).
- Resource/BAML/merge Tear model: `tests/tear/resources-baml-merge.tear.ts` drives the TearHost
  `rm*` operations through ImageList dimension scaling, BAML disassembly highlighting and inline/raw
  save semantics, multi-module resource editing/raw save, and durable merge warnings; wire its run
  command in `tests/tear/package.json` (`test:tear:resources-baml-merge`).
- VB Edit Code Tear model: `vb-edit-code-parity.tear.ts` drives the real Edit Code window through settings changes, VB partial Edit Method/Add Class skeletons, per-language `CodeEditorVb*` profile updates, `VisualBasicCompiler*` option updates and compile/merge outcomes.
- Hex editor Tear models: `hex-editor-commands.tear.ts` (filters, clear-vs-delete, formats/options,
  keyboard copy/paste chords), `hex-metadata-table.tear.ts` (table rows, sort table/selection,
  copy/paste records, Go to RID), `hex-settings-persistence.tear.ts` (hex settings normalize/save/
  reload) and `hex-save-incremental.tear.ts` (CodeDocumentView save-selection and incremental
  search commit/cancel). `HexCommandParityTests` also renders and saves `hexview-*.png`,
  `hex-metadata-table-window.png`, `settings-hexeditor-*.png` and `hex-command-surface.png`
  under `/tmp/dnspy-next-headless-tests/`. `HexUiWiringTests` covers the Hex Editor background
  profile/flat gates and the memory-mapped hex open path. `hex-search-replace.tear.ts` drives
  TearHost's `hvSearch`/`hvSelect` operations through all hex search data kinds, wildcards,
  case/endianness options, Find Selected, Replace Next/All and search clear state.
  `HexSearchParityTests` covers parser/data-kind/matcher semantics, non-overlapping replace,
  CodeDocumentView search/replace UI wiring and persisted settings.
- Editor display Tear model: `editor-display-options.tear.ts` drives TearHost's
  `editorUi*` operations through the real Output panel and REPL editor controls, checking
  highlighting, brace matching, URL hyperlinks, block-structure guides, wrap glyphs, line
  compression and forced ClearType across multi-step option changes. `editorUi*` host operations
  live in `tests/DnSpy.App.TearHost`; the same area is covered by
  `EditorViewerParityTests`/`EditableCodeViewTests` and `MemoryDisassemblyTests`.
- Classic `.x.dll` compatibility tests: `LegacyRealOldExtensionTests` (all 11 old bundled `.x.dll` + old Example1/Example2 discovery/features/settings/tree/toolwindow/document factories), `LegacyRealOldUiTests` (old Example1 XAML settings page bindings/persistence and rendered frame, old dnSpy.Extension.MCP settings page bindings/buttons/legacy JSON round-trip, ILSpy page ParentGuid placement, unsupported-export Output diagnostics), `LegacyContractSurfaceTests`/`LegacyVsTextShimTests`/`LegacyDecompilerHexShimTests` (real old metadata binding and shim behavior), `LegacyWpfXamlCompatTests` (embedded XAML/BAML loader, bindings/events/templates and classic WinForms file dialogs), and `LegacyImageStreamParityTests` (serialized image/ImageList resource NRBF layout, 4/8/16/24/32-bit ImageListStreamer roundtrips and old Windows Forms fixture compatibility). Tear models `settings-legacy-pages.tear.ts`, `legacy-migration-extension.tear.ts` and `legacy-real-extensions.tear.ts` (`npm run test:tear:legacy-real-extensions`) drive the real settings dialog/toolwindow/tree/document lifecycle against compiled or copied classic `.x.dll` extensions; the `legacy-real-extensions` model declares the `real-legacy-drops-option2` planted-bug variant (`tear test legacy-real-extensions.tear.ts --plant-bug`), and the TearHost fixture DLL is cached in a hash-named temp directory guarded by a named mutex so parallel trials stay under the 10s request timeout.
- `settings-theme-background.tear.ts` also exercises the flat Hex Editor background gates
  (`BackgroundImageApplyToHexEditor` / `BackgroundImageApplyToHexViewer`) against the shared
  Hex Editor profile and verifies that configured profiles are not overwritten on configure/save/
  reload.
- CLI Tear models use `tests/DnSpy.Cli.TearHost` (wrapped by `tests/tear/cli-harness.ts`) so
  repeated trials invoke the real `DnSpy.Cli.Program.Main` in one persistent process instead of
  spawning `dnspy-cli` per action; `scripts/run-tear-models.sh` and `tests/tear/package.json`
  build both Tear hosts and the CLI before running `tear test`. `cli-gac-options.tear.ts` covers
  classic `--gac-file` resolution through `--user-gac`/Mono layout, `--no-gac` rejection of a
  versioned `mscorlib` request, `--no-gac` with explicit `--user-gac`, help-synopsis flags and
  member-token ownership rejection; it declares the `ignore-user-gac` planted-bug variant used by
  `tear test cli-gac-options.tear.ts --plant-bug`.
- Every automation script uses a throwaway profile by default; pass `--profile <dir>` to persist.
- Popups/context menus are separate top-level windows and are not in `RenderTargetBitmap` captures.
  Verify right-click menus via Xvfb + `xdotool` + `import -window root` (see `docs/AUTOMATION.md`).
  We verified the code-document menu (Edit Method/Class C#, Add Class, Edit IL, Go to metadata
  token, Find/Incremental Search, Copy/Select All) and the explorer tree menu this way.
- CodeView drag selection is covered by `CodeSelectionTests` using Avalonia.Headless mouse events.
- Round-trip checks: rename -> decompile/IL/export before saving (`RoundTripTests`), C# merge ->
  save -> load into collectible `AssemblyLoadContext` and invoke via reflection
  (`CSharpEditorTests`), IL round-trip through ILAsm (`AsmEditorExtensionTests`), AddTypes in-memory
  decompilation (same file), MCP round-trip (`McpExtensionTests`), DAP launch/breakpoint/locals/
  stepping (`DapDebuggerTests`). Baseline parity tests read `DNSPY_BASELINE_DIR` from the
  environment or gitignored `.env` (see `.env.example`) and are skipped when it is unset or points
  at a directory missing the required assemblies.

