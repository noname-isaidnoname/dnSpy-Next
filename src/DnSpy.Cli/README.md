# dnspy-cli

Headless command-line interface over `DnSpy.Core` (assembly loading, metadata, decompilation,
IL disassembly, search, analysis and project export).

```text
dnspy-cli [--help] [--version]
dnspy-cli info <assembly> [--json]
dnspy-cli list <assembly> [--types | --members] [--namespace <ns>] [--search <substr>]
dnspy-cli decompile <assembly> (--type <T> | --method <T::M> | --token <0x...> | --whole)
    [-l csharp|vb|il] [--spaces N] [--option key=value] [legacy flags] [-o <file>]
dnspy-cli il <assembly> (--type <T> | --method <T::M> | --token <0x...> | --whole)
    [--spaces N] [--option key=value] [legacy flags] [-o <file>]
dnspy-cli metadata <assembly> [-o <file>]
dnspy-cli search <assembly> <query> [--kind all|types|members|strings] [--case] [--regex] [--whole] [--limit N] [--json]
dnspy-cli analyze <assembly> <target> [--json]
dnspy-cli export <assembly> -o <directory> [--lang csharp|vb] [--sdk-project] [--no-sln]
    [--spaces N] [--threads N] [--option key=value] [legacy flags] [--no-resources]
dnspy-cli tokens <assembly> [--type <Namespace.Type>]
dnspy-cli mcp [options] [assembly-or-directory ...]
```

## Global options

- `--asm-path <directory>`: extra directory searched when resolving referenced assemblies
  (repeatable; available on all assembly commands except `mcp`). The assembly's own
  directory and the runtime directory are always searched.
- `-o`, `--output <path>`: write command output to a file (creates parent directories and
  prints `Wrote <full path>` on stdout).
- `-h`, `--help`: print usage. `--version`: print version.

## Decompiler options

- `-l`, `--lang <name>`: output language for `decompile` (and `--lang` for `export`).
  Accepts `csharp`/`cs`/`c#`, `vb`/`visual basic`/`visualbasic`/`vb.net`, `il`
  (decompile only), or the baseline dnSpy decompiler GUIDs for C#, Visual Basic or IL.
  Project export supports C# and Visual Basic; `-l il` is rejected.
- `--spaces N` (0-100): indent width in spaces for C#/Visual Basic output and exported
  project sources. `0` or the default uses tab indentation.
- `--threads N`: number of parallel worker threads for `export`; `<= 0` uses
  `Environment.ProcessorCount`.
- `--option key=value`: set any writable `DnSpy.Core.DecompilerPreferences` property.
  Key matching ignores case, hyphens and underscores (for example
  `--option SortMembers=true`, `--option HexadecimalNumbers=1`,
  `--option IndentationString="    "`). Invalid names/values are usage errors (exit 2).
- Legacy `dnSpy.Console` generated decompiler flags are accepted alongside `--option`
  for `decompile`, `il`, `export` and baseline-style invocations:
  - C#/VB: `--member-order <t/f/e/p/m order>` (for example `mpeft`),
    `--max-array-elems N`, `--max-string-length N`, and boolean flags
    `--anon-methods`, `--expr-trees`, `--yield`, `--async`, `--auto-props`,
    `--auto-events`, `--using-stmt`, `--foreach-stmt`, `--lock-stmt`,
    `--switch-string`, `--using-decl`, `--query-expr`, `--ambig-full-names`,
    `--full-names`, `--use-debug-syms`, `--obj-inits`, `--xml-doc`,
    `--remove-emtpy-ctors` (and `--remove-empty-ctors`), `--inc-dec`,
    `--make-assign-expr`, `--always-create-ex-var`, `--tokens`, `--sort-members`,
    `--show-all`, `--system-first`, `--sort-custom-attrs`, `--src-order`,
    `--field-initializers`, `--one-ca-per-line`, `--internal-modifier-type`,
    `--private-modifier-member`, `--remove-new-delegate-class`, `--hex`,
    `--emit-calli-as-invoke`, `--insert-parentheses-for-readability`.
    Every boolean also accepts `--no-<flag>` and `--dont-<flag>` to disable it.
  - IL: `--comments`, `--xml-doc`, `--tokens`, `--bytes`, `--sort-members`,
    `--pdb-info`, `--max-string-length N`, `--hex` (with `--no-`/`--dont-`).
  - Export applies the same preferences to C#/VB project sources; `--no-tokens` omits
    token/RVA comments from generated projects too.

## Exit codes and errors

- `0`: success.
- `1`: operation error (missing file, invalid target/token, regex error, export failure, or a
  decompiler result with `Error` set).
- `2`: usage error (unknown command/option, missing argument, conflicting options).

Errors go to stderr as `error: <message>`. Stack traces are hidden unless the environment
variable `DNSPY_DEBUG=1` is set. Output is UTF-8 without ANSI color codes.

## Target syntax

- `--type`: `Namespace.Type`, nested types as `Namespace.Outer+Inner` or `Namespace.Outer/Inner`,
  or a unique simple/display type name.
- `--method`: `Namespace.Type::Method`, `Namespace.Type::Method(ParamType, ...)` (parameter
  list as printed by `list --members`/`tokens`), or `Namespace.Type::0x06000001`.
- `--token`: decimal or `0x`-prefixed metadata token.
- `analyze` target: `Namespace.Type` or `Namespace.Type::Member` (with optional method
  signature; token after `::` is also accepted).

Ambiguous or unknown types and members fail with exit code 1 and list candidate names.

## JSON output (camelCase)

All JSON is indented, camelCase, UTF-8, and ends with a newline.

### `info --json`

```json
{
  "name": "DnSpy.SampleLibrary",
  "version": "1.0.0.0",
  "path": "/abs/path/DnSpy.SampleLibrary.dll",
  "moduleName": "DnSpy.SampleLibrary.dll",
  "assemblyFullName": "DnSpy.SampleLibrary, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
  "runtimeVersion": "v4.0.30319",
  "architecture": "I386",
  "moduleKind": "Dll",
  "mvid": "b7efd972-dc73-46ce-b4b4-6f8f5a29df79",
  "fileSize": 25600,
  "typeCount": 14,
  "methodCount": 84,
  "fieldCount": 95,
  "propertyCount": 9,
  "eventCount": 2,
  "referenceCount": 5,
  "resourceCount": 0,
  "hasStrongName": false,
  "hasDebugDirectory": true,
  "entryPoint": null,
  "targetFramework": ".NETCoreApp,Version=v11.0"
}
```

### `search --json`

Top level: `{ totalCount, elapsedMs, truncated, error, results }`. Each result has:
`{ assembly, kind, token, title, subtitle, detail }` where `token` is a `0x`-prefixed
8-digit hex string. On a regex error, `error` carries the message and the exit code is 1.

### `analyze --json`

Top level: `{ target, summary, elapsedMs, groups }`. Each group has
`{ title, count, items }`; each item has `{ kind, title, subtitle, token, assembly, isLocal }`
with `kind` camelCase (`caller`, `callee`, `fieldAccess`, `typeReference`, ...).

## MCP stdio server (`dnspy-cli mcp`)

`dnspy-cli mcp` options:

- `-q`, `--quiet`: suppress diagnostics on stderr (stdout always carries only JSON-RPC).
- `-V`, `--version`: print the MCP server version and exit.
- `-h`, `--help`: print MCP usage and exit.
- `--preload <path>` (or `--preload=<path>`, repeatable): preload an assembly, directory
  or glob into the workspace before serving.
- `--env NAME=VALUE` (or `--env=NAME=VALUE`, repeatable): set an environment variable for
  the server process.
- `--profile <dir>` (or `--profile=<dir>`): use an alternate CLI profile directory for
  extension settings.
- `<path>` positional arguments: preload assemblies/directories before serving (same as
  `--preload`).

`dnspy-cli mcp` starts the `DnSpy.Extension.Mcp` server over stdin/stdout. It speaks
newline-delimited JSON-RPC 2.0 (one JSON object per line, single-line responses); nothing except
protocol responses is written to stdout, diagnostics go to stderr. It exits with code `0` on EOF
or Ctrl+C. Usage is `dnspy-cli mcp [options] [assembly-or-directory ...]`; see the options list
above. `--asm-path` is not accepted by `mcp` (tools load files into the workspace through
`open_files` and do not use a resolver search-path flag).

Examples:

```sh
dnspy-cli mcp
dnspy-cli mcp --quiet --preload /tmp/DnSpy.SampleLibrary.dll
dnspy-cli mcp --env DNSPY_DEBUG=1 --profile /tmp/dnspy-profile /tmp/DnSpy.SampleLibrary.dll
```

Request lines:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"open_files","arguments":{"paths":["/tmp/DnSpy.SampleLibrary.dll"]}}}
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_assembly_info","arguments":{"assembly_name":"DnSpy.SampleLibrary"}}}
```

MCP client configuration:

```json
{
	"mcpServers": {
		"dnspy-next": {
			"command": "dnspy-cli",
			"args": ["mcp"]
		}
	}
}
```

### MCP tools

The server exposes 44 tools. Every tool result uses the MCP text content shape
`{ "content": [{ "type": "text", "text": "..." }], "isError": false }`; failures return
`isError: true` with text beginning `error:`. Existing tools keep their original names and
arguments; baseline-style tools use `assembly_name`/`type_full_name`/`method_name` and return JSON
(often paginated with `items`, `total_count`, `returned_count`, `nextCursor`).

Core loading/analysis/editing tools:

- `load_assembly` `{ path }` — load one assembly into the workspace.
- `list_assemblies` `{ name_filter? }` — list loaded assemblies and counts.
- `list_types` `{ assembly, namespace?, search?, kind?, include_nested?, base_type?, names_only?, page_size?, cursor? }` — list/filter/paginate types.
- `list_members` `{ assembly, type }` — list fields, properties, events and methods with tokens.
- `decompile_type` `{ assembly, type, language? }` — decompile a type to C#, Visual Basic or IL.
- `decompile_method` `{ assembly, type, method, language? }` — decompile a method overload to C#, Visual Basic or IL.
- `disassemble_method` `{ assembly, type, method }` — disassemble method IL.
- `decompile_assembly` `{ assembly, language?, maxChars? }` — decompile the module (capped at 200000 chars by default).
- `metadata` `{ assembly }` — metadata overview.
- `search` `{ assembly?, query, kind?, matchCase?, regex?, wholeWord?, limit? }` — search types, members and strings.
- `analyze` `{ assembly, target }` — callers, callees, field/type references and members.
- `find_strings` `{ assembly, query, matchCase?, regex?, wholeWord?, limit? }` — `ldstr` string search.
- `rename_symbol` `{ assembly, target, new_name, save_as? }` — rename a type/member/namespace through Core `AssemblyEditor`.
- `export_project` `{ assembly, directory, includeResources? }` — export a decompiled C# project.
- `assemble_il` `{ il, output, dll? }` — assemble IL with Microsoft ILAsm.

Baseline-style loading, inspection and code-generation tools:

- `open_files` `{ paths, recursive?, pattern? }` — load files and/or directories with counts and failures.
- `open_assembly` `{ path }` — single-assembly load alias.
- `get_assembly_info` `{ assembly_name, cursor?, page_size? }` — identity, modules, paginated namespaces, type counts.
- `get_type_info` `{ assembly_name, type_full_name, compact?, members_filter?, page_size?, cursor? }` — type metadata and members.
- `get_type_fields` `{ assembly_name, type_full_name, pattern, page_size?, cursor? }` — wildcard field listing with offset metadata.
- `get_type_property` `{ assembly_name, type_full_name, property_name }` — property metadata and accessors.
- `list_methods` `{ assembly_name, type_full_name, page_size?, cursor? }` — method tokens, signatures, parameters and flags.
- `decompile_by_token` `{ token, assembly_name?, language?, include_state_machine? }` — decompile method/type by token.
- `search_types` `{ query, assembly_name?, names_only?, page_size?, cursor? }` — type search across loaded assemblies.
- `search_members` `{ query, kinds?, assembly_name?, names_only?, page_size?, cursor? }` — member search by name.
- `find_unity_messages` `{ assembly_name, type_full_name?, page_size?, cursor? }` — Unity lifecycle message methods.
- `find_by_attribute` `{ attribute_name, targets?, assembly_name?, page_size?, cursor? }` — locate attributed types/members.
- `find_path_to_type` `{ assembly_name, from_type, to_type, max_depth? }` — property/field/generic-argument chain search.
- `generate_harmony_patch` `{ assembly_name, type_full_name, method_name, patch_type?, parameter_types?, method_token? }` — signature-correct HarmonyX patch class.
- `generate_bepinex_plugin` `{ plugin_name, plugin_guid, target_assembly, hooks? }` — BepInEx plugin shell with resolved patches.

Cross-reference and string/constant tools:

- `find_callers` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` — call sites across loaded assemblies.
- `find_callees` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` — deduplicated outgoing references of one method.
- `find_references` `{ target_kind, assembly_name?, type_full_name?, method_name?, parameter_types?, method_token?, field_name?, query?, page_size?, cursor? }` — IL references for method/field/type/string.
- `find_overrides` `{ direction?, assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` — overrides/implementations (`overridden_by`) or base virtuals (`overrides`).
- `search_string_literals` `{ query, assembly_name?, page_size?, cursor? }` — `ldstr` literal search.
- `list_string_constants` `{ assembly_name, type_full_name, method_name?, parameter_types?, method_token?, page_size?, cursor? }` — string literals in a type or method.
- `search_constants` `{ value, assembly_name?, page_size?, cursor? }` — numeric `ldc.*` constant search.

In-memory IL/rename editing tools:

- `get_method_il` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` — JSON IL body projection with round-trippable tagged operands.
- `patch_method_il` `{ assembly_name, type_full_name, method_name, edits, parameter_types?, method_token?, optimize_macros? }` — ordered `replace`/`insert`/`delete`/`set_init_locals` edits; snapshots first patch.
- `force_return` `{ assembly_name, type_full_name, method_name, value?, parameter_types?, method_token? }` — rewrite body to return a constant/default.
- `nop_method` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` — rewrite body to return default/no-op.
- `revert_method_il` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` — restore pre-first-patch body.
- `rename_symbol_by_token` `{ target_kind, token, new_name?, members?, assembly_name? }` — token-based metadata rename for types, methods, fields, enum members (including batch `enum_members`), properties, events, parameters and generic parameters.
- `save_assembly` `{ assembly_name, output_path? }` — atomically save the module; overwriting the original creates `<path>.<yyyyMMdd-HHmmss>.bak` first.

### MCP examples

```json
{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"find_overrides","arguments":{"assembly_name":"DnSpy.SampleLibrary","type_full_name":"DnSpy.SampleLibrary.ITaskRepository","method_name":"AddAsync"}}}
```

```json
{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"patch_method_il","arguments":{"assembly_name":"DnSpy.SampleLibrary","type_full_name":"DnSpy.SampleLibrary.TaskBoard","method_name":"Subscribe","edits":[{"op":"insert","index":0,"opcode":"nop"}]}}}
```

```json
{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"revert_method_il","arguments":{"assembly_name":"DnSpy.SampleLibrary","type_full_name":"DnSpy.SampleLibrary.TaskBoard","method_name":"Subscribe"}}}
```

```json
{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"rename_symbol_by_token","arguments":{"target_kind":"method","token":"0x06000012","new_name":"ClassifyRenamed","assembly_name":"DnSpy.SampleLibrary"}}}
```

### MCP transports and limitations

- `dnspy-cli mcp` uses the stdio transport (newline-delimited JSON-RPC 2.0) and does not open
  network listeners. The desktop app additionally hosts an in-app Streamable HTTP/SSE MCP server
  (with `/health`, session and SSE endpoints), controlled from Settings > Extensions > MCP; that
  host serves the live app workspace and is separate from the `dnspy-cli mcp` process.
- Edits live in the process workspace until `save_assembly`; method snapshots last for the process
  lifetime (one pre-first-patch snapshot per method).
- Renames only update references inside the target module and cannot be reverted (rename back).
- `patch_method_il` rejects `calli`/`InlineSig` operands; the CLR verifies patched IL only when the
  saved assembly is executed.
- `export_project` requires a new or empty directory; `assemble_il` needs the ILAsm package or
  `ILASM_PATH`.
