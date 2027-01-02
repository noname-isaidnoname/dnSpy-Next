using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.Extension.Mcp;

/// <summary>
/// Native Model Context Protocol server extension. The stdio server runs via <c>dnspy-cli mcp</c>;
/// the in-app HTTP transport (InAppMcpHost) is attached by the desktop app through <see cref="AttachTransport"/>.
/// </summary>
public sealed class McpExtension : IMcpExtension
{
	private readonly object _lock = new();
	private Func<CancellationToken, Task>? _startTransport;
	private Func<Task>? _stopTransport;
	private bool _isRunning;
	private string? _endpoint;

	public string Id => "DnSpy.Extension.MCP";
	public string Name => "MCP Server";
	public string Version => ProductInfo.Version;
	public string Category => "AI Integration";
	public string Description => "Model Context Protocol (MCP) server exposing dnSpy Next assembly analysis and editing tools to AI assistants over stdio and localhost HTTP.";

	public bool IsRunning { get { lock (_lock) return _isRunning; } }
	public string? Endpoint { get { lock (_lock) return _endpoint; } }

	public event EventHandler<string>? LogReceived;

	public void AttachTransport(Func<CancellationToken, Task>? start, Func<Task>? stop, Func<string?>? endpoint = null)
	{
		lock (_lock)
		{
			_startTransport = start;
			_stopTransport = stop;
		}
		_endpoint = endpoint?.Invoke();
	}

	internal void SetState(bool running, string? endpoint)
	{
		lock (_lock)
		{
			_isRunning = running;
			_endpoint = endpoint;
		}
	}

	internal void RaiseLog(string message)
	{
		LogReceived?.Invoke(this, message);
	}

	public async Task StartAsync(CancellationToken cancellationToken = default)
	{
		Func<CancellationToken, Task>? start;
		lock (_lock) start = _startTransport;
		if (start is not null)
		{
			await start(cancellationToken).ConfigureAwait(false);
			SetState(true, _endpoint);
		}
	}

	public async Task StopAsync()
	{
		Func<Task>? stop;
		lock (_lock) stop = _stopTransport;
		if (stop is not null)
			await stop().ConfigureAwait(false);
		SetState(false, null);
	}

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
			"The server exposes open_files, get_assembly_info, get_type_info, get_type_fields, get_type_property, list_methods, decompile_by_token, search_types, search_members, find_callers, find_callees, find_references, find_overrides, find_by_attribute, find_unity_messages, find_path_to_type, search_string_literals, list_string_constants, search_constants, generate_harmony_patch and generate_bepinex_plugin alongside load_assembly, list_assemblies, list_types, list_members, decompile_type, decompile_method, disassemble_method, decompile_assembly, metadata, search, analyze and find_strings plus BepInEx documentation resources.",
			"AI Integration"));
		host.RegisterFeature(new ExtensionFeature(
			"mcp-editing-tools",
			"MCP editing tools",
			"The server exposes get_method_il, patch_method_il, force_return, nop_method, revert_method_il, rename_symbol_by_token, save_assembly, rename_symbol, export_project and assemble_il for editing assemblies and exporting decompiled projects.",
			"AI Integration"));
		host.Log("MCP extension ready: run 'dnspy-cli mcp' for stdio or enable the HTTP server in Settings.", ExtensionLogLevel.Info);
	}
}
