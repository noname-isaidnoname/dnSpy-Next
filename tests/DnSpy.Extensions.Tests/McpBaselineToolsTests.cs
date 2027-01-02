using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using DnSpy.Core;
using DnSpy.Extension.Mcp;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class McpBaselineToolsTests
{
	private static string SampleAssemblyPath =>
		Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");

	private static readonly string[] NewToolNames =
	[
		"open_files",
		"open_assembly",
		"get_assembly_info",
		"get_type_info",
		"get_type_fields",
		"get_type_property",
		"list_methods",
		"decompile_by_token",
		"search_types",
		"search_members",
		"find_callers",
		"find_callees",
		"find_references",
		"find_overrides",
		"find_by_attribute",
		"find_unity_messages",
		"find_path_to_type",
		"search_string_literals",
		"list_string_constants",
		"search_constants",
		"generate_harmony_patch",
		"generate_bepinex_plugin",
		"get_method_il",
		"patch_method_il",
		"force_return",
		"nop_method",
		"revert_method_il",
		"save_assembly",
		"rename_symbol_by_token",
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
		JsonObject? arguments = null,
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
			obj[key] = ToNode(value);
		return obj;
	}

	private static JsonNode? ToNode(object? value) => value switch
	{
		null => null,
		JsonNode node => node.DeepClone(),
		string s => JsonValue.Create(s),
		bool b => JsonValue.Create(b),
		int i => JsonValue.Create(i),
		long l => JsonValue.Create(l),
		double d => JsonValue.Create(d),
		uint u => JsonValue.Create(u),
		IEnumerable<string> seq => new JsonArray(seq.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
		_ => JsonValue.Create(value.ToString()),
	};

	private static async Task<McpServer> LoadedServerAsync(McpToolService? existing = null)
	{
		var tools = existing ?? new McpToolService();
		var server = new McpServer(tools);
		var (isError, text) = await CallToolAsync(server, 1, "load_assembly",
			Args(("path", SampleAssemblyPath)));
		Assert.False(isError, text);
		return server;
	}

	private static JsonDocument ParseJson(string text)
	{
		try
		{
			return JsonDocument.Parse(text);
		}
		catch (JsonException ex)
		{
			throw new Xunit.Sdk.XunitException($"Expected JSON, got:\n{text}\n\n{ex.Message}");
		}
	}

	private static async Task<string> ReadJsonToolAsync(McpServer server, string tool, JsonObject args)
	{
		var (isError, text) = await CallToolAsync(server, 10, tool, args);
		Assert.False(isError, text);
		return text;
	}

	private static string CreateTempDirectory()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-mcp-baseline-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
	}

	private static void TryDeleteDirectory(string directory)
	{
		try
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, recursive: true);
		}
		catch
		{
			// best effort cleanup
		}
	}

	private static string CopySampleToTemp(string directory)
	{
		var copyPath = Path.Combine(directory, "DnSpy.SampleLibrary.dll");
		File.Copy(SampleAssemblyPath, copyPath);
		return copyPath;
	}

	[Fact]
	public async Task ToolsList_IncludesBaselineToolsWithValidSchemas()
	{
		using var tools = new McpToolService();
		var server = new McpServer(tools);
		using var document = await SendAsync(server, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
		var array = document.RootElement.GetProperty("result").GetProperty("tools");
		var names = array.EnumerateArray().Select(t => t.GetProperty("name").GetString() ?? "").ToList();
		Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
		foreach (var expected in NewToolNames)
			Assert.Contains(expected, names);
		foreach (var expected in new[]
		{
			"load_assembly", "list_assemblies", "list_types", "list_members", "decompile_type",
			"decompile_method", "disassemble_method", "decompile_assembly", "metadata", "search",
			"analyze", "find_strings", "rename_symbol", "export_project", "assemble_il",
		})
			Assert.Contains(expected, names);

		foreach (var tool in array.EnumerateArray())
		{
			Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()));
			var schema = tool.GetProperty("inputSchema");
			Assert.Equal("object", schema.GetProperty("type").GetString());
			Assert.True(schema.TryGetProperty("properties", out var props));
			Assert.Equal(JsonValueKind.Object, props.ValueKind);
		}
	}

	[Fact]
	public async Task OpenFiles_OpenAssembly_AndInspectionToolsWork()
	{
		var dir = CreateTempDirectory();
		try
		{
			using var tools = new McpToolService();
			var server = new McpServer(tools);
			var missing = Path.Combine(dir, "missing.dll");
			var (openError, openText) = await CallToolAsync(server, 1, "open_files",
				Args(("paths", new[] { SampleAssemblyPath, missing })));
			Assert.False(openError, openText);
			using (var openDoc = ParseJson(openText))
			{
				Assert.Equal(1, openDoc.RootElement.GetProperty("loaded_count").GetInt32());
				Assert.Equal(0, openDoc.RootElement.GetProperty("already_loaded_count").GetInt32());
				Assert.Equal(1, openDoc.RootElement.GetProperty("failed_count").GetInt32());
				Assert.Equal("DnSpy.SampleLibrary",
					openDoc.RootElement.GetProperty("loaded")[0].GetProperty("name").GetString());
			}

			var (openAsmError, openAsmText) = await CallToolAsync(server, 2, "open_assembly",
				Args(("path", SampleAssemblyPath)));
			Assert.False(openAsmError, openAsmText);
			Assert.Contains("Loaded DnSpy.SampleLibrary", openAsmText);

			var assemblyInfoText = await ReadJsonToolAsync(server, "get_assembly_info",
				Args(("assembly_name", "DnSpy.SampleLibrary")));
			using (var info = ParseJson(assemblyInfoText))
			{
				Assert.Equal("DnSpy.SampleLibrary", info.RootElement.GetProperty("Name").GetString());
				Assert.True(info.RootElement.GetProperty("TypeCount").GetInt32() > 0);
				Assert.Contains(info.RootElement.GetProperty("Namespaces").EnumerateArray(),
					n => n.GetString() == "DnSpy.SampleLibrary");
				Assert.Equal("DnSpy.SampleLibrary.dll",
					info.RootElement.GetProperty("Modules")[0].GetProperty("Name").GetString());
			}

			var typeInfoText = await ReadJsonToolAsync(server, "get_type_info",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("page_size", 100)));
			using (var typeInfo = ParseJson(typeInfoText))
			{
				var root = typeInfo.RootElement;
				Assert.Equal("DnSpy.SampleLibrary.TaskBoard", root.GetProperty("FullName").GetString());
				Assert.True(root.GetProperty("Token").GetUInt32() > 0);
				Assert.Contains(root.GetProperty("Fields").EnumerateArray(),
					f => f.GetProperty("Name").GetString() == "_repository");
				Assert.Contains(root.GetProperty("Methods").EnumerateArray(),
					m => m.GetProperty("Name").GetString() == "Classify");
				Assert.True(root.GetProperty("MethodsTotalCount").GetInt32() > 0);
			}

			var compactTypeText = await ReadJsonToolAsync(server, "get_type_info",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("compact", true),
					("members_filter", "Class*"),
					("page_size", 100)));
			using (var compact = ParseJson(compactTypeText))
			{
				var methods = compact.RootElement.GetProperty("Methods").EnumerateArray().ToList();
				Assert.NotEmpty(methods);
				Assert.All(methods, m => Assert.True(m.TryGetProperty("Signature", out _)));
				Assert.All(methods, m => Assert.False(m.TryGetProperty("ParameterTypes", out _)));
			}

			var fieldsText = await ReadJsonToolAsync(server, "get_type_fields",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("pattern", "*"),
					("page_size", 100)));
			using (var fields = ParseJson(fieldsText))
			{
				Assert.Equal(2, fields.RootElement.GetProperty("MatchCount").GetInt32());
				var names = fields.RootElement.GetProperty("Fields").EnumerateArray()
					.Select(f => f.GetProperty("Name").GetString() ?? "").ToList();
				Assert.Contains("_repository", names);
				Assert.Contains("_listeners", names);
			}

			var wildcardFieldsText = await ReadJsonToolAsync(server, "get_type_fields",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("pattern", "_rep*")));
			using (var wildcardFields = ParseJson(wildcardFieldsText))
			{
				var names = wildcardFields.RootElement.GetProperty("Fields").EnumerateArray()
					.Select(f => f.GetProperty("Name").GetString() ?? "").ToList();
				Assert.Equal(["ITaskRepository", "_repository"],
					new[] { wildcardFields.RootElement.GetProperty("Fields")[0].GetProperty("Type").GetString()
						?.Split('.').Last() ?? "", names.Single() });
			}

			var propertyText = await ReadJsonToolAsync(server, "get_type_property",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.WorkItem"),
					("property_name", "Title")));
			using (var property = ParseJson(propertyText))
			{
				Assert.Equal("Title", property.RootElement.GetProperty("Name").GetString());
				Assert.Equal("System.String", property.RootElement.GetProperty("Type").GetString());
				Assert.True(property.RootElement.GetProperty("CanRead").GetBoolean());
				Assert.True(property.RootElement.GetProperty("CanWrite").GetBoolean());
				Assert.Equal("get_Title",
					property.RootElement.GetProperty("GetMethod").GetProperty("Name").GetString());
			}

			var methodsText = await ReadJsonToolAsync(server, "list_methods",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("page_size", 100)));
			using (var methods = ParseJson(methodsText))
			{
				var items = methods.RootElement.GetProperty("items").EnumerateArray().ToList();
				Assert.Equal(methods.RootElement.GetProperty("total_count").GetInt32(), items.Count);
				var classify = items.Single(m => m.GetProperty("name").GetString() == "Classify");
				Assert.True(classify.GetProperty("token").GetUInt32() > 0);
				Assert.Contains("System.Object",
					classify.GetProperty("parameter_types").EnumerateArray().Select(p => p.GetString()));
				Assert.False(classify.GetProperty("is_static").GetBoolean());
				Assert.True(classify.GetProperty("has_body").GetBoolean());
			}

			var firstPageText = await ReadJsonToolAsync(server, "list_methods",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("page_size", 1)));
			using (var firstPage = ParseJson(firstPageText))
			{
				Assert.Equal(1, firstPage.RootElement.GetProperty("returned_count").GetInt32());
				var cursor = firstPage.RootElement.GetProperty("nextCursor").GetString();
				Assert.False(string.IsNullOrEmpty(cursor));
				var secondText = await ReadJsonToolAsync(server, "list_methods",
					Args(("assembly_name", "DnSpy.SampleLibrary"),
						("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
						("cursor", cursor)));
				using var second = ParseJson(secondText);
				Assert.Equal(1, second.RootElement.GetProperty("returned_count").GetInt32());
				Assert.NotEqual(
					firstPage.RootElement.GetProperty("items")[0].GetProperty("token").GetUInt32(),
					second.RootElement.GetProperty("items")[0].GetProperty("token").GetUInt32());
			}
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task SearchAndDecompileByTokenWork()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var typesText = await ReadJsonToolAsync(server, "search_types",
			Args(("query", "*Task*"), ("assembly_name", "DnSpy.SampleLibrary"), ("page_size", 100)));
		using (var types = ParseJson(typesText))
		{
			var fullNames = types.RootElement.GetProperty("items").EnumerateArray()
				.Select(t => t.GetProperty("FullName").GetString()).ToList();
			Assert.Contains("DnSpy.SampleLibrary.TaskBoard", fullNames);
			Assert.Contains("DnSpy.SampleLibrary.ITaskRepository", fullNames);
		}

		var namesOnlyText = await ReadJsonToolAsync(server, "search_types",
			Args(("query", "WorkItem"), ("assembly_name", "DnSpy.SampleLibrary"),
				("names_only", true), ("page_size", 100)));
		using (var namesOnly = ParseJson(namesOnlyText))
		{
			Assert.Contains(namesOnly.RootElement.GetProperty("items").EnumerateArray(),
				i => i.GetString() == "DnSpy.SampleLibrary.WorkItem");
		}

		var membersText = await ReadJsonToolAsync(server, "search_members",
			Args(("query", "Classify"), ("assembly_name", "DnSpy.SampleLibrary"),
				("kinds", new[] { "method" }), ("page_size", 100)));
		using (var members = ParseJson(membersText))
		{
			var hit = members.RootElement.GetProperty("items").EnumerateArray().Single();
			Assert.Equal("DnSpy.SampleLibrary.TaskBoard", hit.GetProperty("declaring_type").GetString());
			Assert.Equal("method", hit.GetProperty("member_kind").GetString());
			Assert.Equal("Classify", hit.GetProperty("name").GetString());
			Assert.True(hit.GetProperty("token").GetUInt32() > 0);
		}

		var typeInfoText = await ReadJsonToolAsync(server, "get_type_info",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("page_size", 100)));
		uint classifyToken;
		using (var typeInfo = ParseJson(typeInfoText))
		{
			classifyToken = typeInfo.RootElement.GetProperty("Methods").EnumerateArray()
				.Single(m => m.GetProperty("Name").GetString() == "Classify")
				.GetProperty("Token").GetUInt32();
		}

		var byTokenText = await ReadJsonToolAsync(server, "decompile_by_token",
			Args(("token", $"0x{classifyToken:X8}"), ("assembly_name", "DnSpy.SampleLibrary")));
		Assert.Contains("Classify", byTokenText);
		Assert.Contains("critical:", byTokenText);

		var typeTokenText = await ReadJsonToolAsync(server, "decompile_by_token",
			Args(("token", "0x" + classifyToken.ToString("X8")),
				("assembly_name", "DnSpy.SampleLibrary"),
				("language", "il")));
		Assert.Contains("ldstr", typeTokenText);

		var analyzeText = await ReadJsonToolAsync(server, "analyze",
			Args(("assembly", SampleAssemblyPath), ("target", "DnSpy.SampleLibrary.TaskBoard::Classify")));
		Assert.Contains("Callees", analyzeText);
	}

	[Fact]
	public async Task XrefToolsFindCallersCalleesReferencesAndOverrides()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var callersText = await ReadJsonToolAsync(server, "find_callers",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.WorkItem"),
				("method_name", "IsOverdue"),
				("page_size", 100)));
		using (var callers = ParseJson(callersText))
		{
			Assert.True(callers.RootElement.GetProperty("total_count").GetInt32() >= 1);
			Assert.Contains(callers.RootElement.GetProperty("items").EnumerateArray(),
				item => (item.GetProperty("signature").GetString() ?? "").Contains("IsOverdue", StringComparison.Ordinal) ||
					(item.GetProperty("reference").GetString() ?? "").Contains("IsOverdue", StringComparison.Ordinal));
		}

		var classifyCallersText = await ReadJsonToolAsync(server, "find_callers",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify")));
		using (var classifyCallers = ParseJson(classifyCallersText))
			Assert.Equal(0, classifyCallers.RootElement.GetProperty("total_count").GetInt32());

		var calleesText = await ReadJsonToolAsync(server, "find_callees",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify"),
				("page_size", 100)));
		using (var callees = ParseJson(calleesText))
		{
			Assert.True(callees.RootElement.GetProperty("total_count").GetInt32() > 0);
			var items = callees.RootElement.GetProperty("items").EnumerateArray().ToList();
			Assert.Contains(items, i => (i.GetProperty("signature").GetString() ?? "").Contains("get_Priority", StringComparison.Ordinal));
			Assert.Contains(items, i => i.GetProperty("ref_kind").GetString() == "type" &&
				(i.GetProperty("signature").GetString() ?? "").Contains("WorkItem", StringComparison.Ordinal));
			Assert.Contains(items, i => i.GetProperty("ref_kind").GetString() == "method" &&
				i.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.Number);
		}

		var fieldRefsText = await ReadJsonToolAsync(server, "find_references",
			Args(("target_kind", "field"),
				("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("field_name", "_repository"),
				("page_size", 100)));
		using (var fieldRefs = ParseJson(fieldRefsText))
		{
			Assert.True(fieldRefs.RootElement.GetProperty("total_count").GetInt32() > 0);
			Assert.All(fieldRefs.RootElement.GetProperty("items").EnumerateArray(),
				item => Assert.Contains("_repository", item.GetProperty("reference").GetString()));
		}

		var stringRefsText = await ReadJsonToolAsync(server, "find_references",
			Args(("target_kind", "string"),
				("assembly_name", "DnSpy.SampleLibrary"),
				("query", "critical:"),
				("page_size", 100)));
		using (var stringRefs = ParseJson(stringRefsText))
		{
			var hit = stringRefs.RootElement.GetProperty("items").EnumerateArray().Single();
			Assert.Equal("ldstr", hit.GetProperty("opcode").GetString());
			Assert.Equal("Classify", hit.GetProperty("caller_method").GetString());
			Assert.True(hit.GetProperty("il_offset").GetUInt32() > 0);
		}

		var typeRefsText = await ReadJsonToolAsync(server, "find_references",
			Args(("target_kind", "type"),
				("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.WorkItem"),
				("page_size", 100)));
		using (var typeRefs = ParseJson(typeRefsText))
			Assert.True(typeRefs.RootElement.GetProperty("total_count").GetInt32() > 0);

		var overridesText = await ReadJsonToolAsync(server, "find_overrides",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.ITaskRepository"),
				("method_name", "AddAsync"),
				("page_size", 100)));
		using (var overrides = ParseJson(overridesText))
		{
			var hit = overrides.RootElement.GetProperty("items").EnumerateArray()
				.Single(i => i.GetProperty("type").GetString() == "DnSpy.SampleLibrary.InMemoryTaskRepository");
			Assert.Equal("AddAsync", hit.GetProperty("method").GetString());
			Assert.True(hit.GetProperty("is_interface_impl").GetBoolean());
			Assert.True(hit.GetProperty("token").GetUInt32() > 0);
		}

		var invalidDirectionError = await CallToolAsync(server, 20, "find_overrides",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.ITaskRepository"),
				("method_name", "AddAsync"),
				("direction", "sideways")));
		Assert.True(invalidDirectionError.IsError);
		Assert.StartsWith("error:", invalidDirectionError.Text);
	}

	[Fact]
	public async Task AttributeStringAndConstantToolsWork()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var attrText = await ReadJsonToolAsync(server, "find_by_attribute",
			Args(("attribute_name", "AsyncStateMachine"),
				("assembly_name", "DnSpy.SampleLibrary"),
				("page_size", 100)));
		using (var attrs = ParseJson(attrText))
		{
			var items = attrs.RootElement.GetProperty("items").EnumerateArray().ToList();
			Assert.NotEmpty(items);
			Assert.Contains(items, i => (i.GetProperty("name").GetString() ?? "").Contains("ImportAsync", StringComparison.Ordinal));
			Assert.All(items, i => Assert.Contains("AsyncStateMachineAttribute", i.GetProperty("attribute").GetString()));
			Assert.All(items, i => Assert.Equal("method", i.GetProperty("target_kind").GetString()));
		}

		var filteredAttrText = await ReadJsonToolAsync(server, "find_by_attribute",
			Args(("attribute_name", "CompilerGenerated"),
				("targets", new[] { "type" }),
				("assembly_name", "DnSpy.SampleLibrary"),
				("page_size", 100)));
		using (var filteredAttrs = ParseJson(filteredAttrText))
		{
			Assert.True(filteredAttrs.RootElement.GetProperty("total_count").GetInt32() > 0);
			Assert.All(filteredAttrs.RootElement.GetProperty("items").EnumerateArray(),
				i => Assert.Equal("type", i.GetProperty("target_kind").GetString()));
		}

		var stringsText = await ReadJsonToolAsync(server, "list_string_constants",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify"),
				("page_size", 100)));
		using (var strings = ParseJson(stringsText))
		{
			var values = strings.RootElement.GetProperty("items").EnumerateArray()
				.Select(i => i.GetProperty("value").GetString() ?? "").ToList();
			Assert.Contains(values, v => v.StartsWith("critical:", StringComparison.Ordinal));
			Assert.Contains(values, v => v == "nothing");
			var first = strings.RootElement.GetProperty("items")[0];
			Assert.Equal("Classify", first.GetProperty("method").GetString());
			Assert.True(first.GetProperty("method_token").GetUInt32() > 0);
			Assert.True(first.GetProperty("il_offset").GetUInt32() >= 0);
		}

		var searchStringsText = await ReadJsonToolAsync(server, "search_string_literals",
			Args(("query", "critical:"), ("assembly_name", "DnSpy.SampleLibrary"), ("page_size", 100)));
		using (var searchStrings = ParseJson(searchStringsText))
		{
			var hit = searchStrings.RootElement.GetProperty("items").EnumerateArray().Single();
			Assert.Equal("DnSpy.SampleLibrary.TaskBoard", hit.GetProperty("type").GetString());
			Assert.Equal("Classify", hit.GetProperty("method").GetString());
		}

		var constantsText = await ReadJsonToolAsync(server, "search_constants",
			Args(("value", 100), ("assembly_name", "DnSpy.SampleLibrary"), ("page_size", 100)));
		using (var constants = ParseJson(constantsText))
		{
			Assert.True(constants.RootElement.GetProperty("total_count").GetInt32() > 0);
			Assert.Contains(constants.RootElement.GetProperty("items").EnumerateArray(),
				i => i.GetProperty("method").GetString() == "Classify" &&
					i.GetProperty("value").GetInt32() == 100 &&
					(i.GetProperty("opcode").GetString() ?? "").StartsWith("ldc.i4", StringComparison.Ordinal));
		}

		var noConstantsText = await ReadJsonToolAsync(server, "search_constants",
			Args(("value", "123456789"), ("assembly_name", "DnSpy.SampleLibrary")));
		using (var noConstants = ParseJson(noConstantsText))
			Assert.Equal(0, noConstants.RootElement.GetProperty("total_count").GetInt32());

		var unityText = await ReadJsonToolAsync(server, "find_unity_messages",
			Args(("assembly_name", "DnSpy.SampleLibrary")));
		using (var unity = ParseJson(unityText))
			Assert.Equal(0, unity.RootElement.GetProperty("total_count").GetInt32());
	}

	[Fact]
	public async Task FindPathToTypeFindsChainsAndReportsMissingPaths()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var pathText = await ReadJsonToolAsync(server, "find_path_to_type",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("from_type", "DnSpy.SampleLibrary.WorkItem"),
				("to_type", "Priority"),
				("max_depth", 3)));
		using (var path = ParseJson(pathText))
		{
			Assert.True(path.RootElement.GetProperty("PathsFound").GetInt32() >= 1);
			var first = path.RootElement.GetProperty("Paths")[0];
			Assert.Contains("WorkItem", first.GetProperty("Path").GetString());
			Assert.Contains("Priority", first.GetProperty("Path").GetString());
			Assert.Equal(1, first.GetProperty("Depth").GetInt32());
		}

		var genericPathText = await ReadJsonToolAsync(server, "find_path_to_type",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("from_type", "DnSpy.SampleLibrary.InMemoryTaskRepository"),
				("to_type", "DnSpy.SampleLibrary.WorkItem"),
				("max_depth", 3)));
		using (var genericPath = ParseJson(genericPathText))
		{
			Assert.True(genericPath.RootElement.GetProperty("PathsFound").GetInt32() >= 1);
			Assert.Contains("_items", genericPath.RootElement.GetProperty("Paths")[0].GetProperty("Path").GetString());
		}

		var directPathText = await ReadJsonToolAsync(server, "find_path_to_type",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("from_type", "DnSpy.SampleLibrary.TaskBoard"),
				("to_type", "DnSpy.SampleLibrary.ITaskRepository"),
				("max_depth", 2)));
		using (var directPath = ParseJson(directPathText))
			Assert.True(directPath.RootElement.GetProperty("PathsFound").GetInt32() >= 1);

		var none = await CallToolAsync(server, 30, "find_path_to_type",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("from_type", "DnSpy.SampleLibrary.TaskBoard"),
				("to_type", "NoSuchTargetType")));
		Assert.True(none.IsError);
		Assert.Contains("Target type not found", none.Text);
	}

	[Fact]
	public async Task HarmonyAndBepInExGenerationProducesSignatureCorrectCode()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var patchText = await ReadJsonToolAsync(server, "generate_harmony_patch",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify")));
		Assert.Contains("[HarmonyPatch(typeof(DnSpy.SampleLibrary.TaskBoard), \"Classify\")]", patchText);
		Assert.Contains("ref string __result", patchText);
		Assert.Contains("DnSpy.SampleLibrary.TaskBoard __instance", patchText);
		Assert.Contains("object value", patchText);

		var prefixText = await ReadJsonToolAsync(server, "generate_harmony_patch",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify"),
				("patch_type", "prefix")));
		Assert.Contains("static bool Prefix", prefixText);
		Assert.Contains("return true;", prefixText);

		var transpilerText = await ReadJsonToolAsync(server, "generate_harmony_patch",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Classify"),
				("patch_type", "transpiler")));
		Assert.Contains("using System.Reflection.Emit;", transpilerText);
		Assert.Contains("IEnumerable<CodeInstruction> Transpiler", transpilerText);

		var hooks = new JsonArray(
			new JsonObject
			{
				["type_name"] = "DnSpy.SampleLibrary.TaskBoard",
				["method_name"] = "Classify",
				["patch_type"] = "postfix",
			},
			new JsonObject
			{
				["type_name"] = "DnSpy.SampleLibrary.InMemoryTaskRepository",
				["method_name"] = "AddAsync",
			});
		var pluginText = await ReadJsonToolAsync(server, "generate_bepinex_plugin",
			Args(("plugin_name", "SamplePlugin"),
				("plugin_guid", "com.example.sample"),
				("target_assembly", "DnSpy.SampleLibrary"),
				("hooks", hooks)));
		Assert.Contains("[BepInPlugin(\"com.example.sample\", \"SamplePlugin\", \"1.0.0\")]", pluginText);
		Assert.Contains("class SamplePluginPlugin : BaseUnityPlugin", pluginText);
		Assert.Contains("harmony.PatchAll();", pluginText);
		Assert.Contains("[HarmonyPatch(typeof(DnSpy.SampleLibrary.TaskBoard), \"Classify\")]", pluginText);
		Assert.Contains("ref string __result", pluginText);
		Assert.Contains("[HarmonyPatch(typeof(DnSpy.SampleLibrary.InMemoryTaskRepository), \"AddAsync\")]", pluginText);
	}

	[Fact]
	public async Task MethodIlPatchForceReturnNopAndRevertRoundTrip()
	{
		var dir = CreateTempDirectory();
		try
		{
			var copyPath = CopySampleToTemp(dir);
			using var tools = new McpToolService();
			var server = new McpServer(tools);
			var (loadError, loadText) = await CallToolAsync(server, 1, "load_assembly", Args(("path", copyPath)));
			Assert.False(loadError, loadText);

			// get_method_il
			var ilText = await ReadJsonToolAsync(server, "get_method_il",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("method_name", "Subscribe")));
			int originalCount;
			using (var il = ParseJson(ilText))
			{
				var root = il.RootElement;
				Assert.Equal("Subscribe", root.GetProperty("method").GetProperty("name").GetString());
				Assert.True(root.GetProperty("method").GetProperty("token").GetUInt32() > 0);
				Assert.False(root.GetProperty("has_pending_patch").GetBoolean());
				originalCount = root.GetProperty("instructions").GetArrayLength();
				Assert.True(originalCount >= 2);
				Assert.Contains(root.GetProperty("instructions").EnumerateArray(),
					i => i.GetProperty("opcode").GetString() == "ret");
			}

			// patch_method_il: insert stack-neutral ldstr+pop at start.
			var edits = new JsonArray(
				new JsonObject
				{
					["op"] = "insert",
					["index"] = 0,
					["opcode"] = "ldstr",
					["operand"] = "str:\"MCP_PATCH_TEST\"",
				},
				new JsonObject
				{
					["op"] = "insert",
					["index"] = 0,
					["opcode"] = "pop",
				},
				new JsonObject
				{
					["op"] = "set_init_locals",
					["value"] = true,
				});
			var patchText = await ReadJsonToolAsync(server, "patch_method_il",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("method_name", "Subscribe"),
					("edits", edits),
					("optimize_macros", false)));
			using (var patched = ParseJson(patchText))
			{
				var root = patched.RootElement;
				Assert.Equal(3, root.GetProperty("edits_applied").GetInt32());
				Assert.True(root.GetProperty("has_pending_patch").GetBoolean());
				var instructions = root.GetProperty("instructions").EnumerateArray().ToList();
				Assert.Equal(originalCount + 2, instructions.Count);
				Assert.Equal("ldstr", instructions[0].GetProperty("opcode").GetString());
				Assert.Equal("str:\"MCP_PATCH_TEST\"", instructions[0].GetProperty("operand").GetString());
				Assert.Equal("pop", instructions[1].GetProperty("opcode").GetString());
				Assert.True(root.GetProperty("init_locals").GetBoolean());
			}

			// save patched copy to a new path and verify by loading it fresh.
			var patchedPath = Path.Combine(dir, "patched", "DnSpy.SampleLibrary.dll");
			var saveText = await ReadJsonToolAsync(server, "save_assembly",
				Args(("assembly_name", "DnSpy.SampleLibrary"), ("output_path", patchedPath)));
			using (var saved = ParseJson(saveText))
			{
				Assert.Equal(patchedPath, saved.RootElement.GetProperty("saved_to").GetString());
				Assert.True(saved.RootElement.GetProperty("bytes_written").GetInt64() > 0);
			}
			Assert.True(File.Exists(patchedPath));
			using (var verifyTools = new McpToolService())
			{
				var verifyServer = new McpServer(verifyTools);
				var (vErr, vText) = await CallToolAsync(verifyServer, 2, "load_assembly", Args(("path", patchedPath)));
				Assert.False(vErr, vText);
				var savedIlText = await ReadJsonToolAsync(verifyServer, "get_method_il",
					Args(("assembly_name", "DnSpy.SampleLibrary"),
						("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
						("method_name", "Subscribe")));
				using var savedIl = ParseJson(savedIlText);
				Assert.Equal("ldstr", savedIl.RootElement.GetProperty("instructions")[0].GetProperty("opcode").GetString());
				Assert.Contains("MCP_PATCH_TEST",
					savedIl.RootElement.GetProperty("instructions")[0].GetProperty("operand").GetString());
			}

			// revert_method_il restores the original body.
			var revertText = await ReadJsonToolAsync(server, "revert_method_il",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("method_name", "Subscribe")));
			using (var reverted = ParseJson(revertText))
			{
				Assert.True(reverted.RootElement.GetProperty("reverted").GetBoolean());
				Assert.False(reverted.RootElement.GetProperty("has_pending_patch").GetBoolean());
				var instructions = reverted.RootElement.GetProperty("instructions").EnumerateArray().ToList();
				Assert.Equal(originalCount, instructions.Count);
				Assert.NotEqual("ldstr", instructions[0].GetProperty("opcode").GetString());
			}

			// Second revert without snapshot fails.
			var noSnapshot = await CallToolAsync(server, 20, "revert_method_il",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("method_name", "Subscribe")));
			Assert.True(noSnapshot.IsError);
			Assert.Contains("No pending patch", noSnapshot.Text);

			// force_return true on WorkItem.IsOverdue, save over original (creates backup), verify runtime behavior.
			var forceText = await ReadJsonToolAsync(server, "force_return",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.WorkItem"),
					("method_name", "IsOverdue"),
					("value", true)));
			using (var forced = ParseJson(forceText))
			{
				Assert.True(forced.RootElement.GetProperty("forced_return").GetBoolean());
				Assert.True(forced.RootElement.GetProperty("has_pending_patch").GetBoolean());
				var instructions = forced.RootElement.GetProperty("instructions").EnumerateArray().ToList();
				Assert.Equal("ret", instructions[^1].GetProperty("opcode").GetString());
				Assert.Contains("true", forced.RootElement.GetProperty("return_behavior").GetString());
			}

			// Save As above adopted the output path as the live assembly path (matching baseline Save As
			// semantics), so a subsequent no-output save overwrites patchedPath and backs it up.
			var saveOriginalText = await ReadJsonToolAsync(server, "save_assembly",
				Args(("assembly_name", "DnSpy.SampleLibrary")));
			string? backupPath;
			using (var savedOriginal = ParseJson(saveOriginalText))
			{
				Assert.Equal(Path.GetFullPath(patchedPath), savedOriginal.RootElement.GetProperty("saved_to").GetString());
				backupPath = savedOriginal.RootElement.GetProperty("backup_path").GetString();
			}
			Assert.False(string.IsNullOrEmpty(backupPath));
			Assert.True(File.Exists(backupPath));
			Assert.EndsWith(".bak", backupPath, StringComparison.Ordinal);
			Assert.StartsWith(Path.GetFullPath(patchedPath), backupPath, StringComparison.OrdinalIgnoreCase);

			var forcedContext = new CollectibleLoadContext();
			var forcedAssembly = forcedContext.LoadFromAssemblyPath(patchedPath);
			try
			{
				var item = CreateWorkItem(forcedAssembly, priorityValue: 0);
				var isOverdue = forcedAssembly.GetType("DnSpy.SampleLibrary.WorkItem")!.GetMethod("IsOverdue")!;
				Assert.Equal(true, isOverdue.Invoke(item, [DateTime.UtcNow]));
			}
			finally
			{
				forcedContext.Unload();
			}

			// Revert force_return and save to another path; behavior is back to false.
			var revertForceText = await ReadJsonToolAsync(server, "revert_method_il",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.WorkItem"),
					("method_name", "IsOverdue")));
			using (var revertedForce = ParseJson(revertForceText))
				Assert.True(revertedForce.RootElement.GetProperty("reverted").GetBoolean());

			var revertedPath = Path.Combine(dir, "reverted", "DnSpy.SampleLibrary.dll");
			await ReadJsonToolAsync(server, "save_assembly",
				Args(("assembly_name", "DnSpy.SampleLibrary"), ("output_path", revertedPath)));
			var revertedContext = new CollectibleLoadContext();
			var revertedAssembly = revertedContext.LoadFromAssemblyPath(revertedPath);
			try
			{
				var item = CreateWorkItem(revertedAssembly, priorityValue: 0);
				var isOverdue = revertedAssembly.GetType("DnSpy.SampleLibrary.WorkItem")!.GetMethod("IsOverdue")!;
				Assert.Equal(false, isOverdue.Invoke(item, [DateTime.UtcNow]));
			}
			finally
			{
				revertedContext.Unload();
			}

			// nop_method on a void method.
			var nopText = await ReadJsonToolAsync(server, "nop_method",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("method_name", "Subscribe")));
			using (var nopped = ParseJson(nopText))
			{
				Assert.True(nopped.RootElement.GetProperty("nopped").GetBoolean());
				var instructions = nopped.RootElement.GetProperty("instructions").EnumerateArray().ToList();
				Assert.Single(instructions);
				Assert.Equal("ret", instructions[0].GetProperty("opcode").GetString());
			}
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	private static object CreateWorkItem(Assembly assembly, int priorityValue)
	{
		var workItemType = assembly.GetType("DnSpy.SampleLibrary.WorkItem")
			?? throw new InvalidOperationException("WorkItem type missing");
		var priorityType = assembly.GetType("DnSpy.SampleLibrary.Priority")
			?? throw new InvalidOperationException("Priority type missing");
		var priority = Enum.ToObject(priorityType, priorityValue);
		return Activator.CreateInstance(workItemType, 1, "sample", priority)
			?? throw new InvalidOperationException("Could not create WorkItem");
	}

	[Fact]
	public async Task RenameSymbolByTokenAndSaveAssemblyRoundTrip()
	{
		var dir = CreateTempDirectory();
		try
		{
			var copyPath = CopySampleToTemp(dir);
			using var tools = new McpToolService();
			var server = new McpServer(tools);
			var (loadError, loadText) = await CallToolAsync(server, 1, "load_assembly", Args(("path", copyPath)));
			Assert.False(loadError, loadText);

			var methodsText = await ReadJsonToolAsync(server, "list_methods",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
					("page_size", 100)));
			uint methodToken;
			using (var methods = ParseJson(methodsText))
			{
				methodToken = methods.RootElement.GetProperty("items").EnumerateArray()
					.Single(m => m.GetProperty("name").GetString() == "Classify")
					.GetProperty("token").GetUInt32();
			}

			var renameText = await ReadJsonToolAsync(server, "rename_symbol_by_token",
				Args(("target_kind", "method"),
					("token", $"0x{methodToken:X8}"),
					("new_name", "ClassifyRenamed"),
					("assembly_name", "DnSpy.SampleLibrary")));
			using (var renamed = ParseJson(renameText))
			{
				Assert.True(renamed.RootElement.GetProperty("changed").GetBoolean());
				Assert.Equal("Classify", renamed.RootElement.GetProperty("old_name").GetString());
				Assert.Equal("ClassifyRenamed", renamed.RootElement.GetProperty("new_name").GetString());
			}

			// Decompilation sees the in-memory rename immediately.
			var decompiled = await ReadJsonToolAsync(server, "decompile_type",
				Args(("assembly", "DnSpy.SampleLibrary"), ("type", "DnSpy.SampleLibrary.TaskBoard")));
			Assert.Contains("ClassifyRenamed", decompiled);
			Assert.DoesNotContain(" Classify(", decompiled);

			// Field rename by token.
			var fieldsText = await ReadJsonToolAsync(server, "get_type_fields",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.InMemoryTaskRepository"),
					("pattern", "_nextId")));
			uint fieldToken;
			using (var fields = ParseJson(fieldsText))
				fieldToken = fields.RootElement.GetProperty("Fields")[0].GetProperty("Token").GetUInt32();
			var fieldRenameText = await ReadJsonToolAsync(server, "rename_symbol_by_token",
				Args(("target_kind", "field"),
					("token", $"0x{fieldToken:X8}"),
					("new_name", "_nextIdentifier"),
					("assembly_name", "DnSpy.SampleLibrary")));
			using (var fieldRenamed = ParseJson(fieldRenameText))
			{
				Assert.True(fieldRenamed.RootElement.GetProperty("changed").GetBoolean());
				Assert.Equal("_nextIdentifier", fieldRenamed.RootElement.GetProperty("new_name").GetString());
			}

			var savedPath = Path.Combine(dir, "renamed", "DnSpy.SampleLibrary.dll");
			await ReadJsonToolAsync(server, "save_assembly",
				Args(("assembly_name", "DnSpy.SampleLibrary"), ("output_path", savedPath)));
			Assert.True(File.Exists(savedPath));

			using var verifyWorkspace = new AssemblyWorkspace();
			var loaded = verifyWorkspace.LoadAssembly(savedPath);
			var taskBoard = loaded.Module.GetTypes().FirstOrDefault(t => t.Name == "TaskBoard");
			Assert.NotNull(taskBoard);
			Assert.Contains(taskBoard!.Methods, m => m.Name == "ClassifyRenamed");
			Assert.DoesNotContain(taskBoard.Methods, m => m.Name == "Classify");
			var repo = loaded.Module.GetTypes().FirstOrDefault(t => t.Name == "InMemoryTaskRepository");
			Assert.NotNull(repo);
			Assert.Contains(repo!.Fields, f => f.Name == "_nextIdentifier");
			Assert.DoesNotContain(repo.Fields, f => f.Name == "_nextId");
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task RenameEnumMembersByTokenRenamesAllValues()
	{
		var dir = CreateTempDirectory();
		try
		{
			var copyPath = CopySampleToTemp(dir);
			using var tools = new McpToolService();
			var server = new McpServer(tools);
			var (loadError, loadText) = await CallToolAsync(server, 1, "load_assembly", Args(("path", copyPath)));
			Assert.False(loadError, loadText);

			var infoText = await ReadJsonToolAsync(server, "get_type_info",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.Priority")));
			uint enumToken;
			using (var info = ParseJson(infoText))
				enumToken = info.RootElement.GetProperty("Token").GetUInt32();

			var members = new JsonArray(
				new JsonObject { ["name"] = "Lowest", ["value"] = 0 },
				new JsonObject { ["name"] = "Standard", ["value"] = 1 },
				new JsonObject { ["name"] = "Elevated", ["value"] = 2 },
				new JsonObject { ["name"] = "Urgent", ["value"] = 3 });
			var renameText = await ReadJsonToolAsync(server, "rename_symbol_by_token",
				Args(("target_kind", "enum_members"),
					("token", $"0x{enumToken:X8}"),
					("members", members),
					("assembly_name", "DnSpy.SampleLibrary")));
			using (var renamed = ParseJson(renameText))
			{
				Assert.True(renamed.RootElement.GetProperty("changed").GetBoolean());
				Assert.Equal(4, renamed.RootElement.GetProperty("changed_count").GetInt32());
			}

			var savedPath = Path.Combine(dir, "enum", "DnSpy.SampleLibrary.dll");
			await ReadJsonToolAsync(server, "save_assembly",
				Args(("assembly_name", "DnSpy.SampleLibrary"), ("output_path", savedPath)));
			using var verifyWorkspace = new AssemblyWorkspace();
			var loaded = verifyWorkspace.LoadAssembly(savedPath);
			var priority = loaded.Module.GetTypes().First(t => t.Name == "Priority");
			var literalNames = priority.Fields.Where(f => f.IsLiteral).Select(f => f.Name.String).ToList();
			Assert.Contains("Lowest", literalNames);
			Assert.Contains("Urgent", literalNames);
			Assert.DoesNotContain("Low", literalNames);
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task FindUnityMessagesFindsRenamedLifecycleMethod()
	{
		var dir = CreateTempDirectory();
		try
		{
			var copyPath = CopySampleToTemp(dir);
			using (var tools = new McpToolService())
			{
				var server = new McpServer(tools);
				var (loadError, loadText) = await CallToolAsync(server, 1, "load_assembly", Args(("path", copyPath)));
				Assert.False(loadError, loadText);
				var methodsText = await ReadJsonToolAsync(server, "list_methods",
					Args(("assembly_name", "DnSpy.SampleLibrary"),
						("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
						("page_size", 100)));
				uint subscribeToken;
				using (var methods = ParseJson(methodsText))
				{
					subscribeToken = methods.RootElement.GetProperty("items").EnumerateArray()
						.Single(m => m.GetProperty("name").GetString() == "Subscribe")
						.GetProperty("token").GetUInt32();
				}
				await ReadJsonToolAsync(server, "rename_symbol_by_token",
					Args(("target_kind", "method"),
						("token", $"0x{subscribeToken:X8}"),
						("new_name", "Awake"),
						("assembly_name", "DnSpy.SampleLibrary")));
				var savedPath = Path.Combine(dir, "unity", "DnSpy.SampleLibrary.dll");
				await ReadJsonToolAsync(server, "save_assembly",
					Args(("assembly_name", "DnSpy.SampleLibrary"), ("output_path", savedPath)));
			}

			using var verifyTools = new McpToolService();
			var verifyServer = new McpServer(verifyTools);
			var (verifyLoadError, verifyLoadText) = await CallToolAsync(verifyServer, 2, "load_assembly",
				Args(("path", Path.Combine(dir, "unity", "DnSpy.SampleLibrary.dll"))));
			Assert.False(verifyLoadError, verifyLoadText);
			var unityText = await ReadJsonToolAsync(verifyServer, "find_unity_messages",
				Args(("assembly_name", "DnSpy.SampleLibrary"),
					("type_full_name", "DnSpy.SampleLibrary.TaskBoard")));
			using var unity = ParseJson(unityText);
			var hit = unity.RootElement.GetProperty("items").EnumerateArray().Single();
			Assert.Equal("Awake", hit.GetProperty("message").GetString());
			Assert.Equal("DnSpy.SampleLibrary.TaskBoard", hit.GetProperty("type").GetString());
			Assert.True(hit.GetProperty("token").GetUInt32() > 0);
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task InvalidArgumentsReturnErrorsAndProtocolStaysPureJsonRpc()
	{
		using var tools = new McpToolService();
		var server = await LoadedServerAsync(tools);

		var invalidToken = await CallToolAsync(server, 2, "decompile_by_token",
			Args(("token", "0xDEADBEEF"), ("assembly_name", "DnSpy.SampleLibrary")));
		Assert.True(invalidToken.IsError);
		Assert.StartsWith("error:", invalidToken.Text);

		var malformedToken = await CallToolAsync(server, 3, "decompile_by_token",
			Args(("token", "not-a-token")));
		Assert.True(malformedToken.IsError);

		var missingType = await CallToolAsync(server, 4, "get_type_info",
			Args(("assembly_name", "DnSpy.SampleLibrary"), ("type_full_name", "DnSpy.SampleLibrary.DoesNotExist")));
		Assert.True(missingType.IsError);
		Assert.Contains("not found", missingType.Text);

		var missingArgs = await CallToolAsync(server, 5, "search_constants", Args());
		Assert.True(missingArgs.IsError);

		var missingMethod = await CallToolAsync(server, 6, "get_method_il",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "NoSuchMethod")));
		Assert.True(missingMethod.IsError);
		Assert.Contains("Method not found", missingMethod.Text);

		var badEdit = await CallToolAsync(server, 7, "patch_method_il",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Subscribe"),
				("edits", new JsonArray(new JsonObject
				{
					["op"] = "replace",
					["index"] = 999,
					["opcode"] = "nop",
				}))));
		Assert.True(badEdit.IsError);
		Assert.Contains("out of range", badEdit.Text);

		var badOpcode = await CallToolAsync(server, 8, "patch_method_il",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Subscribe"),
				("edits", new JsonArray(new JsonObject
				{
					["op"] = "insert",
					["index"] = 0,
					["opcode"] = "not.an.opcode",
				}))));
		Assert.True(badOpcode.IsError);
		Assert.Contains("Unknown opcode", badOpcode.Text);

		var badValue = await CallToolAsync(server, 9, "force_return",
			Args(("assembly_name", "DnSpy.SampleLibrary"),
				("type_full_name", "DnSpy.SampleLibrary.TaskBoard"),
				("method_name", "Subscribe"),
				("value", true)));
		Assert.True(badValue.IsError);
		Assert.Contains("void", badValue.Text);

		// The workspace is still usable after all errors.
		var ok = await ReadJsonToolAsync(server, "list_assemblies", Args());
		Assert.Contains("DnSpy.SampleLibrary", ok);

		// Multi-request session: only JSON-RPC lines on stdout, notifications silent.
		var input = new StringReader(
			"{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n\n" +
			"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n" +
			"{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"decompile_by_token\",\"arguments\":{\"token\":\"0xDEADBEEF\"}}}\n" +
			"{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"list_assemblies\",\"arguments\":{}}}\n");
		var output = new StringWriter();
		var exitCode = await server.RunAsync(input, output);
		Assert.Equal(0, exitCode);
		var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		Assert.Equal(3, lines.Length);
		foreach (var line in lines)
		{
			using var doc = JsonDocument.Parse(line);
			Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
		}
		using var errorResponse = JsonDocument.Parse(lines[1]);
		Assert.True(errorResponse.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
		using var okResponse = JsonDocument.Parse(lines[2]);
		Assert.False(okResponse.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
	}

	private sealed class CollectibleLoadContext : AssemblyLoadContext
	{
		public CollectibleLoadContext() : base(isCollectible: true)
		{
		}
	}
}
