# UI automation and visual testing

dnSpy Next can drive its own desktop UI from a plain-text script. The automation runner executes
commands on the real Avalonia UI thread, manipulates the real view models and controls, waits for
layout/render passes, and captures window frames with `RenderTargetBitmap`. It runs fully headless
under Xvfb (or on a normal desktop), each run uses a throwaway profile unless `--profile` is given,
and the process exits with code `0` on success or `1` on failure.

## Running

From the repository root:

```bash
# Run a script against the real desktop app under a virtual X11 display
xvfb-run -a -s "-screen 0 1600x1000x24" \
  dotnet src/DnSpy.App/bin/Debug/net11.0/dnSpy.dll --automation automation/smoke.txt

# Regenerate all README screenshots
./scripts/render-screenshots.sh

# Full CLI + exported-project build + desktop UI smoke test
./scripts/smoke.sh
```

`--automation <script>` writes `<script-without-extension>.log` next to the script and to stdout.
Every line ends with `RESULT: OK` or `RESULT: FAILED (exit N)`. On a failed step, a failure
screenshot is saved next to the script as `fail-HHmmss.png`. The baseline aliases
`--automate <script>`, `--automate:<script>` and `--automate-noexit` are accepted too (as are
`--automation=<script>` and `--automation-noexit`). Use `--automation-noexit` /
`--automate-noexit` to leave the window open after the script (handy while inspecting with
`xdotool`). A bare `--automate` looks for `automate.txt` next to the executable.

`automation/showcase.txt` produces the screenshots in `docs/screenshots/`. It runs against a
working copy in `/tmp/dnspy-next-showcase/` so the repository sample is never modified.

## Script syntax

One command per line. `#` starts a comment outside quotes. Arguments containing spaces are written
in double quotes; `\"`, `\\`, `\n`, `\r` and `\t` are understood. Commands are case-insensitive.

### Documents, navigation and search

| Command | Description |
| --- | --- |
| `open <path>` | Load an assembly (fails the script if loading fails). |
| `select <Type>` or `select <Type::Member>` or `select 0xTOKEN` | Open a type/member using the current language (C#/IL/VB). |
| `language csharp\|il\|vb` | Switch the active document's language (or the default for the next open). |
| `metadata [assembly]` | Open the metadata overview document. |
| `module [assembly] [csharp\|il\|vb]` | Decompile the whole module. |
| `resource <name>` | Open an embedded resource (BAML resources decompile to XAML automatically). |
| `search <query>` | Run workspace search with the current search options. |
| `search-option <kind\|scope\|case\|whole\|regex> <value>` | Configure search: kind `all/types/members/strings`, scope `all/current`, booleans `true/false`. |
| `analyze [target]` | Run the analyzer on the selected node (or the given type/member). |
| `dock search\|analyzer\|output\|scripting\|debug\|close` | Show/hide the bottom tool window. |
| `find <query>` | Open the in-document find bar and jump to the first match. |
| `close-find` | Close the find bar. |
| `close-tab`, `close-all`, `welcome` | Close the active tab / all documents. |
| `reload` | Reload the current assembly from disk. |
| `processes` | Open the Process Explorer document. |

### AsmEditor (C#, IL and metadata editing)

| Command | Description |
| --- | --- |
| `rename <new-name>` | Rename the selected type/member/namespace in memory. |
| `save-as <path>` | Save a copy of the current assembly immediately (no dialog). |
| `edit-class`, `edit-method`, `add-class`, `add-members` | Open the top-level Edit Code window: full class (`edit-class`), partial-class method skeleton (`edit-method`), Add Type dialog (`add-class`, then `add-type-accept`), or partial-class empty skeleton for adding members (`add-members`). |
| `edit-code-set <source>` | Replace the C# editor text (`\n` becomes newlines). |
| `edit-code-replace <old> <new>` | Replace the first occurrence of `<old>` in the C# editor. |
| `edit-code-compile` | Compile and apply; fails the script if Roslyn reports errors. |
| `edit-code-compile-fail` | Compile, expect failure, keep the window open with diagnostics. |
| `edit-code-caret <line> <column>` | Move the caret in the Edit Code C# editor (1-based line/column). |
| `edit-code-complete` | Explicitly open C# IntelliSense completion at the caret and log the item count. |
| `edit-code-accept-completion [index]` | Accept the selected (or given zero-based index) completion item; fails if the popup is closed. |
| `edit-code-close` | Close the Edit Code window. |
| `add-type-set <field> <value>` | Set a field in the open Add Type dialog: `name`, `namespace`, `kind` (Class/Struct/Interface/Enum/Delegate), `accessibility`, `base-type`, `sealed`, `static`, `abstract`, `partial`. |
| `add-type-accept`, `add-type-cancel` | Accept (validates and opens Edit Code) or cancel the Add Type dialog. |
| `edit-il-instructions` | Open the per-method IL Instructions dialog for the selected method. |
| `il-instructions-apply`, `il-instructions-close` | Apply the edited method body (validation errors block apply) or close the dialog. |
| `replace-method-body-stub [kind]` | Replace the selected method body with a stub (`Default`, `ReturnDefault`, `ReturnTrue`, `ReturnFalse`, `ReturnNull`, `ThrowNull`). |
| `copy-il-bytes` | Log the hex IL bytes of the selected method body. |
| `metadata-dialog <kind>` | Open a metadata editor dialog for the selected node: `create-type`, `edit-type`, `duplicate-type`, `create-method`, `edit-method`, `create-field`, `edit-field`, `create-property`, `edit-property`, `create-event`, `edit-event`, `edit-assembly`. |
| `metadata-dialog-ok`, `metadata-dialog-close` | Apply or cancel the open metadata editor dialog. |
| `edit-il` | Open the whole-module IL in the editable AvaloniaEdit view (AsmEditor). |
| `il-replace <old> <new>` | Replace the first literal occurrence in the IL editor. |
| `assemble-il` | Assemble the edited IL with Microsoft ILAsm 11, write a `.bak` backup, replace the file and reload it. |
| `save-as-dialog [path]` | Open the custom Save Assembly dialog (optionally pre-filling the target path). |
| `save-module-dialog [path]`, `save-module-dialog-confirm`, `save-module-dialog-close` | Open the baseline-style Save Module dialog (Main/MD Writer/Metadata/Cor20/PE tabs), apply it, or close it. |
| `export-dialog [directory]`, `export-dialog-run`, `export-dialog-close` | Open the Export to Project dialog (optionally pre-filling the folder), run the export, or close it. |
| `save-as-dialog-confirm`, `save-as-dialog-close` | Confirm or cancel the Save Assembly dialog. |

### Tool windows, dialogs and debugging

| Command | Description |
| --- | --- |
| `script <C# code>` | Execute a C# Interactive snippet in the scripting extension. |
| `script-reset` | Reset C# Interactive variables. |
| `debug` | Refresh processes/sessions and show the Debug & Diagnostics dock. |
| `debug-launch <exe-or-dll> [args...]` | Launch a program with captured stdout/stderr through the debugger foundation extension. |
| `debug-wait <timeout-ms>` | Wait for the latest debug session to exit. |
| `debug-snapshot <pid>` | Capture and open a diagnostics snapshot document. |
| `debugger-open` | Open the interactive Debugger window (netcoredbg DAP). |
| `debugger-break <source-file> <line[;line...]>` | Queue breakpoints in the open Debugger window (`line` list separated by `;` or `,`). |
| `debugger-launch <true\|false> <program> [args...]` | Launch a program under the debugger (first argument is `stopAtEntry`). |
| `debugger-wait-stopped <timeout-ms>` | Wait until the debugger reports a stopped event; fails on timeout. |
| `debugger-wait-exit <timeout-ms>` | Wait until the debugged program exits; fails on timeout. |
| `debugger-continue` | Resume execution after a stop. |
| `debugger-close` | Close the Debugger window and stop the session. |
| `settings` | Open Settings non-modally. |
| `select-settings-category <0-4>` | Switch Settings page using the legacy index mapping: 0 Environment > General, 1 Code Editor > General, 2 Decompiler > C#, 3 Extensions, 4 About. |
| `select-settings-page <key>` | Select a settings page by key, e.g. `environment.fonts`, `decompiler.csharp`, `decompiler.il`, `compiler.autocompile`, `compiler.csharp`, `codeeditor.general`, `codeeditor.advanced`, `textviewer.general`, `output.general`, `assemblerexplorer.general`, `debugger.general`, `baml.general`, `repl.general`. |
| `settings-close` | Close Settings. |

### Capture, assertions and flow control

| Command | Description |
| --- | --- |
| `screenshot <file.png>` | Render the main window to PNG. |
| `screenshot-dialog <file.png>` | Render the currently open dialog (Settings, Edit Code, Save Assembly). |
| `resize <width> <height>` | Resize the main window. |
| `wait <ms>` / `sleep <ms>` | Delay. |
| `log <text>` | Write a line to the log. |
| `dump` | Log assemblies, documents, theme, dock and search/analyzer counters. |
| `theme <dark\|light\|blue>` | Apply and verify a theme. |
| `expect-doc <substring>` | Assert the active document title contains the text. |
| `expect-text <substring>` | Assert the active document text contains the text. |
| `expect-line-count <min>` | Assert the active document has at least `<min>` lines. |
| `expect-workspace <min>` | Assert at least `<min>` assemblies are loaded. |
| `expect-search <min>` | Assert at least `<min>` search results. |
| `expect-analyzer <min>` | Assert at least `<min>` analyzer groups. |
| `expect-script <substring>` | Assert the C# Interactive output contains the text. |
| `expect-debug-session <state>` | Assert the latest debug launch session has the given state. |
| `expect-theme <dark\|light\|blue>` | Assert the current theme. |
| `exit [code]` | Stop the script with an optional exit code. |

## What the automation cannot capture directly

Popups such as context menus are separate X11/Avalonia top-level windows, so `RenderTargetBitmap`
on the main window does not include them. To verify a real right-click context menu, run the app
under Xvfb and capture the root window with ImageMagick while the menu is open, for example:

```bash
WID=$(xdotool search --name "dnSpy Next" | tail -1)
xdotool mousemove --window "$WID" 760 330 click 3
import -window root context-menu.png
```

The headless test suite (`tests/DnSpy.App.Tests`) covers the same controls with real pointer and
keyboard events through `Avalonia.Headless` (left-click drag selection, context menu contents,
C# Edit Code window compile/apply, debugger window breakpoints/locals/evaluation).
