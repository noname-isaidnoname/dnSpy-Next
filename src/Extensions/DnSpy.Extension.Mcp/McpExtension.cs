using DnSpy.Extensions;

namespace DnSpy.Extension.Mcp;

/// <summary>
/// Native Model Context Protocol server extension. The actual stdio server is started from the CLI
/// with <c>dnspy-cli mcp</c>, which owns the console streams.
/// </summary>
public sealed class McpExtension : IMcpExtension
{
	public string Id => "DnSpy.Extension.MCP";
	public string Name => "MCP Server";
	public string Version => "1.0.0";
	public string Category => "AI Integration";
	public string Description => "Model Context Protocol (MCP) stdio server exposing dnSpy Next assembly analysis and editing tools to AI assistants.";

	public void Initialize(IExtensionHost host)
	{
		host.RegisterFeature(new ExtensionFeature(
			"mcp-stdio",
			"Stdio MCP server",
			"Run 'dnspy-cli mcp' to start the newline-delimited JSON-RPC 2.0 Model Context Protocol server over stdin/stdout.",
			"AI Integration"));
		host.RegisterFeature(new ExtensionFeature(
			"mcp-analysis-tools",
			"MCP analysis tools",
			"The server started by 'dnspy-cli mcp' exposes open_files, get_assembly_info, get_type_info, get_type_fields, get_type_property, list_methods, decompile_by_token, search_types, search_members, find_callers, find_callees, find_references, find_overrides, find_by_attribute, find_unity_messages, find_path_to_type, search_string_literals, list_string_constants, search_constants, generate_harmony_patch and generate_bepinex_plugin alongside load_assembly, list_assemblies, list_types, list_members, decompile_type, decompile_method, disassemble_method, decompile_assembly, metadata, search, analyze and find_strings.",
			"AI Integration"));
		host.RegisterFeature(new ExtensionFeature(
			"mcp-editing-tools",
			"MCP editing tools",
			"The server started by 'dnspy-cli mcp' exposes get_method_il, patch_method_il, force_return, nop_method, revert_method_il, rename_symbol_by_token, save_assembly, rename_symbol, export_project and assemble_il for editing assemblies and exporting decompiled projects.",
			"AI Integration"));
		host.Log("MCP extension ready: run 'dnspy-cli mcp' to serve analysis and editing tools over stdio.", ExtensionLogLevel.Info);
	}
}
