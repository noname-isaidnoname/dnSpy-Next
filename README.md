# dnSpy Next

An independent cross-platform rebuild of [dnSpy](https://github.com/dnSpy/dnSpy) / [dnSpyEx](https://github.com/dnSpyEx/dnSpy) on **.NET 11** and **Avalonia 12** for Linux and Windows. Open, browse, decompile, search, analyze, edit, and debug .NET assemblies from a single desktop app. On top of the upstream dnSpyEx behavior, this rebuild adds features and behavior changes of its own (listed in Highlights below): it is an independent reimplementation, not a byte-for-byte clone of upstream dnSpyEx.

![dnSpy Next main window with a decompiled class](docs/screenshots/02-csharp-decompile.png)

## Highlights

- **Assembly explorer & decompiler**: lazy-loaded type/member tree with icons and metadata tokens, C# decompilation (ICSharpCode.Decompiler 11.3), IL disassembly, metadata overview, embedded resources, whole-module decompilation, and BAML-to-XAML decompilation.
- **Real assembly editing (AsmEditor)**: edit classes and methods in C#, delete/change member signatures in place, add new classes/members with partial-class skeletons, duplicate/delete/create types and members, edit metadata through full dnSpy-style per-entity dialogs (Type/Method/Field/Property/Event/Assembly/Module/Resource/Namespace) including base types, signatures, parameters, generic parameters, interfaces, custom attributes, security declarations, P/Invoke maps, overrides, marshaling, constants and accessors; delete confirmations, live validation, compact duplicate dialog, Alt+Enter/Del shortcuts, and undo/redo metadata edits. Per-method **IL Instructions** dialog edits CIL opcodes/operands/branches/switches, locals and exception handlers with validation and stack analysis; **Replace Method Body with Stub** and **Copy IL Bytes** (Ctrl+B) are available from menus and context menus. Whole-module IL editing round-trips through Microsoft ILAsm 11; Save Assembly dialog with `.bak` backup and a baseline-style **Save Module** dialog (Main/MD Writer Options/Metadata/Cor20/PE tabs mapping real dnlib writer options).
- **Top-level Edit Code window**: baseline-style C# editor (AvaloniaEdit) with syntax highlighting, member token/RVA/file-offset comments, undo/redo/restore, Roslyn diagnostics panel with severity/text filters, F4/F8 next and Shift+F4/Shift+F8 previous diagnostic, baseline TSV copy, help links, compile timing, auto-compile (independent of IntelliSense), basline-style titles and “Decompiling” overlay, multi-document selector (main.cs / main.g.cs / added sources), Add Assembly Reference (Ctrl+O), Add GAC/Runtime Reference (Ctrl+Shift+O) and Add Source Code (Ctrl+Shift+A), baseline compile shortcuts (Ctrl+Enter/F5/F6/F7/Ctrl+Shift+B/Ctrl+Alt+F7/Alt+F8). Esc dismisses popups without closing the window. `Edit Method` and `Add Class Members` generate partial-class skeletons that compile against the rest of the type; `Add Class (C#)` opens a baseline-style Add Type dialog.
- **Roslyn IntelliSense**: completion opens while typing identifiers/`.`/`?.` (or Ctrl+Space/Ctrl+J): instance-member filtering, icon + name list, 16 category filter toggles with `Alt+<key>` access keys, separate syntax-highlighted signature/return-type/XML-doc description panel, commit characters, Enter rules, suggestion mode, MRU, live filtering, Up/Down/PageUp/PageDown, Enter/Tab/click accept, Escape dismissal, plus **Signature Help** (`(`, `,`, Ctrl+Shift+Space, overload cycling) and **Quick Info** (hover or Ctrl+K, Ctrl+I).
- **Code viewer with navigation**: syntax-highlighted read-only document view with **word wrap enabled by default**, line numbers, mouse selection/drag, copy, Find/Replace (`Ctrl+F`, `Ctrl+H`, Replace Next/All, regex capture expansion, undo/redo, true incremental search `Ctrl+I`), **Ctrl+click go-to-definition**, **brace matching/Ctrl+]/Ctrl+Shift+] select-to-brace**, hover symbol and number-literal tooltips, **Ctrl+G Go to Line**, **Go to MD Token (Ctrl+D)** and **Go to MD Table Row (Ctrl+Shift+D)** dialogs, Go to Entry Point/Global Cctor, zoom dropdown + Ctrl+wheel + shortcuts, code context menu actions (New Tab, Edit Type, Analyze, Search MSDN, etc.) and themes.
- **Search, find & analysis**: workspace search with baseline kinds/locations, match-any-term, `/regex/` syntax, framework/compiler-generated/resource options, live 500 ms search, 10,000-result cap, and result context menus; in-document find/replace/incremental search; multi-root analyzer with extended categories (overrides, fields read/write, instantiations, exposed-by, extension methods, attributes, raised-by) and context actions; Output sources with timestamps/line numbers/save; and a full C# Interactive REPL (history, `#help/#clear/#reset/#r/#load`, save/copy code).
- **Live debugging**: integrated interactive Debugger window backed by real **netcoredbg DAP**, **Mono** soft-debugger and Windows **CorDebug** engines (all four baseline debug engines: .NET, .NET Framework, Unity and Unity Connect): Debug Program dialog (debug engine/runtime version/break-at/environment editor/args/working dir/validation/recent programs, Unity Connect reconnect persistence), full-metadata Attach to Process dialog (7 columns, prefix filters), Breakpoint Settings (condition Is true/When changed, hit count operators, client-side filter expressions, tracepoints with continue-or-stop, enabled, function and module breakpoints), Exception Settings (categories, conditions, COM/HRESULT code lookup, specific CLR types, break-on-all), docked Modules tool pane with module/process/AppDomain editing, continue/pause/step over/into/out, detach/restart/start without debugging, threads, call stack with IP/offset display, locals/variables tree with Edit Value/Copy/Add to Watch/Object IDs, watches, categorized output toggles, live-propagated debugger options (hex/digit formatting, syntax highlighting, local sorting, compiler-generated/deprecated filtering, changed-value highlighting, Just My Code), per-engine disassembly pane honoring MASM/NASM/GAS and content display options, and keyboard shortcuts.
- **Member metadata comments**: decompiled C# and IL show `// Token: 0x… RID: … RVA: … File Offset: …` comments before types/members by default (toggle in Decompiler C#/IL settings).
- **Visual Basic decompilation**: native AST-to-VB output with VB token comments, `.vb` documents, syntax highlighting, language selection/history, whole-module output and Visual Basic project export.
- **Create and edit assemblies**: **Create Assembly…** and **Create NetModule…** dialogs with live validation and virtual paths, editable C# classes/methods, metadata editing, IL round-tripping, Save As/Save Module/Save All.
- **Bookmarks and hex viewer**: persistent per-profile bookmarks with glyph margin markers, Ctrl+F2 toggle, F2/Shift+F2 and Ctrl+K navigation, and a Bookmarks dock; binary **Hex** documents for loaded assemblies with byte/ASCII columns, selection/copy, GoTo offset (Ctrl+G) and memory-mapped or in-memory file loading (Environment > General > Use memory-mapped IO).
- **Tabs, history and summaries**: single-click opens in the active tab, Ctrl+click opens a new tab, opening a member shows its whole declaring type and jumps to the member, Back/Forward history is per tab, container nodes open summary documents, Ctrl+T clones the active tab, and horizontal/vertical tab groups split the document area (move/merge/close via Window and tab context menus).
- **Rich settings**: baseline-style settings tree (Environment General/Fonts, Decompiler C#/IL, Compiler Auto Compile/C#/Visual Basic, Code Editor, Text Viewer, Output Window, Assembly Explorer, Debugger, BAML Decompiler, REPL, Background Image, Disassembler, Extensions, MCP Server, About) whose options are wired to real behavior: ICSharpCode.Decompiler C#/IL settings, Roslyn C#/Visual Basic compiler options, auto-compile delay, full Code Editor/Text Viewer/Output/REPL pages (General, Scroll Bars, Tabs, Advanced), command-line and display defaults, UI/Output/Hex/editor fonts, High Contrast theme (revealed by Show all themes), per-target background image profiles (viewer, REPL, code editor, output, hex) with files/folders, placement, stretch, margins, offsets, zoom, random order and interval, MASM/NASM/GAS x86 code style options consumed by the disassembler, memory-mapped IO toggle, MCP log clipboard copy, explorer token display, BAML auto-decompile, and debugger stop-at-entry default.
- **C# Interactive**: stateful Roslyn scripting REPL with variables persisting across submissions.
- **Extensions**: MEF-style native extension host with rebuilt Analyzer, String Searcher, AsmEditor, Scripting, BAML Decompiler, Debugger, and MCP extensions (example extensions are development/test fixtures and are excluded from release artifacts), plus a classic dnSpy `.x.dll` compatibility host (menus and live context menus, toolbar buttons and programmatic toolbar objects, closable tool windows, tree nodes, document factories, decompilers, interactive settings pages, message-box/input prompts, host services, command-line handlers, old `.dntheme` files, programmatic WPF-control UI adapters, and a real classic XAML/BAML loader for embedded extension `.xaml`/`.g.resources` controls with bindings, events, windows/dialogs and MessageBox routing to the host; classic WinForms file/folder dialogs route to the host dialog service; existing classic Example1/Example2 and bundled `.x.dll` extensions load against the rebuilt `dnSpy.Contracts.*`, `Microsoft.VisualStudio.*` and WPF facade shims).
- **Old settings import**: first-run migration of classic `dnSpy.xml` (themes including High Contrast, fonts, language, layout, file lists, open tabs with node paths/caret positions/zoom, bookmarks, debugger settings/breakpoints/exceptions/watches and decompiler options) plus `--import-settings <path>`.
- **Windows parity**: JIT-debug launch/attach (`-e`/`--jdinfo`), File ▸ Restart as Administrator (save prompt before elevation, abort on cancel), classic .NET Framework/Mono GAC, reference-assembly and FileLists scanning (native DLLs filtered), and Environment ▸ General Windows Explorer integration.
- **Localization**: App UI strings (dialogs, panels, menus, status/error messages, tooltips and dynamic settings pages) resolve through `Localization.T`/`DynamicResource` catalog keys. English and 14 locale catalogs (`cs`, `de`, `es-ES`, `fa`, `fr`, `hu`, `it`, `pt-BR`, `pt-PT`, `ru`, `tr`, `uk`, `vi`, `zh-CN`) have complete 5,146-key/placeholder parity enforced by catalog tests.
- **CLI, MCP and automation**: headless `dnspy-cli` for info, listing, decompilation, IL, metadata, search, analysis, export, and token trees; `dnspy-cli mcp` exposes a 44-tool MCP stdio server (inspection, xrefs, constants, attributes, IL patching, renaming, templates, saving); scripted headless UI automation for testing.

## Screenshots

| | |
| --- | --- |
| **Decompiled C#**: syntax highlighting and explorer tree | **IL disassembly** |
| ![C#](docs/screenshots/02-csharp-decompile.png) | ![IL](docs/screenshots/05-il-disassembly.png) |
| **Search across assemblies** | **Call-graph analyzer** |
| ![Search](docs/screenshots/03-workspace-search.png) | ![Analyzer](docs/screenshots/04-call-graph-analyzer.png) |
| **Edit Code window (C#)**: Edit Method skeleton | **Roslyn diagnostics** |
| ![Edit Code](docs/screenshots/10-edit-code-csharp.png) | ![Errors](docs/screenshots/14-edit-code-errors.png) |
| **Add Class** | **Save Assembly / Save Module dialogs** |
| ![Add Class](docs/screenshots/13-add-class-csharp.png) | ![Save](docs/screenshots/15-save-assembly-dialog.png) |
| **Debugger paused at a breakpoint**: threads, stack, locals | **C# Interactive** |
| ![Debugger](docs/screenshots/22-debugger-paused.png) | ![Scripting](docs/screenshots/20-csharp-interactive.png) |
| **Light theme** | **Blue theme** |
| ![Light](docs/screenshots/08-csharp-light.png) | ![Blue](docs/screenshots/09-csharp-blue-classic.png) |
| **Edit Method (C#) skeleton** | **Add Class Members (C#) skeleton** |
| ![Edit Method](docs/screenshots/25-edit-method-skeleton.png) | ![Add Class Members](docs/screenshots/26-add-class-members.png) |
| **C# IntelliSense completion popup** | **Metadata edit dialog (method)** |
| ![Completion](docs/screenshots/29-csharp-completion.png) | ![Metadata dialog](docs/screenshots/27-metadata-edit-method.png) |
| **Metadata create-type dialog** | **Settings** |
| ![Create Type](docs/screenshots/28-metadata-create-type.png) | ![Settings](docs/screenshots/16-settings-appearance.png) |
| **Export to Project dialog** | **Save Module dialog** |
| ![Export](docs/screenshots/31-export-to-project.png) | ![Save Module](docs/screenshots/32-save-module.png) |

![Metadata overview](docs/screenshots/07-metadata-overview.png)

Generate fresh screenshots from the real UI under Xvfb with `./scripts/render-screenshots.sh` (written to `docs/screenshots/`).

## Building and running

Requirements: Linux x64 or Windows x64, [.NET 11 SDK](https://dotnet.microsoft.com/) (project targets `net11.0`; packages are restored from NuGet). Building on Linux additionally needs bash; headless UI tests use Xvfb.

```bash
# Build, run all test suites, and publish to artifacts/dnspy/ for the host platform
./build.sh

# Faster local Debug build without tests or publish
./build.sh -c Debug --no-tests --no-publish

# Cross-publish a self-contained Windows x64 build from Linux (or from Windows bash)
./build.sh --runtime win-x64 --self-contained --no-tests

# Build all four release archives (Linux/Windows x64, self-contained and framework-dependent) + SHA256SUMS
./scripts/package-release.sh

# Run directly from source (build the sample fixture first)
dotnet build samples/DnSpy.SampleLibrary/DnSpy.SampleLibrary.csproj
dotnet run --project src/DnSpy.App -- samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll

# Or use the published binary (dnSpy.exe / dnspy-cli.exe on Windows)
./artifacts/dnspy/dnSpy
```

`dotnet build dnSpy.slnx` builds the desktop app, CLI and extensions only; the test projects, TearHost and sample fixtures are excluded from the default solution build (use `./build.sh` or build those projects directly when needed).

`./build.sh` publishes the desktop app, the `dnspy-cli` CLI, the platform-matching vendored
`tools/netcoredbg` debug adapter, and the platform-matching native `ilasm` (`ilasm` on Linux,
`ilasm.exe` on Windows from `runtime.<rid>.Microsoft.NETCore.ILAsm`) to `artifacts/dnspy/`.
The published layout keeps only the apphost launchers at the top level (`dnSpy` and `dnspy-cli`
on Linux, `dnSpy.exe` and `dnspy-cli.exe` on Windows); all assemblies, runtime config files,
tools and docs live under `artifacts/dnspy/bin/`. `Build/AppHostPatcher` rewrites each apphost
so it loads its DLL from `bin/`. Use `--runtime win-x64` to emit the Windows apphosts.
Framework-dependent Windows output needs the .NET 11 runtime installed; pass
`--self-contained` to bundle it or `--no-self-contained` to force framework-dependent output;
cross-publishing a different OS (for example `win-x64` on Linux) enables self-contained output
automatically. `./scripts/package-release.sh` builds Linux and Windows x64 archives in both variants
under `artifacts/release/` with `SHA256SUMS`. The Windows publish vendors the upstream `netcoredbg.exe`
(`tools/netcoredbg-win64/`) alongside `dbgshim.dll` and its managed dependencies.

### Command-line options (desktop app)

```text
dnSpy [assemblies...] [options]

  --theme <dark|light|blue>     Start with a specific visual theme
  -l, --language <lang>         Default decompiler output language (csharp, il, vb or GUID)
  --culture <culture>           UI culture (e.g. de, fr, es-ES)
  --settings [pagekey]          Open Settings (optionally on a page key)
  --settings-file <path>        Use a settings file (JSON, or baseline dnSpy.xml import)
  --import-settings <dnSpy.xml> Import old dnSpy XML settings into this profile
  --multiple                    Start a new instance even when single-instance is enabled
  --dont-activate               Do not activate the running instance
  --select <type-or-member>     Open a type or member immediately
  --new-tab                     Open a new empty tab
  --analyze <type-or-member>    Run call-graph analysis for a type or member
  --search <query>              Search types, members and strings in loaded assemblies
  --search-for <type>           Search type (type, method, field, class, namespace, literal, ...)
  --search-in <location>        Search location (all, selected, folder, type)
  --find <query>                Open find-in-document in the active document
  --metadata [assembly]         Open the metadata overview
  --module [assembly]           Decompile the whole module into a document
  --export <directory>          Export the current assembly to a C# or Visual Basic project
  --dont-load-files             Do not open files passed on the command line
  --full-screen / --not-full-screen
  --show-tool-window <spec> / --hide-tool-window <spec>
  --show-startup-time           Report startup time in the Output window
  --extension-directory <dir>   Load extra extension assemblies from a directory
  -p, --pid <pid>               Attach the debugger to the process id
  -pn, --process-name <name>    Attach the debugger to the first matching process
  -e <event> / --jdinfo <addr>  Windows JIT-debug invocation flags (AeDebug; hex --jdinfo)
  --screenshot <file.png>       Save a window screenshot and exit
  --width <px> --height <px>    Window size
  --profile <directory>         Use an isolated settings/recent-files profile
  --automation <script.txt>     Run a UI automation script (see docs/AUTOMATION.md)
  --automate <script.txt>       Baseline alias (also --automate:<script> / --automate-noexit)
  --automation-noexit           Keep the window open after the automation script
  --name:value / --name / -name Forward custom arguments to classic extensions
  --version / --help
```

## Using dnSpy Next

### Open and browse

`File > Open Assembly…` (Ctrl+O) or drag files onto the window. The explorer lists namespaces, types and members with icons and metadata tokens (`@02000007`). Single-click any type or member to open it in the active tab; **Ctrl+click** opens a new tab. Opening a member decompiles its whole declaring type and jumps to the member; use the toolbar language switch or the context menu to open it as C#, IL or VB. **Metadata** opens an overview of assembly headers, references, resources and hashes; **Export to Project…** opens a baseline-style dialog (folder, solution creation, VS version, project GUID, unpack resources/.resx/BAML-to-XAML, SDK-style vs legacy csproj, progress and error/warning logs) and emits a buildable C# or Visual Basic project/solution using the current decompiler preferences; the selected VS version is remembered in settings. **Save Module…** writes the in-memory assembly with dnlib metadata/PE/Cor20 writer options.

### Edit in C#

Select a type or member and choose one of:

- **Edit Method (C#)…** (Ctrl+Shift+E): opens a partial-class skeleton containing only the selected method. The rest of the type is supplied as hidden context when compiling, so existing private members resolve. Compile applies the edited member in place.
- **Edit Class (C#)…**: opens the full decompiled class. Deleting a member or changing a signature removes/replaces it in the assembly when applied.
- **Add Class Members (C#)…**: opens an empty partial class; add new methods, fields, properties, etc. using the existing type's members as context.
- **Add Class (C#)…**: opens the Add Type dialog for a class/struct/interface/enum/delegate with namespace, accessibility, base type and modifiers, then opens the starter C# source in the Edit Code window.
- **Metadata editing**: `Edit` and context menus offer Create/Edit/Delete/Duplicate for types, methods, fields, properties and events, plus Edit Assembly (name, version, culture, hash algorithm, attributes). Metadata dialogs provide baseline-style tabs for attributes, parameters, generic parameters, constants, accessors, interfaces and base types; metadata edits are undoable with Ctrl+Z/Ctrl+Y when a text editor is not focused.

The editor opens in a separate top-level window. Edit the C# and press **Compile** (or Ctrl+Enter / F5). Roslyn compiles against the assembly's references and a patched target snapshot; on success the changes are merged into the in-memory assembly and all open documents refresh. On failure, diagnostics appear in the bottom panel (filter by All / Errors / Warnings; click a row to jump to its line; Copy all copies the list). **Esc** cancels.

Typing an identifier or `.` opens the completion popup; navigate with Up/Down, accept with Enter/Tab or click, dismiss with Esc. Press Ctrl+Space to request completion explicitly.

Changes are kept in memory until you save:

- **Save Assembly As…** (Ctrl+Shift+S): choose target path, optionally create a `.bak` backup, and save the edited assembly.
- **Rename…** (F2): rename the selected type/member in memory before saving.

Editing works on real framework assemblies too: references are resolved from the target directory plus the .NET runtime, with friend/internal access patched automatically.

### Edit IL

- **Per-method IL Instructions**: select a method and choose **Edit IL Instructions…** (Edit/AsmEditor/context menus). Edit instructions (opcode, numeric/string/token/ldstr operands, branch targets, switch targets), locals (types, pinned), exception handlers (Catch/Filter/Finally/Fault ranges), local-sig/max-stack options, with search, undo/redo, validation and stack analysis. **OK** applies the body in memory with full undo support.
- **Replace Method Body with Stub**: default baseline stub or Return Default/True/False/Null/Throw Null variants.
- **Copy IL Bytes** (Ctrl+B or context menu) copies the method's raw IL bytes as hex.
- **Whole-module IL**: **AsmEditor > Edit Whole-Module IL…** (F6) disassembles the module into an editable IL document. Modify it and press **Assemble & Apply** (Ctrl+S): the IL is assembled with Microsoft ILAsm 11, a `.bak` backup is written next to the assembly, the assembly file is atomically replaced, and the workspace reloads it. **Revert** discards unsaved IL edits.

### Navigate, search and analyze

- **Ctrl+click** any type, member, local, parameter or field in the C#/IL code viewer to jump to its definition (same-document symbols move the caret; cross-document symbols open the declaring type in a new tab and position the caret on the member).
- Hover a symbol for a signature/token tooltip; **Ctrl+]** jumps to the matching brace; **Ctrl+G** goes to a line (optionally `line,column`); **Ctrl+= / Ctrl+- / Ctrl+0** zoom the viewer.
- **Ctrl+F** opens find with match-case/whole-word/regex options; **Ctrl+I** opens incremental search; **F3 / Shift+F3** cycle matches.
- **Ctrl+Shift+F** opens workspace search (types, members, string literals; scope all/current assembly; case/whole-word/regex).
- **F4** runs the analyzer on the selected type or member: callers, callees, fields accessed, types used, and base/derived hierarchy. Click results to navigate.
- **Alt+Left / Alt+Right** navigate back/forward through opened documents.

### Debug

Press **F5** to open the interactive **Debugger** window. Set breakpoints by source file and line (start with the sample console app and break at `Program.cs:13`), launch a `.dll`/apphost with optional arguments and stop-at-entry, then use Continue, Pause, Step Over/Into/Out, Stop, and inspect Threads, Call Stack, Locals, and the Evaluate/Watch box. Output from the debuggee appears in the window. The Debug & Diagnostics dock separately provides a process explorer, launched-session list, captured output, and diagnostics snapshot documents.

> Linux note: netcoredbg on .NET 11 needs `libunwind-x86_64.so.8` preloaded; the extension sets `LD_PRELOAD` automatically. If the library is not installed on your distribution, install it (for example `libunwind8`).
>
> Windows note: the Windows publish uses the upstream `netcoredbg.exe` build (`tools/netcoredbg-win64/`), which supports launch/attach, breakpoints, stepping and inspection but not the Linux-build-only goto/Edit-and-Continue/thread-freeze patches; those commands remain capability-gated. Set `NETCOREDBG_PATH` to point at another compatible adapter build if needed.

### C# Interactive

Open the **C# Interactive** bottom dock, type C# statements or expressions, and press **Run** (Ctrl+Enter). Variables persist across submissions; **Reset** clears them.

### Settings and themes

`File > Settings…` configures appearance (Dark / Light / Blue classic themes plus High Contrast available with Show all themes, with live preview), UI/editor/output/hex fonts, default decompiler language, decompiler and compiler options, full viewer/editor/output/REPL behavior, per-target background images, disassembler code styles, memory-mapped IO, Windows Explorer integration (Windows), MCP server/logs, and shows loaded extensions. Settings are stored in `~/.config/dnSpyNext` on Linux or `%APPDATA%\dnSpyNext` on Windows (or the profile passed with `--profile`).

### Resources and BAML

Open embedded resources from the metadata view. WPF `.baml` records and `.g.resources` bundles are decompiled to XAML automatically; unsupported records fall back to a readable preview with a warning.

## Extension re-implementations

| Extension | What it provides |
| --- | --- |
| **AsmEditor** | C# edit/compile/merge engine (`asm-csharp-edit`), native ILAsm round-trip (`asm-il-roundtrip`), symbol rename, Save As with backup. |
| **Analyzer** | Callers/callees/fields/types/hierarchy analysis for types and members. |
| **String Searcher** | Finds string literals in assemblies with kind/scope filters. |
| **BAML Decompiler** | Converts WPF BAML records and `.g.resources` bundles to XAML. |
| **Debugger** | netcoredbg DAP service (launch, attach, breakpoints, stepping, stacks, scopes, variables, evaluate) plus process/session diagnostics. |
| **Scripting** | Stateful Roslyn C# Interactive engine. |
| **MCP** | Stdio JSON-RPC Model Context Protocol server with 44 tools and six embedded BepInEx documentation resources (`dnspy-cli mcp`), plus an optional loopback-only in-app HTTP/SSE host (Settings > MCP Server); protocol versions `2025-06-18`/`2025-03-26`/`2024-11-05` are negotiated. Tools cover assembly/type/member inspection, C#/VB/IL decompilation/disassembly, xrefs, overrides, attributes, constants and string literals, Unity message finder, Harmony/BepInEx templates, method IL patching (`force_return`, `nop_method`, `revert_method_il`), symbol renaming, C#/VB project export and assembly saving. |
| **Examples** | Minimal sample extensions demonstrating the extension contracts (development/test fixtures; excluded from published releases). |

## CLI (`dnspy-cli`)

```text
dnspy-cli info <assembly> [--json]
dnspy-cli list <assembly> [--types | --members] [--namespace <ns>] [--search <substr>]
dnspy-cli decompile <assembly> (--type <T> | --method <T::M> | --field <T::F> | --property <T::P> | --event <T::E> | --token <0x...> | --whole) [-l csharp|vb|il] [--spaces N] [--option key=value] [-o <file>]
dnspy-cli il <assembly> (--type <T> | --method <T::M> | --field <T::F> | --property <T::P> | --event <T::E> | --token <0x...> | --whole) [-l il] [--spaces N] [--option key=value] [-o <file>]
dnspy-cli metadata <assembly> [-o <file>]
dnspy-cli search <assembly> <query> [--kind all|types|members|strings] [--case] [--regex] [--whole] [--limit N] [--json]
dnspy-cli analyze <assembly> <target> [--json]
dnspy-cli export <assembly-or-dir-or-glob ...> -o <directory> [--lang csharp|vb] [--sdk-project] [--no-sln]
    [--sln-name <name>] [--slnx] [--vs <year>] [--project-guid <guid>] [--threads N] [--spaces N]
    [--option key=value] [--no-resources] [--no-resx] [--no-baml] [--no-stdlib] [--recursive]
    [--asm-path <dir>...] [--gac-file <assembly>...] [--user-gac <paths>] [--no-gac]
dnspy-cli tokens <assembly> [--type <Namespace.Type>]
dnspy-cli mcp [--quiet] [--preload <path>]... [--env NAME=VALUE]... [--profile <dir>] [assembly-or-directory ...]
```

See `src/DnSpy.Cli/README.md` for target syntax, JSON schemas, exit codes, decompiler `--option`/legacy dnSpy.Console flags, classic GAC lookup (`--gac-file`, `--user-gac`, `--no-gac`), `--spaces`, `--threads`, Visual Basic export and MCP details. `dnspy-cli mcp` starts an MCP server over stdio (44 tools and six BepInEx documentation resources); the desktop app also hosts the loopback-only streamable HTTP/SSE MCP server configured in Settings > MCP Server.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O / Ctrl+Shift+S | Open assembly / Save Assembly As |
| Ctrl+R | Reload assembly from disk |
| Ctrl+E | Export assembly to C# project |
| Ctrl+F, F3, Shift+F3 | Find in document / next / previous |
| Ctrl+Shift+F | Workspace search |
| F2 | Rename selected symbol |
| F4 | Analyze selected symbol |
| Ctrl+Shift+E | Edit Method (C#) |
| F6 | Edit Whole-Module IL |
| Ctrl+S | Assemble & Apply IL (when editing IL) |
| F5 | Open Debugger (in main window); compile C# (in Edit Code window) |
| Ctrl+Enter | Compile (Edit Code window) / Run (C# Interactive) |
| Ctrl+Space | Trigger C# completion (Edit Code window) |
| Ctrl+G | Go to line/column |
| Ctrl+B | Copy selected method IL bytes (hex) |
| Ctrl+] | Jump to matching brace |
| Ctrl+= / Ctrl+- / Ctrl+0 | Zoom in / out / reset |
| Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Undo / redo metadata edits (main window) |
| Alt+Left / Alt+Right | Navigate back / forward |
| Ctrl+W | Close active tab |

## Tests and verification

```bash
dotnet test tests/DnSpy.Core.Tests/DnSpy.Core.Tests.csproj
dotnet test tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj
dotnet test tests/DnSpy.App.Tests/DnSpy.App.Tests.csproj   # real pixel rendering + headless input
./scripts/smoke.sh                                          # CLI + export build + Xvfb UI automation
./scripts/render-screenshots.sh                             # regenerate docs/screenshots
```

The test suites cover metadata round-trips, decompilation, search/analysis/export, every extension, Roslyn compilation and merge round-trips through reflection, BAML decompilation, scripting, MCP JSON-RPC, DAP debugging, and Avalonia headless UI tests that render real pixels and exercise mouse/keyboard interaction. `docs/AUTOMATION.md` documents the scripted UI automation runner used for the smoke test and screenshots. Baseline parity tests compare against a dnSpyEx build specified by `DNSPY_BASELINE_DIR` in the environment or a gitignored `.env` file (copy `.env.example`) and are skipped when it is unset or invalid.

## Known limitations

- C# edits are applied in memory and saved with the assembly writer; no PDB is regenerated. Deleting a member sanitizes in-module references (direct IL calls become `nop`, dangling member refs remain metadata-valid); cross-module references to deleted members are not rewritten. Compiler-generated nested types are reused by family/renamed or removed when unreachable, and metadata row holes are compacted after deletions (so remaining tokens can shift after delete; undo restores exact bytes).
- Metadata editing preserves existing custom attributes/security/impl-map/marshal values on edit but the dialogs do not expose editors for all of them; deleting entities still referenced by remaining metadata/IL is rejected without mutating.
- MCP is exposed over stdio (`dnspy-cli mcp`) and through the optional loopback-only in-app HTTP/SSE host in Settings > MCP Server; prompts and sampling are not implemented.
- BAML decompilation covers common WPF records; rare record kinds fall back to warnings.
- Ctrl+click resolves symbols defined in loaded assemblies; BCL types that are not loaded from a workspace assembly are not navigable. Type inference for `var` and LINQ query ranges is limited.
- Word wrap is available in both the read-only viewer (default on) and editable code views. Visual Basic output is printed natively from the decompiled syntax tree without a C#-text conversion fallback, covering operators, custom events, pattern matching, throw expressions, async/enumerator constructs, stackalloc/sizeof and XML/assembly attributes; async-iterator source is emitted as the underlying state machine where VB has no async-iterator syntax. Tab groups support any number of horizontal or vertical groups with drag reorder inside a group and cross-group tab dragging. Newly created assemblies/netmodules stay in memory with a virtual path until Save As/Save Module/Save All; bookmarks support JSON/XML import and export, label filtering and clipboard export.
- netcoredbg ignores DAP `hitCondition`/`logMessage`, so the debugger enforces hit-count and tracepoint behavior client-side; per-type exception breakpoints use netcoredbg's `filterOptions` (exact full type names, predicates unsupported by the adapter); `dnspy-cli mcp` and the in-app MCP server are available; Edit and Continue, Set Next Statement, unwind-to-frame and Reload All Method Bodies are capability-gated by the active engine/adapter (the patched Linux netcoredbg build supports them, the upstream Windows build does not), and data breakpoints are not implemented.

## Credits and license

dnSpy Next is licensed under the **GNU General Public License v3.0** (see `LICENSE`). It is an independent cross-platform rebuild inspired by dnSpy and dnSpyEx (GPLv3), reusing UI concepts, icons and BAML/AsmEditor logic where compatible. It includes additional features and behavior changes beyond upstream dnSpy and dnSpyEx and is not intended to mirror their exact feature set or UI. Third-party components and their licenses are listed in `CREDITS.md`.
