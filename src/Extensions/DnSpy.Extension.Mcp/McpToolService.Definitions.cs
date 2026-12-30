using System.Text.Json.Nodes;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private static List<McpToolDefinition> CreateAdditionalDefinitions() =>
	[
		new("open_files",
			"Load .NET assemblies/modules from disk into the workspace. Each path may be a file or a directory (all files matching pattern, optionally recursive). Returns loaded_count, already_loaded_count, failed_count, loaded and failed lists.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"paths": { "type": "array", "items": { "type": "string" }, "description": "File and/or directory paths to load." },
				"recursive": { "type": "boolean", "description": "For directory entries, also descend into subdirectories; defaults to false." },
				"pattern": { "type": "string", "description": "Glob applied to directory entries; defaults to '*.dll'." }
			  },
			  "required": ["paths"]
			}
			""")),
		new("open_assembly",
			"Load a single .NET assembly file into the workspace (convenience alias of load_assembly).",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"path": { "type": "string", "description": "Path to the assembly (.dll or .exe) to load." }
			  },
			  "required": ["path"]
			}
			""")),
		new("get_assembly_info",
			"Get detailed JSON information about a loaded assembly: identity, modules, paginated namespaces, type counts.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"cursor": { "type": "string", "description": "Optional pagination cursor for namespaces." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size for the first request; default 10, max 1000." }
			  },
			  "required": ["assembly_name"]
			}
			""")),
		new("get_type_info",
			"Get detailed JSON information about a type: token, flags, base type, interfaces, generic parameters, fields, properties, events and paginated methods.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the type including namespace (nested separators ., + or / accepted)." },
				"compact": { "type": "boolean", "description": "Return compact member rows without flags/parameters; defaults to false." },
				"members_filter": { "type": "string", "description": "Optional name substring or '*' wildcard filter for members." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size for methods on the first request; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor for methods." }
			  },
			  "required": ["assembly_name", "type_full_name"]
			}
			""")),
		new("get_type_fields",
			"Get fields from a type matching a name pattern (supports '*' wildcards), with metadata tokens, flags and optional field-layout/IL2CPP offset info.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the type." },
				"pattern": { "type": "string", "description": "Field name pattern (supports '*' wildcard)." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size for the first request; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name", "pattern"]
			}
			""")),
		new("get_type_property",
			"Get detailed JSON information about a specific property of a type, including getter/setter metadata and custom attributes.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the type." },
				"property_name": { "type": "string", "description": "Name of the property." }
			  },
			  "required": ["assembly_name", "type_full_name", "property_name"]
			}
			""")),
		new("list_methods",
			"List methods of a type with unambiguous metadata tokens (method, parameter and generic-parameter tokens), signatures and parameter types. Paginated (default page size 10).",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Fully qualified type name." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size for the first request; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name"]
			}
			""")),
		new("decompile_by_token",
			"Decompile a method or type to C# (or IL) by metadata token alone. Pass assembly_name to disambiguate tokens across modules.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"token": { "type": ["integer", "string"], "description": "Metadata token as decimal uint or 0x-prefixed hex string." },
				"assembly_name": { "type": "string", "description": "Optional module the token belongs to." },
				"language": { "type": "string", "enum": ["csharp", "vb", "il"], "description": "Output language; defaults to csharp." },
				"include_state_machine": { "type": "boolean", "description": "For async/iterator methods, append raw MoveNext body when await/yield could not be reconstructed; defaults to true." }
			  },
			  "required": ["token"]
			}
			""")),
		new("search_types",
			"Search for types by name across all loaded assemblies (or one assembly). Without '*' performs case-insensitive substring matching; with '*' anchors a wildcard pattern to FullName. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"query": { "type": "string", "description": "Type name query (substring, or '*' wildcard over FullName)." },
				"assembly_name": { "type": "string", "description": "Optional assembly scope." },
				"names_only": { "type": "boolean", "description": "Return a flat list of FullName strings; defaults to false." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["query"]
			}
			""")),
		new("search_members",
			"Search for methods, fields, properties and events by member name across loaded assemblies (or one assembly). Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"query": { "type": "string", "description": "Member name substring or '*' wildcard anchored to the member name." },
				"kinds": { "type": "array", "items": { "type": "string", "enum": ["method", "field", "property", "event"] }, "description": "Optional member kinds to include; defaults to all." },
				"assembly_name": { "type": "string", "description": "Optional assembly scope." },
				"names_only": { "type": "boolean", "description": "Return a flat list of signature strings; defaults to false." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["query"]
			}
			""")),
		new("find_callers",
			"Find every method that calls the target method (call/callvirt/newobj/ldftn/ldvirtftn) across all loaded assemblies. Returns caller type/method/token/signature, opcode, reference and IL position. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly declaring the target method." },
				"type_full_name": { "type": "string", "description": "Full name of the type declaring the target method." },
				"method_name": { "type": "string", "description": "Name of the target method." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional fully-qualified parameter type names to disambiguate overloads." },
				"method_token": { "type": ["integer", "string"], "description": "Optional target method metadata token; takes precedence over parameter_types." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("find_callees",
			"List what a single method uses: referenced methods, fields and types, deduplicated per referenced member with opcodes, occurrence count and first IL index. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly declaring the method." },
				"type_full_name": { "type": "string", "description": "Full name of the type declaring the method." },
				"method_name": { "type": "string", "description": "Name of the method to analyze." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("find_references",
			"Find every IL site that references a target (method, field, type or string literal) across all loaded assemblies. target_kind selects the target type and which identity fields are required. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"target_kind": { "type": "string", "enum": ["method", "field", "type", "string"], "description": "What to look for: method | field | type | string." },
				"assembly_name": { "type": "string", "description": "Assembly declaring the target (required for method/field/type)." },
				"type_full_name": { "type": "string", "description": "Full name of the target type or the type declaring a target member." },
				"method_name": { "type": "string", "description": "Target method name (target_kind=method)." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional overload disambiguation for methods." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." },
				"field_name": { "type": "string", "description": "Target field name (target_kind=field)." },
				"query": { "type": "string", "description": "String to match (target_kind=string), substring or '*' wildcard literal." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["target_kind"]
			}
			""")),
		new("find_overrides",
			"Find overrides/implementations of a virtual or interface method across all loaded assemblies. direction='overridden_by' (default) lists subclasses/implementations; direction='overrides' lists base-class virtuals overridden by the target. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"direction": { "type": "string", "enum": ["overridden_by", "overrides"], "description": "overridden_by (default) or overrides." },
				"assembly_name": { "type": "string", "description": "Assembly declaring the target method." },
				"type_full_name": { "type": "string", "description": "Full name of the type declaring the target method." },
				"method_name": { "type": "string", "description": "Name of the target method." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("find_by_attribute",
			"Find types and/or members decorated with a given custom attribute across loaded assemblies (or one). attribute_name matches Attribute short name or FullName case-insensitively (substring or '*' wildcard). Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"attribute_name": { "type": "string", "description": "Attribute name substring or '*' wildcard, e.g. 'AsyncStateMachine', 'CompilerGenerated'." },
				"targets": { "type": "array", "items": { "type": "string", "enum": ["type", "method", "field", "property", "event"] }, "description": "Optional declaration kinds to scan; defaults to all." },
				"assembly_name": { "type": "string", "description": "Optional assembly scope." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["attribute_name"]
			}
			""")),
		new("find_unity_messages",
			"List Unity lifecycle/message methods (Awake, Start, Update, OnTriggerEnter, ...) declared on one type or across an assembly. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Name of the assembly." },
				"type_full_name": { "type": "string", "description": "Optional single type to inspect; omit to sweep the assembly." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name"]
			}
			""")),
		new("find_path_to_type",
			"Find property/field chains connecting two types in an assembly (breadth-first, bounded by max_depth; default 5).",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly name, file name or path." },
				"from_type": { "type": "string", "description": "Starting type full name (or unique alias)." },
				"to_type": { "type": "string", "description": "Target type full name or partial name." },
				"max_depth": { "type": "integer", "minimum": 0, "description": "Maximum search depth; default 5." }
			  },
			  "required": ["assembly_name", "from_type", "to_type"]
			}
			""")),
		new("search_string_literals",
			"Find every method that emits a matching string literal (ldstr) across loaded assemblies (or one). Query is a case-insensitive substring, or '*' wildcard anchored to the whole literal. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"query": { "type": "string", "description": "String literal query (substring or '*' wildcard)." },
				"assembly_name": { "type": "string", "description": "Optional assembly scope." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["query"]
			}
			""")),
		new("list_string_constants",
			"List all string literals (ldstr) in a type (including nested types), or in a single method when method_name/method_token is supplied. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the type." },
				"method_name": { "type": "string", "description": "Optional method name to restrict to a single method." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["assembly_name", "type_full_name"]
			}
			""")),
		new("search_constants",
			"Find where a numeric constant is loaded in code (ldc.i4*, ldc.i8, ldc.r4, ldc.r8). Integer queries match integer constants; queries with a decimal point match floating-point constants. Paginated.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"value": { "description": "The numeric constant to find (number, or numeric string)." },
				"assembly_name": { "type": "string", "description": "Optional assembly scope." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size; default 10, max 1000." },
				"cursor": { "type": "string", "description": "Optional pagination cursor." }
			  },
			  "required": ["value"]
			}
			""")),
		new("generate_harmony_patch",
			"Generate a compile-ready HarmonyX patch class for a real method with signature-correct injected parameters (__instance, ref __result, original parameters). patch_type is postfix (default), prefix or transpiler.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly declaring the method." },
				"type_full_name": { "type": "string", "description": "Full name of the type declaring the method." },
				"method_name": { "type": "string", "description": "Name of the method to patch." },
				"patch_type": { "type": "string", "enum": ["postfix", "prefix", "transpiler"], "description": "Patch kind; defaults to postfix." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("generate_bepinex_plugin",
			"Generate a complete BepInEx plugin shell with Harmony.PatchAll wiring plus a signature-correct HarmonyPatch class per resolved hook.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"plugin_name": { "type": "string", "description": "Name of the plugin." },
				"plugin_guid": { "type": "string", "description": "GUID for the plugin." },
				"target_assembly": { "type": "string", "description": "Loaded assembly whose methods the hooks target." },
				"hooks": {
				  "type": "array",
				  "description": "Optional methods to hook.",
				  "items": {
					"type": "object",
					"properties": {
					  "type_name": { "type": "string", "description": "Full name of the declaring type." },
					  "method_name": { "type": "string", "description": "Method to hook." },
					  "patch_type": { "type": "string", "enum": ["postfix", "prefix", "transpiler"], "description": "Patch kind; defaults to postfix." }
					}
				  }
				}
			  },
			  "required": ["plugin_name", "plugin_guid", "target_assembly"]
			}
			""")),
		new("get_method_il",
			"Return the IL body of a method as JSON: instructions (index, offset, opcode, tagged operand), locals, exception handlers and body flags. Operands round-trip with patch_method_il. For overloads pass parameter_types or method_token.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the declaring type." },
				"method_name": { "type": "string", "description": "Method name." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token; takes precedence over parameter_types." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("patch_method_il",
			"Apply ordered IL edits to a method body in memory. Ops: {op:'replace',index,opcode,operand}, {op:'insert',index,opcode,operand} (insert before index), {op:'delete',index}, {op:'set_init_locals',value}. Indices refer to the body before the whole batch. Call save_assembly to persist; first patch is snapshotted for revert_method_il.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the declaring type." },
				"method_name": { "type": "string", "description": "Method name." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." },
				"edits": {
				  "type": "array",
				  "items": {
					"type": "object",
					"properties": {
					  "op": { "type": "string", "enum": ["replace", "insert", "delete", "set_init_locals"], "description": "Edit operation." },
					  "index": { "type": "integer", "description": "Instruction index for replace/insert/delete." },
					  "opcode": { "type": "string", "description": "dnlib opcode name for replace/insert." },
					  "operand": { "type": "string", "description": "Tagged operand matching get_method_il output (e.g. int:1, str:\"x\", label:3)." },
					  "value": { "type": "boolean", "description": "Value for set_init_locals." }
					},
					"required": ["op"]
				  },
				  "description": "Ordered edit operations."
				},
				"optimize_macros": { "type": "boolean", "description": "Call body OptimizeMacros after edits; defaults to false." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name", "edits"]
			}
			""")),
		new("force_return",
			"Rewrite a method to immediately return a value (true/false, number, null, or 'default'; omit for default). Void methods become a no-op. Shares snapshots with patch_method_il/revert_method_il; call save_assembly to persist.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly declaring the method." },
				"type_full_name": { "type": "string", "description": "Full name of the declaring type." },
				"method_name": { "type": "string", "description": "Method to rewrite." },
				"value": { "description": "Value to return: boolean, number, null, or string 'default'. Omit for the return type's default." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("nop_method",
			"Empty out a method so it does nothing: void becomes 'ret', value-returning returns default. Shares snapshots with patch_method_il/revert_method_il; call save_assembly to persist.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly declaring the method." },
				"type_full_name": { "type": "string", "description": "Full name of the declaring type." },
				"method_name": { "type": "string", "description": "Method to empty out." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("revert_method_il",
			"Restore the method body captured before the first patch_method_il/force_return/nop_method on that method. Fails when no pending snapshot exists. Call save_assembly to persist the reverted state.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Assembly name, file name or path." },
				"type_full_name": { "type": "string", "description": "Full name of the declaring type." },
				"method_name": { "type": "string", "description": "Method name." },
				"parameter_types": { "type": "array", "items": { "type": "string" }, "description": "Optional parameter type names for overload disambiguation." },
				"method_token": { "type": ["integer", "string"], "description": "Optional method metadata token." }
			  },
			  "required": ["assembly_name", "type_full_name", "method_name"]
			}
			""")),
		new("save_assembly",
			"Write the (possibly patched) module of a loaded assembly to disk. When output_path is omitted the original file is overwritten after a timestamped backup (<path>.<yyyyMMdd-HHmmss>.bak) is created. Writes are atomic via SaveAs.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly_name": { "type": "string", "description": "Name or path of the loaded assembly to save." },
				"output_path": { "type": "string", "description": "Optional target file path. If absent, overwrite original with a timestamped backup." }
			  },
			  "required": ["assembly_name"]
			}
			""")),
		new("rename_symbol_by_token",
			"Unified metadata rename by metadata token. target_kind selects type/class/enum/interface/struct/delegate, method, field, enum_member, enum_members, property, event, parameter, or generic_parameter. Singular targets require new_name; enum_members requires a complete value-mapped members array. Call save_assembly afterwards to persist.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"target_kind": { "type": "string", "enum": ["type", "class", "enum", "interface", "struct", "delegate", "method", "field", "enum_member", "enum_members", "property", "event", "parameter", "generic_parameter"], "description": "Metadata symbol kind." },
				"token": { "type": ["integer", "string"], "description": "Matching metadata token: decimal uint or 0x-prefixed hex string." },
				"new_name": { "type": "string", "description": "Required for singular target kinds; new simple metadata name." },
				"members": {
				  "type": "array",
				  "description": "Required only for target_kind=enum_members: complete desired enum mapping by existing numeric value.",
				  "items": {
					"type": "object",
					"properties": {
					  "name": { "type": "string", "description": "New member name." },
					  "value": { "type": ["integer", "string"], "description": "Existing enum numeric value." }
					},
					"required": ["name", "value"]
				  }
				},
				"assembly_name": { "type": "string", "description": "Optional but recommended assembly/module the token belongs to." }
			  },
			  "required": ["target_kind", "token"]
			}
			""")),
	];
}
