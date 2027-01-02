using System.Text.Json;
using System.Text.Json.Nodes;
using DnSpy.Core;
using DnSpy.Extension.Mcp;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class McpExtensionTests
{
	private static string SampleAssemblyPath =>
		Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");

	private static string[] RequiredToolNames =>
	[
		"load_assembly",
		"list_assemblies",
		"list_types",
		"list_members",
		"decompile_type",
		"decompile_method",
		"disassemble_method",
		"decompile_assembly",
		"metadata",
		"search",
		"analyze",
		"find_strings",
		"rename_symbol",
		"export_project",
		"assemble_il",
	];

	private static async Task<JsonDocument> SendAsync(McpServer server, string line)
	{
		var output = new StringWriter();
		var exitCode = await server.RunAsync(new StringReader(line + "\n"), output);
		Assert.Equal(0, exitCode);
		var lines = output.ToString()
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		Assert.Single(lines);
		return JsonDocument.Parse(lines[0]);
	}

	private static async Task<(bool IsError, string Text)> CallToolAsync(
		McpServer server,
		int id,
		string toolName,
		object? arguments = null,
		bool omitArguments = false)
	{
		var parameters = new Dictionary<string, object?> { ["name"] = toolName };
		if (!omitArguments)
			parameters["arguments"] = arguments;
		var request = new Dictionary<string, object?>
		{
			["jsonrpc"] = "2.0",
			["id"] = id,
			["method"] = "tools/call",
			["params"] = parameters,
		};
		using var document = await SendAsync(server, JsonSerializer.Serialize(request));
		var root = document.RootElement;
		Assert.False(root.TryGetProperty("error", out var error), error.ToString());
		var result = root.GetProperty("result");
		var content = result.GetProperty("content");
		Assert.Equal(JsonValueKind.Array, content.ValueKind);
		Assert.True(content.GetArrayLength() > 0);
		var text = content[0].GetProperty("text").GetString() ?? "";
		Assert.Equal("text", content[0].GetProperty("type").GetString());
		return (result.GetProperty("isError").GetBoolean(), text);
	}

	private static JsonObject Args(params (string Key, object? Value)[] pairs)
	{
		var obj = new JsonObject();
		foreach (var (key, value) in pairs)
		{
			obj[key] = value switch
			{
				null => null,
				string s => JsonValue.Create(s),
				bool b => JsonValue.Create(b),
				int i => JsonValue.Create(i),
				_ => JsonValue.Create(value.ToString()),
			};
		}
		return obj;
	}

	[Fact]
	public void ExtensionMetadata_RegistersFeatures()
	{
		var extension = new McpExtension();
		Assert.Equal("DnSpy.Extension.MCP", extension.Id);
		Assert.Equal("MCP Server", extension.Name);
		Assert.Equal(DnSpy.Core.ProductInfo.Version, extension.Version);
		Assert.Equal("AI Integration", extension.Category);

		var host = new RecordingHost();
		extension.Initialize(host);

		Assert.Equal(["mcp-stdio", "mcp-analysis-tools", "mcp-editing-tools"], host.Features.Select(f => f.Id).ToArray());
		Assert.Contains(host.Features, f => f.Description.Contains("dnspy-cli mcp", StringComparison.Ordinal));
		Assert.Single(host.Logs);
		Assert.Contains("dnspy-cli mcp", host.Logs[0]);
	}

	[Fact]
	public async Task Initialize_ReturnsServerInfoAndEchoesProtocolVersion()
	{
		Assert.True(File.Exists(SampleAssemblyPath));
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server,
			"""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""");
		var root = document.RootElement;
		Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
		Assert.Equal(1, root.GetProperty("id").GetInt32());
		var result = root.GetProperty("result");
		Assert.Equal("2025-03-26", result.GetProperty("protocolVersion").GetString());
		Assert.False(result.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
		var serverInfo = result.GetProperty("serverInfo");
		Assert.Equal("dnSpy Next MCP", serverInfo.GetProperty("name").GetString());
		Assert.Equal(DnSpy.Core.ProductInfo.Version, serverInfo.GetProperty("version").GetString());
	}

	[Fact]
	public async Task Initialize_DefaultsProtocolVersion()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server,
			"""{"jsonrpc":"2.0","id":"init","method":"initialize","params":{}}""");
		var root = document.RootElement;
		Assert.Equal("init", root.GetProperty("id").GetString());
		Assert.Equal("2025-06-18", root.GetProperty("result").GetProperty("protocolVersion").GetString());
	}

	[Fact]
	public async Task ToolsList_ContainsAllRequiredTools()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
		var array = document.RootElement.GetProperty("result").GetProperty("tools");
		Assert.Equal(JsonValueKind.Array, array.ValueKind);
		var names = array.EnumerateArray().Select(t => t.GetProperty("name").GetString() ?? "").ToHashSet(StringComparer.Ordinal);
		foreach (var required in RequiredToolNames)
			Assert.Contains(required, names);
		foreach (var tool in array.EnumerateArray())
		{
			Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()));
			var schema = tool.GetProperty("inputSchema");
			Assert.Equal("object", schema.GetProperty("type").GetString());
			Assert.True(schema.TryGetProperty("properties", out _));
		}
	}

	[Fact]
	public async Task Notifications_GetNoResponseLines()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);
		var input = new StringReader(
			"""
			{"jsonrpc":"2.0","method":"notifications/initialized"}

			{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}
			{"jsonrpc":"2.0","method":"ping"}
			""");
		var output = new StringWriter();
		var exitCode = await server.RunAsync(input, output);
		Assert.Equal(0, exitCode);
		Assert.Equal(string.Empty, output.ToString());
	}

	[Fact]
	public async Task InvalidJson_ReturnsParseError()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server, "{not valid json");
		var root = document.RootElement;
		Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
		Assert.Equal(JsonValueKind.Null, root.GetProperty("id").ValueKind);
		Assert.Equal(-32700, root.GetProperty("error").GetProperty("code").GetInt32());
	}

	[Fact]
	public async Task UnknownMethod_ReturnsMethodNotFound()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server, """{"jsonrpc":"2.0","id":9,"method":"no/such/method","params":{}}""");
		var root = document.RootElement;
		Assert.Equal(9, root.GetProperty("id").GetInt32());
		Assert.Equal(-32601, root.GetProperty("error").GetProperty("code").GetInt32());
	}

	[Fact]
	public async Task MalformedRequest_ReturnsInvalidRequest()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		using var document = await SendAsync(server, """{"jsonrpc":"2.0","id":3}""");
		var root = document.RootElement;
		Assert.Equal(3, root.GetProperty("id").GetInt32());
		Assert.Equal(-32600, root.GetProperty("error").GetProperty("code").GetInt32());
	}

	[Fact]
	public async Task UnknownTool_ReturnsIsErrorTrue()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isError, text) = await CallToolAsync(server, 1, "does_not_exist", Args());
		Assert.True(isError);
		Assert.StartsWith("error:", text);
		Assert.Contains("Unknown tool", text);
	}

	[Fact]
	public async Task ToolsCall_AllowsMissingOrNullArguments()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isErrorMissing, textMissing) = await CallToolAsync(server, 1, "list_assemblies", omitArguments: true);
		Assert.False(isErrorMissing, textMissing);
		Assert.Contains("No assemblies loaded", textMissing);

		var (isErrorNull, textNull) = await CallToolAsync(server, 2, "list_assemblies", arguments: null);
		Assert.False(isErrorNull, textNull);
		Assert.Contains("No assemblies loaded", textNull);
	}

	[Fact]
	public async Task DecompileType_ReturnsTaskBoard()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (loadError, loadText) = await CallToolAsync(server, 1, "load_assembly",
			Args(("path", SampleAssemblyPath)));
		Assert.False(loadError, loadText);
		Assert.Contains("Loaded DnSpy.SampleLibrary", loadText);

		var (isError, text) = await CallToolAsync(server, 2, "decompile_type",
			Args(("assembly", "DnSpy.SampleLibrary"), ("type", "DnSpy.SampleLibrary.TaskBoard")));
		Assert.False(isError, text);
		Assert.Contains("TaskBoard", text);
		Assert.Contains("Classify", text);
	}

	[Fact]
	public async Task DecompileType_AcceptsAssemblyPathAndSimpleTypeName()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isError, text) = await CallToolAsync(server, 1, "decompile_type",
			Args(("assembly", SampleAssemblyPath), ("type", "TaskBoard"), ("language", "il")));
		Assert.False(isError, text);
		Assert.Contains("TaskBoard", text);
	}

	[Fact]
	public async Task Search_ReturnsHits()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isError, text) = await CallToolAsync(server, 1, "search",
			Args(("assembly", SampleAssemblyPath), ("query", "TaskBoard"), ("kind", "types")));
		Assert.False(isError, text);
		Assert.Contains("TaskBoard", text);
		Assert.Contains("type", text);
		Assert.Contains("0x", text);
	}

	[Fact]
	public async Task Analyze_ReturnsCallees()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isError, text) = await CallToolAsync(server, 1, "analyze",
			Args(("assembly", SampleAssemblyPath), ("target", "DnSpy.SampleLibrary.TaskBoard::Classify")));
		Assert.False(isError, text);
		Assert.Contains("Callers", text);
		Assert.Contains("Callees", text);
		Assert.Contains("get_Priority", text);
		Assert.Contains("0x0", text);
	}

	[Fact]
	public async Task FindStrings_ReturnsCriticalHitWithLocation()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);

		var (isError, text) = await CallToolAsync(server, 1, "find_strings",
			Args(("assembly", SampleAssemblyPath), ("query", "critical:")));
		Assert.False(isError, text);
		Assert.Contains("critical:", text);
		Assert.Contains("TaskBoard", text);
		Assert.Contains("IL_", text);
	}

	[Fact]
	public async Task RenameSymbol_SavesRenamedAssemblyCopy()
	{
		var tempDirectory = Path.Combine(Path.GetTempPath(), "dnspy-mcp-tests-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDirectory);
		try
		{
			var copyPath = Path.Combine(tempDirectory, "DnSpy.SampleLibrary.dll");
			File.Copy(SampleAssemblyPath, copyPath);
			var savedPath = Path.Combine(tempDirectory, "saved", "DnSpy.SampleLibrary.Renamed.dll");

			using (var tools = new McpToolService())
			{
				var server = new McpServer(tools);
				var (isError, text) = await CallToolAsync(server, 1, "rename_symbol",
					Args(
						("assembly", copyPath),
						("target", "DnSpy.SampleLibrary.TaskBoard::Classify"),
						("new_name", "ClassifyRenamed"),
						("save_as", savedPath)));
				Assert.False(isError, text);
				Assert.Contains("ClassifyRenamed", text);
				Assert.Contains("Saved to", text);
			}

			Assert.True(File.Exists(savedPath));
			using var verifyWorkspace = new AssemblyWorkspace();
			var loaded = verifyWorkspace.LoadAssembly(savedPath);
			var type = loaded.Module.GetTypes().FirstOrDefault(t => t.Name == "TaskBoard");
			Assert.NotNull(type);
			Assert.Contains(type!.Methods, m => m.Name == "ClassifyRenamed");
			Assert.DoesNotContain(type.Methods, m => m.Name == "Classify");
		}
		finally
		{
			try
			{
				if (Directory.Exists(tempDirectory))
					Directory.Delete(tempDirectory, recursive: true);
			}
			catch
			{
				// best-effort cleanup
			}
		}
	}

	[Fact]
	public async Task ExportProject_ExportsSampleProject()
	{
		var exportDirectory = Path.Combine(Path.GetTempPath(), "dnspy-mcp-export-" + Guid.NewGuid().ToString("N"));
		try
		{
			using var tools = new McpToolService();
			var server = new McpServer(tools);
			var (isError, text) = await CallToolAsync(server, 1, "export_project",
				Args(
					("assembly", SampleAssemblyPath),
					("directory", exportDirectory),
					("includeResources", false)));
			Assert.False(isError, text);
			Assert.Contains("Exported DnSpy.SampleLibrary", text);
			Assert.Contains("Files:", text);
			Assert.Contains("Project file:", text);
			Assert.Contains("Errors:", text);
			Assert.True(Directory.Exists(exportDirectory));
			Assert.True(File.Exists(Path.Combine(exportDirectory, "DnSpy.SampleLibrary.csproj")));
		}
		finally
		{
			try
			{
				if (Directory.Exists(exportDirectory))
					Directory.Delete(exportDirectory, recursive: true);
			}
			catch
			{
				// best-effort cleanup
			}
		}
	}

	[Fact]
	public async Task McpToolService_DirectInvoke_CoversListingAndDecompilation()
	{
		Assert.True(File.Exists(SampleAssemblyPath));
		using var service = new McpToolService();

		var load = await service.InvokeAsync("load_assembly", Args(("path", SampleAssemblyPath)));
		Assert.Contains("Loaded DnSpy.SampleLibrary", load);

		var assemblies = await service.InvokeAsync("list_assemblies", Args());
		Assert.Contains("DnSpy.SampleLibrary", assemblies);
		Assert.Contains(SampleAssemblyPath, assemblies);

		var types = await service.InvokeAsync("list_types",
			Args(("assembly", "DnSpy.SampleLibrary"), ("search", "TaskBoard")));
		Assert.Contains("DnSpy.SampleLibrary.TaskBoard [class/public]", types);

		var members = await service.InvokeAsync("list_members",
			Args(("assembly", "DnSpy.SampleLibrary"), ("type", "TaskBoard")));
		Assert.Contains("Classify", members);
		Assert.Contains("0x", members);

		var method = await service.InvokeAsync("decompile_method",
			Args(("assembly", "DnSpy.SampleLibrary"), ("type", "TaskBoard"), ("method", "Classify")));
		Assert.Contains("// Matched:", method);
		Assert.Contains("TaskBoard", method);
		Assert.Contains("Classify", method);

		var il = await service.InvokeAsync("disassemble_method",
			Args(("assembly", "DnSpy.SampleLibrary"), ("type", "TaskBoard"), ("method", "Classify")));
		Assert.Contains("ldstr", il);

		var metadata = await service.InvokeAsync("metadata", Args(("assembly", "DnSpy.SampleLibrary")));
		Assert.Contains("== Module", metadata);

		var assemblyText = await service.InvokeAsync("decompile_assembly",
			Args(("assembly", "DnSpy.SampleLibrary"), ("maxChars", 8000)));
		Assert.Contains("TaskBoard", assemblyText);
	}

	private sealed class RecordingHost : IExtensionHost
	{
		public string AppVersion => "1.0.0";
		public List<ExtensionFeature> Features { get; } = [];
		public List<string> Logs { get; } = [];

		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);

		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => Logs.Add(message);
	}
}
