# dnSpy Next MCP Extension

Native Model Context Protocol (MCP) server for dnSpy Next. It speaks newline-delimited JSON-RPC 2.0
over stdin/stdout and exposes dnSpy Next's analysis and editing engine as MCP tools for AI
assistants. The tool surface covers the baseline dnSpy MCP extension's read/analysis tools and its
safe in-memory IL/rename editing tools, adapted to the native `DnSpy.Core` and AsmEditor services.

There are no external MCP SDK dependencies: the server uses `System.Text.Json` and the shared
`DnSpy.Core`, `DnSpy.Extensions.Abstractions` and `DnSpy.Extension.AsmEditor` projects.

## Usage

Start the stdio server with the CLI:

```sh
dnspy-cli mcp
```

The process prints nothing to stdout except JSON-RPC responses (no banner or status lines).
Diagnostics go to stderr. Stop it with EOF or Ctrl+C; it exits with code `0`.

Example MCP client configuration (using the built CLI DLL):

```json
{
	"mcpServers": {
		"dnspy-next": {
			"command": "dotnet",
			"args": [
				"/absolute/path/to/dnSpy/src/DnSpy.Cli/bin/Debug/net11.0/dnspy-cli.dll",
				"mcp"
			]
		}
	}
}
```

If `dnspy-cli` is on your `PATH`, the command can simply be `"command": "dnspy-cli"` with
`"args": ["mcp"]`.

## Protocol

- Transport: newline-delimited JSON-RPC 2.0 on stdin/stdout (one JSON object per line, blank lines
  are ignored, responses are single-line JSON).
- Supported methods: `initialize`, `notifications/*` (ignored, no response), `ping`,
  `tools/list`, `tools/call`, `resources/list`, `resources/read`, `resources/templates/list`.
- Supported protocol versions (newest first): `2025-06-18`, `2025-03-26`, `2024-11-05`.
  `initialize` echoes the client's `params.protocolVersion` when it is one of these, otherwise
  negotiates down to `2025-06-18`.
- Notifications (requests without an `id`) never receive a response.
- Errors: `-32700` parse error, `-32600` invalid request, `-32601` unknown method, `-32602` invalid
  params, `-32603` internal error. Unknown tools and tool failures are returned as tool results
  with `"isError": true` and text starting with `error:`.
- Server info is `{ "name": "dnSpy Next MCP", "version": "<app version>" }` and `capabilities`
  advertises `tools: { listChanged: false }` and `resources: {}`.
- `dnspy-cli mcp` options: `-q`/`--quiet` (suppress stderr diagnostics), `-V`/`--version`,
  `-h`/`--help`, `--preload <path>` (repeatable, also `--preload=<path>`),
  `--env NAME=VALUE` (repeatable, also `--env=NAME=VALUE`), `--profile <dir>` (also
  `--profile=<dir>`) and positional assembly/directory/glob paths preloaded before serving.
  `--asm-path` is not accepted by `mcp`.

### In-app HTTP/SSE host

The desktop app can run the same 44 tools and six BepInEx resources on a loopback-only HTTP
server configured from the top-level Settings > MCP Server page (Enable Server, Host default
`localhost`, Port default `3000`; occupied ports fall forward across 20 candidates).

| Transport | Endpoints |
| --- | --- |
| Streamable HTTP | `POST`/`GET`/`DELETE` on `/` or `/mcp`; session in `Mcp-Session-Id` (or `?sessionId=`), notifications return `202 Accepted`, `DELETE` returns `404` for unknown sessions |
| Legacy SSE | `GET /sse` streams `event: endpoint` with `/message?sessionId=<id>`, then `POST /message?sessionId=<id>` accepts JSON-RPC |
| Plain JSON-RPC | `POST /` without `text/event-stream` in `Accept`; `GET /` without SSE `Accept` returns status JSON |
| Status | `GET /health` returns `{\"status\":\"ok\", ...}`; `GET /status` includes protocol versions and endpoint metadata |

The HTTP host binds loopback addresses only (unknown host names map to `127.0.0.1`), serves the
live app workspace, and has its own session map separate from any `dnspy-cli mcp` process.

Example `initialize` request:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}
```

Response:

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2024-11-05","capabilities":{"tools":{"listChanged":false},"resources":{}},"serverInfo":{"name":"dnSpy Next MCP","version":"<product-version>"}}}
```

Example `tools/list`:

```json
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
```

Example `tools/call`:

```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"load_assembly","arguments":{"path":"/tmp/DnSpy.SampleLibrary.dll"}}}
```

```json
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"decompile_type","arguments":{"assembly":"DnSpy.SampleLibrary","type":"DnSpy.SampleLibrary.TaskBoard"}}}
```

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"find_callers","arguments":{"assembly_name":"DnSpy.SampleLibrary","type_full_name":"DnSpy.SampleLibrary.WorkItem","method_name":"IsOverdue","page_size":50}}}
```

```json
{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"force_return","arguments":{"assembly_name":"DnSpy.SampleLibrary","type_full_name":"DnSpy.SampleLibrary.WorkItem","method_name":"IsOverdue","value":true}}}
```

```json
{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"save_assembly","arguments":{"assembly_name":"DnSpy.SampleLibrary","output_path":"/tmp/patched/DnSpy.SampleLibrary.dll"}}}
```

Tool success response shape:

```json
{"jsonrpc":"2.0","id":4,"result":{"content":[{"type":"text","text":"..."}],"isError":false}}
```

Tool failure response shape:

```json
{"jsonrpc":"2.0","id":5,"result":{"content":[{"type":"text","text":"error: ..."}],"isError":true}}
```

## Tools

Every tool that accepts `assembly` also accepts `assembly_name` where applicable; tools modeled on
the baseline MCP extension use `assembly_name`, `type_full_name` and `method_name`. An assembly can
be addressed by loaded short name, file name, or path; unknown existing paths are loaded on demand.
Type targets accept `Namespace.Type`, nested names with `+`, `/` or `.`, a unique simple type name,
or a type metadata token. Member targets accept `Name`, a `Name(ParamType, ...)` signature, `Type::Name`,
or a metadata token; member tokens passed after `Type::` (or as `method_token` alongside `type`) must
belong to that declaring type and the requested member kind, otherwise the tool returns an error.
Paginated JSON tools return `{ items, total_count, returned_count }` and a
`nextCursor` when more rows exist; pass it back as `cursor` (default page size 10, `page_size` up to
1000).

### Core loading and assembly inspection (existing tools)

| Tool | Description |
| --- | --- |
| `load_assembly` `{ path }` | Load an assembly into the workspace and return a summary line. |
| `list_assemblies` `{ name_filter? }` | List loaded assemblies with name, path and type/method counts; optional substring or `*` wildcard filter. |
| `list_types` `{ assembly, namespace?, search?, kind?, include_nested?, base_type?, names_only?, page_size?, cursor? }` | List types with `[kind/accessibility]`; namespace matches exactly or as a parent prefix; supports kind/base-type filters, compact mode and pagination. |
| `list_members` `{ assembly, type }` | List fields, properties, events and methods with metadata tokens. |
| `decompile_type` `{ assembly, type, language? }` | Decompile a type to C# (default), Visual Basic or IL. |
| `decompile_method` `{ assembly, type, method, language? }` | Decompile a matching method overload to C# (default), Visual Basic or IL; the matched signature is reported in a header comment. Accepts `assembly_name`, `type_full_name`, `method_name`, `method_token` and `parameter_types` aliases as well. |
| `disassemble_method` `{ assembly, type, method }` | Disassemble a method to IL. |
| `decompile_assembly` `{ assembly, language?, maxChars? }` | Decompile the whole module to C# (default), Visual Basic or IL; output is capped at 200000 chars by default with a truncation note. |
| `metadata` `{ assembly }` | Return the `MetadataService.FormatAssembly` metadata view. |
| `search` `{ assembly?, query, kind?, matchCase?, regex?, wholeWord?, limit? }` | Search types/members/strings grouped with kind, token and subtitle. `kind` is `all`, `types`, `members` or `strings`. |
| `analyze` `{ assembly, target }` | Analyze `Type` or `Type::Member`: callers, callees, field accesses, type references, hierarchy and members with tokens. |
| `find_strings` `{ assembly, query, matchCase?, regex?, wholeWord?, limit? }` | Find string literals with owner method, metadata token, IL offset and user string token. |
| `rename_symbol` `{ assembly, target, new_name, save_as? }` | Rename a type, member or namespace through `AssemblyEditor.Rename`; optionally write the edited assembly with `SaveAs`. Without `save_as` the change stays in memory. |
| `export_project` `{ assembly, directory, includeResources?, language? }` | Export a decompiled C# or Visual Basic project with `ProjectExporter.Export` (`language`: `csharp` or `vb`, default `csharp`); returns file count, project file and errors. The directory must be new or empty. |
| `assemble_il` `{ il, output, dll? }` | Assemble IL text into a PE assembly through the AsmEditor extension's Microsoft ILAsm service. |

### Baseline-style loading and inspection tools

| Tool | Description |
| --- | --- |
| `open_files` `{ paths, recursive?, pattern? }` | Load file and/or directory paths matching a glob pattern; returns `loaded_count`, `already_loaded_count`, `failed_count`, `loaded` and `failed`. |
| `open_assembly` `{ path }` | Convenience alias that loads one assembly and returns the `load_assembly` summary. |
| `get_assembly_info` `{ assembly_name, cursor?, page_size? }` | Detailed assembly identity, modules, paginated namespaces and type counts as JSON. |
| `get_type_info` `{ assembly_name, type_full_name, compact?, members_filter?, page_size?, cursor? }` | Type token, flags, base type, interfaces, generic parameters, fields, properties, events and paginated methods as JSON. |
| `get_type_fields` `{ assembly_name, type_full_name, pattern, page_size?, cursor? }` | Fields matching a `*` wildcard pattern with flags, tokens and optional field-layout/IL2CPP offset metadata. |
| `get_type_property` `{ assembly_name, type_full_name, property_name }` | Property details including getter/setter metadata and custom attributes. |
| `list_methods` `{ assembly_name, type_full_name, page_size?, cursor? }` | Paginated methods with method, parameter and generic-parameter tokens, parameter types and body flags. |
| `decompile_by_token` `{ token, assembly_name?, language?, include_state_machine? }` | Decompile a method or type by metadata token; supports C#/Visual Basic/IL and C# async/iterator state-machine rescue. |
| `search_types` `{ query, assembly_name?, names_only?, page_size?, cursor? }` | Search types by substring or `*` wildcard against FullName across loaded assemblies. |
| `search_members` `{ query, kinds?, assembly_name?, names_only?, page_size?, cursor? }` | Search methods, fields, properties and events by name; `kinds` filters `method`, `field`, `property`, `event`. |
| `find_unity_messages` `{ assembly_name, type_full_name?, page_size?, cursor? }` | List Unity lifecycle/message methods (Awake, Start, Update, OnTriggerEnter, ...) on a type or across an assembly. |
| `find_by_attribute` `{ attribute_name, targets?, assembly_name?, page_size?, cursor? }` | Find types/members decorated with an attribute matching substring or `*` wildcard against short/FullName. |
| `find_path_to_type` `{ assembly_name, from_type, to_type, max_depth? }` | Breadth-first property/field/generic-argument chain search between two types; returns JSON paths or a no-path message. |
| `generate_harmony_patch` `{ assembly_name, type_full_name, method_name, patch_type?, parameter_types?, method_token? }` | Generate a compile-ready HarmonyX postfix, prefix or transpiler class with signature-correct injected parameters. |
| `generate_bepinex_plugin` `{ plugin_name, plugin_guid, target_assembly, hooks? }` | Generate a BepInEx plugin shell with Harmony wiring and one signature-correct patch class per hook. |

### Cross-reference and string/constant analysis tools

| Tool | Description |
| --- | --- |
| `find_callers` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` | Find every method that calls the target method (`call`/`callvirt`/`newobj`/`ldftn`/`ldvirtftn`) across loaded assemblies. |
| `find_callees` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` | List methods, fields and types referenced by one method, deduplicated with opcodes, occurrence count and first IL index. |
| `find_references` `{ target_kind, assembly_name?, type_full_name?, method_name?, parameter_types?, method_token?, field_name?, query?, page_size?, cursor? }` | Find IL reference sites for `method`, `field`, `type` or `string` targets across loaded assemblies. |
| `find_overrides` `{ direction?, assembly_name, type_full_name, method_name, parameter_types?, method_token?, page_size?, cursor? }` | List `overridden_by` implementations/subclasses (default) or base-class virtuals a method `overrides`. |
| `search_string_literals` `{ query, assembly_name?, page_size?, cursor? }` | Find `ldstr` string literals with owner type/method/token, signature, IL index and offset. |
| `list_string_constants` `{ assembly_name, type_full_name, method_name?, parameter_types?, method_token?, page_size?, cursor? }` | List string literals in a type (including nested types) or one method. |
| `search_constants` `{ value, assembly_name?, page_size?, cursor? }` | Find numeric constants loaded by `ldc.i4*`/`ldc.i8`/`ldc.r4`/`ldc.r8`; integer queries match integers, decimal-point queries match floats. |

### In-memory IL and metadata editing tools

| Tool | Description |
| --- | --- |
| `get_method_il` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` | Return JSON IL projection: instructions with tagged operands (`int:`, `str:"..."`, `method:`, `field:`, `type:`, `token:`, `label:`, `switch:`, `local:`, `arg:`), locals, exception handlers, flags and `has_pending_patch`. |
| `patch_method_il` `{ assembly_name, type_full_name, method_name, edits, parameter_types?, method_token?, optimize_macros? }` | Apply ordered `replace`, `insert`, `delete` and `set_init_locals` edits against pre-batch indices. Snapshots the original body on first edit; changes stay in memory until `save_assembly`. |
| `force_return` `{ assembly_name, type_full_name, method_name, value?, parameter_types?, method_token? }` | Rewrite a method to load a constant (`true`/`false`, number, `null`, `default`) and return; void methods become a no-op; structs support default initialization. Shares snapshots with `revert_method_il`. |
| `nop_method` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` | Rewrite a method to return default (void becomes a single `ret`). Shares snapshots with `revert_method_il`. |
| `revert_method_il` `{ assembly_name, type_full_name, method_name, parameter_types?, method_token? }` | Restore the body captured before the first patch/rewrite of that method; errors when no snapshot is pending. |
| `rename_symbol_by_token` `{ target_kind, token, new_name?, members?, assembly_name? }` | Metadata rename by token for type/class/enum/interface/struct/delegate, method, field, enum_member, enum_members, property, event, parameter and generic_parameter; same-module matching TypeRef/MemberRef rows where applicable are updated. |
| `save_assembly` `{ assembly_name, output_path? }` | Write the current module through `AssemblyEditor.SaveAs` atomically. Saving to `output_path` adopts that path as the live assembly path (matching Save As); a later call without `output_path` overwrites the current path and creates a timestamped backup `<path>.<yyyyMMdd-HHmmss>.bak` first. |

## Resources

`resources/list` returns the six embedded BepInEx v6 documentation resources
(`bepinex://docs/plugin-structure`, `bepinex://docs/harmony-patching`,
`bepinex://docs/configuration`, `bepinex://docs/common-scenarios`,
`bepinex://docs/il2cpp-guide`, `bepinex://docs/mono-vs-il2cpp`), each as `text/markdown`.
`resources/read` accepts `{ "uri": "<bepinex://...>" }` and returns
`{ "contents": [{ "uri", "mimeType": "text/markdown", "text" }] }`; unknown URIs return
`-32602`. `resources/templates/list` returns an empty `resourceTemplates` array. Prompts and
sampling are not implemented.

## Editing workflow example

1. `load_assembly` or `open_files` loads a temp copy of the target DLL.
2. `get_method_il` / `list_methods` reads the method token and current IL.
3. `patch_method_il`, `force_return` or `nop_method` edits the in-memory module; the first edit
   snapshots the original method body.
4. `save_assembly` writes an output path or overwrites the original with a backup.
5. `revert_method_il` restores the in-memory body before the first patch; save again to persist
   the restored state.

Edits call `LoadedAssembly.ReplaceEditedModule` with a serialized `PreserveAll` snapshot, so
decompilation, IL disassembly, analysis and a fresh load of the saved file all observe the edit.

## Limitations

- One workspace per `dnspy-cli mcp` process; without saving, edits live only in memory. Multiple
  clients share the same workspace state.
- The CLI starts a stdio JSON-RPC server; the desktop app also provides an optional loopback-only
  HTTP/SSE host configured under Settings > MCP Server. Tools and the six BepInEx documentation
  resources are implemented; prompts and sampling are not.
- Method IL snapshots are kept for the lifetime of the server process (one snapshot per method per
  loaded assembly). Reverting restores the last pre-first-patch body; there is no per-edit redo stack.
- `rename_symbol_by_token` has no revert (rename back to undo) and only rewrites references inside
  the target module; other loaded assemblies that reference the old name are not updated.
- `patch_method_il` supports the baseline operand grammar but rejects `calli`/`InlineSig` operands.
  Invalid IL that still assembles/writes is not verified by the CLR until executed.
- `find_path_to_type` follows property/field types, including generic type arguments; it does not
  walk method parameters/returns.
- `find_unity_messages` uses a curated list of Unity lifecycle/message method names and does not
  inspect Unity engine metadata to prove a type derives from `MonoBehaviour`.
- `find_by_attribute` finds real custom attributes; pseudo-attributes compiled to metadata flags
  (`[Serializable]`, `[DllImport]`, `[StructLayout]`, ...) are not returned.
- `decompile_assembly` caps output at 200000 characters unless `maxChars` is raised.
- `export_project` requires a non-existent or empty directory and will not overwrite an existing
  project.
- `assemble_il` depends on the AsmEditor extension project and the platform-matching
  `runtime.<rid>.Microsoft.NETCore.ILAsm` package (`linux-x64`/`win-x64`, `linux-arm64`/`win-arm64`)
  or `ILASM_PATH`.
- Prompts and sampling are not implemented.
