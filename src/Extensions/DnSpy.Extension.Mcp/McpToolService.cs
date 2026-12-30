using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.AsmEditor;

namespace DnSpy.Extension.Mcp;

/// <summary>Name, description and JSON Schema inputSchema for an MCP tool.</summary>
public sealed record McpToolDefinition(string Name, string Description, JsonObject InputSchema);

/// <summary>
/// Stateful MCP tool service. It owns an <see cref="AssemblyWorkspace"/>, loads assemblies on
/// demand and implements every analysis/editing tool exposed by the stdio server.
/// </summary>
public sealed partial class McpToolService : IDisposable
{
	private const int DefaultDecompileAssemblyMaxChars = 200_000;

	private readonly AssemblyWorkspace _workspace;
	private readonly AssemblySearchService _search = new();
	private readonly AssemblyAnalyzer _analyzer = new();
	private readonly AssemblyEditor _editor = new();
	private readonly ProjectExporter _exporter = new();
	private readonly List<McpToolDefinition> _definitions;
	private readonly IMcpApplicationHost? _appHost;
	private readonly bool _ownsWorkspace;

	public McpToolService() : this(null) { }

	public McpToolService(IMcpApplicationHost? appHost)
	{
		_appHost = appHost;
		_ownsWorkspace = appHost is null;
		_workspace = appHost?.Workspace ?? new AssemblyWorkspace();
		_appHost?.ConfigureDecompiler(_workspace.Decompiler);
		_definitions = CreateDefinitions();
		_definitions.AddRange(CreateAdditionalDefinitions());
	}

	public AssemblyWorkspace Workspace => _workspace;
	public IMcpApplicationHost? ApplicationHost => _appHost;

	public IReadOnlyList<McpToolDefinition> ToolDefinitions => _definitions;

	public bool IsKnownTool(string name) =>
		_definitions.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

	private static readonly HashSet<string> UiThreadTools = new(StringComparer.Ordinal)
	{
		"open_files", "open_assembly", "rename_symbol", "rename_symbol_by_token",
		"patch_method_il", "force_return", "nop_method", "revert_method_il", "save_assembly",
	};

	public Task<string> InvokeAsync(string name, JsonObject? arguments, CancellationToken cancellationToken = default)
	{
		if (_appHost is not null && UiThreadTools.Contains(name))
		{
			return Task.FromResult(_appHost.InvokeOnUiThread(() => InvokeCoreAsync(name, arguments, cancellationToken).GetAwaiter().GetResult()));
		}
		return InvokeCoreAsync(name, arguments, cancellationToken);
	}

	private async Task<string> InvokeCoreAsync(string name, JsonObject? arguments, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var args = arguments ?? new JsonObject();
		try
		{
			return name switch
			{
				"load_assembly" => LoadAssembly(args),
				"list_assemblies" => ListAssemblies(args),
				"list_types" => ListTypes(args),
				"list_members" => ListMembers(args),
				"decompile_type" => DecompileType(args, cancellationToken),
				"decompile_method" => DecompileMethod(args, cancellationToken),
				"disassemble_method" => DisassembleMethod(args, cancellationToken),
				"decompile_assembly" => DecompileAssembly(args, cancellationToken),
				"metadata" => Metadata(args),
				"search" => Search(args, cancellationToken),
				"analyze" => Analyze(args, cancellationToken),
				"find_strings" => FindStrings(args, cancellationToken),
				"rename_symbol" => RenameSymbol(args),
				"export_project" => ExportProject(args, cancellationToken),
				"assemble_il" => await AssembleIlAsync(args, cancellationToken).ConfigureAwait(false),
				"open_files" => OpenFiles(args),
				"open_assembly" => OpenAssembly(args),
				"get_assembly_info" => GetAssemblyInfo(args),
				"get_type_info" => GetTypeInfo(args),
				"get_type_fields" => GetTypeFields(args),
				"get_type_property" => GetTypeProperty(args),
				"list_methods" => ListMethods(args),
				"decompile_by_token" => DecompileByToken(args, cancellationToken),
				"search_types" => SearchTypes(args),
				"search_members" => SearchMembers(args),
				"find_callers" => FindCallers(args),
				"find_callees" => FindCallees(args),
				"find_references" => FindReferences(args),
				"find_overrides" => FindOverrides(args),
				"find_by_attribute" => FindByAttribute(args),
				"find_unity_messages" => FindUnityMessages(args),
				"find_path_to_type" => FindPathToType(args),
				"search_string_literals" => SearchStringLiterals(args),
				"list_string_constants" => ListStringConstants(args),
				"search_constants" => SearchConstants(args),
				"generate_harmony_patch" => GenerateHarmonyPatch(args),
				"generate_bepinex_plugin" => GenerateBepInExPlugin(args),
				"get_method_il" => GetMethodIL(args),
				"patch_method_il" => PatchMethodIL(args),
				"force_return" => ForceReturn(args),
				"nop_method" => NopMethod(args),
				"revert_method_il" => RevertMethodIL(args),
				"save_assembly" => SaveAssembly(args),
				"rename_symbol_by_token" => RenameSymbolByToken(args),
				_ => throw new McpToolException($"Unknown tool '{name}'."),
			};
		}
		catch (McpToolException)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			throw new McpToolException($"{name} failed: {ex.Message}", ex);
		}
	}

	public void Dispose()
	{
		if (_ownsWorkspace)
			_workspace.Dispose();
	}

	// ---------------------------------------------------------------------
	// Tool handlers
	// ---------------------------------------------------------------------

	private string LoadAssembly(JsonObject args)
	{
		var path = GetRequiredString(args, "path");
		if (!Path.IsPathRooted(path))
			path = Path.GetFullPath(path);
		var assembly = LoadAssemblyFile(path);
		var summary = _workspace.Metadata.GetSummary(assembly);
		return $"Loaded {assembly.Name} ({assembly.Version}) from {assembly.Path} — {summary.TypeCount} types, {summary.MethodCount} methods, {summary.FieldCount} fields, {summary.PropertyCount} properties, {summary.EventCount} events.";
	}

	private string ListAssemblies(JsonObject args)
	{
		var assemblies = _workspace.Assemblies;
		if (assemblies.Count == 0)
			return "No assemblies loaded. Use load_assembly with a path.";
		var nameFilter = GetOptionalSpecString(args, "name_filter");
		var matches = nameFilter is null ? (_ => true) : BuildStringMatcher(nameFilter);
		var sb = new StringBuilder();
		foreach (var assembly in assemblies
					 .Where(a => matches(a.Name))
					 .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
		{
			var summary = _workspace.Metadata.GetSummary(assembly);
			sb.AppendLine($"- {assembly.Name} ({assembly.Version}): {assembly.Path} — {summary.TypeCount} types, {summary.MethodCount} methods");
		}
		return sb.Length == 0 ? "No assemblies matched the filter." : sb.ToString().TrimEnd();
	}

	private string ListTypes(JsonObject args)
	{
		var assembly = ResolveAssemblyAlias(args, "assembly");
		var namespaceFilter = GetOptionalString(args, "namespace");
		var searchFilter = GetOptionalSpecString(args, "search");
		var kindFilter = GetOptionalSpecString(args, "kind");
		var namesOnly = GetOptionalBool(args, "names_only", false);
		var includeNested = GetOptionalBool(args, "include_nested", true);
		var baseTypeFilter = GetOptionalSpecString(args, "base_type");

		if (kindFilter is not null)
		{
			kindFilter = kindFilter.Trim().ToLowerInvariant();
			if (kindFilter is not ("all" or "type" or "class" or "interface" or "enum" or "struct" or "delegate"))
				throw new McpToolException($"Invalid kind '{kindFilter}': expected 'all', 'type', 'class', 'interface', 'enum', 'struct' or 'delegate'.");
		}

		var types = (includeNested ? assembly.Module.GetTypes() : assembly.Module.Types)
			.Where(t => !(t.IsGlobalModuleType && string.Equals(t.Name?.String, "<Module>", StringComparison.Ordinal)))
			.Where(t => NamespaceMatches(t, namespaceFilter))
			.Where(t => baseTypeFilter is null || InheritsFrom(t, baseTypeFilter))
			.Select(t => (Type: t, FullName: DisplayFormatter.FormatTypeDefFullName(t)))
			.Where(x =>
				string.IsNullOrEmpty(searchFilter) ||
				x.FullName.Contains(searchFilter, StringComparison.OrdinalIgnoreCase) ||
				DisplayFormatter.FormatTypeDefName(x.Type).Contains(searchFilter, StringComparison.OrdinalIgnoreCase))
			.Where(x => TypeKindMatches(x.Type, kindFilter))
			.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(x => x.FullName, StringComparer.Ordinal)
			.ToList();

		var (offset, pageSize) = args.TryGetPropertyValue("cursor", out var cursorNode) || args.TryGetPropertyValue("page_size", out _)
			? ResolvePageSize(args)
			: (0, int.MaxValue);
		var paged = offset >= 0 && offset <= types.Count
			? types.Skip(offset).Take(pageSize).ToList()
			: types.Take(0).ToList();
		var hasMore = offset + paged.Count < types.Count;

		if (types.Count == 0)
			return $"No types found in {assembly.Name}.";

		var sb = new StringBuilder();
		if (namesOnly)
		{
			foreach (var (_, fullName) in paged)
				sb.AppendLine(fullName);
		}
		else
		{
			foreach (var (type, fullName) in paged)
				sb.AppendLine($"{fullName} [{DescribeTypeKind(type)}]");
		}
		if (hasMore)
			sb.AppendLine($"Next cursor: {EncodeCursor(offset + paged.Count, pageSize)}");
		return sb.ToString().TrimEnd();
	}

	private static bool TypeKindMatches(TypeDef type, string? kind)
	{
		if (kind is null or "all" or "type")
			return true;
		return kind switch
		{
			"class" => type.IsClass && !type.IsValueType && !type.IsDelegate,
			"interface" => type.IsInterface,
			"enum" => type.IsEnum,
			"struct" => type.IsValueType && !type.IsEnum && !type.IsPrimitive,
			"delegate" => type.IsDelegate,
			_ => true,
		};
	}

	private string ListMembers(JsonObject args)
	{
		var assembly = ResolveAssembly(args);
		var type = McpTargetResolver.ResolveType(assembly, GetRequiredString(args, "type"));
		var typeFull = DisplayFormatter.FormatTypeDefFullName(type);
		var lines = new List<string>();

		foreach (var field in type.Fields.OrderBy(f => f.Name?.String, StringComparer.OrdinalIgnoreCase))
		{
			var token = unchecked((uint)field.MDToken.Raw);
			lines.Add($"field    0x{token:X8}  {typeFull}::{DisplayFormatter.FormatField(field)}");
		}
		foreach (var property in type.Properties.OrderBy(p => p.Name?.String, StringComparer.OrdinalIgnoreCase))
		{
			var token = unchecked((uint)property.MDToken.Raw);
			lines.Add($"property 0x{token:X8}  {typeFull}::{DisplayFormatter.FormatProperty(property)}");
		}
		foreach (var evt in type.Events.OrderBy(e => e.Name?.String, StringComparer.OrdinalIgnoreCase))
		{
			var token = unchecked((uint)evt.MDToken.Raw);
			lines.Add($"event    0x{token:X8}  {typeFull}::{DisplayFormatter.FormatEvent(evt)}");
		}
		foreach (var method in type.Methods
					 .OrderBy(m => m.Name?.String, StringComparer.OrdinalIgnoreCase)
					 .ThenBy(m => m.MDToken.Raw))
		{
			var token = unchecked((uint)method.MDToken.Raw);
			lines.Add($"method   0x{token:X8}  {typeFull}::{DisplayFormatter.FormatMethodSignature(method)}");
		}

		if (lines.Count == 0)
			return $"{typeFull} has no members.";
		return string.Join('\n', lines);
	}

	private string DecompileType(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssemblyAlias(args, "assembly");
		var type = McpTargetResolver.ResolveType(assembly, GetTypeSpec(args));
		var language = ParseLanguage(GetOptionalString(args, "language"));
		var result = _workspace.Decompiler.Decompile(assembly, unchecked((int)type.MDToken.Raw), language, cancellationToken);
		if (result.Error is not null)
			throw new McpToolException(result.Error);
		return result.Text;
	}

	private string DecompileMethod(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssemblyAlias(args, "assembly");
		var type = McpTargetResolver.ResolveType(assembly, GetTypeSpec(args));
		var method = HasAnyArgument(args, "method_token", "parameter_types", "method_name")
			? ResolveMethodForArgs(args, assembly, type)
			: McpTargetResolver.FindMethod(type, GetRequiredString(args, "method"));
		var language = ParseLanguage(GetOptionalString(args, "language"));
		var includeStateMachine = GetOptionalBool(args, "include_state_machine", true);
		var text = DecompileMethodText(assembly, method, includeStateMachine, language, cancellationToken);
		var matched = $"{DisplayFormatter.FormatTypeDefFullName(type)}::{DisplayFormatter.FormatMethodSignature(method)}";
		return $"// Matched: {matched}\n{text}";
	}

	private string DisassembleMethod(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssemblyAlias(args, "assembly");
		var type = McpTargetResolver.ResolveType(assembly, GetTypeSpec(args));
		var method = HasAnyArgument(args, "method_token", "parameter_types", "method_name")
			? ResolveMethodForArgs(args, assembly, type)
			: McpTargetResolver.FindMethod(type, GetRequiredString(args, "method"));
		var result = _workspace.Decompiler.Decompile(assembly, unchecked((int)method.MDToken.Raw), DecompilerLanguage.IL, cancellationToken);
		if (result.Error is not null)
			throw new McpToolException(result.Error);
		var matched = $"{DisplayFormatter.FormatTypeDefFullName(type)}::{DisplayFormatter.FormatMethodSignature(method)}";
		return $"// Matched: {matched}\n{result.Text}";
	}

	private string DecompileAssembly(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssembly(args);
		var language = ParseLanguage(GetOptionalString(args, "language"));
		var maxChars = GetOptionalInt(args, "maxChars", DefaultDecompileAssemblyMaxChars);
		if (maxChars <= 0)
			throw new McpToolException("Argument 'maxChars' must be a positive integer.");

		var result = _workspace.Decompiler.DecompileAssembly(assembly, language, cancellationToken);
		if (result.Error is not null)
			throw new McpToolException(result.Error);
		var text = result.Text;
		if (text.Length <= maxChars)
			return text;
		return text[..maxChars] +
			$"\n// ... output truncated at {maxChars} of {text.Length} chars; pass maxChars to raise the limit.";
	}

	private string Metadata(JsonObject args)
	{
		var assembly = ResolveAssembly(args);
		return _workspace.Metadata.FormatAssembly(assembly);
	}

	private string Search(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveOptionalAssembly(args);
		if (assembly is null && _workspace.Assemblies.Count == 0)
			throw new McpToolException("No assemblies loaded. Load one with load_assembly or pass the 'assembly' argument.");
		var query = GetRequiredString(args, "query");
		var kind = ParseSearchKind(GetOptionalString(args, "kind"));
		var matchCase = GetOptionalBool(args, "matchCase", false);
		var useRegex = GetOptionalBool(args, "regex", false);
		var wholeWord = GetOptionalBool(args, "wholeWord", false);
		var limit = GetOptionalInt(args, "limit", 2000);
		if (limit <= 0)
			throw new McpToolException("Argument 'limit' must be a positive integer.");

		var options = new SearchOptions(query, kind, matchCase, useRegex, wholeWord, limit)
		{
			Assembly = assembly,
		};
		var response = _search.Search(_workspace, options, cancellationToken);
		if (response.Error is not null)
			throw new McpToolException(response.Error);

		if (response.Results.Count == 0)
			return $"No results for '{query}'.";

		var sb = new StringBuilder();
		foreach (var category in new[] { "Types", "Members", "Strings" })
		{
			var group = response.Results
				.Where(r => SearchCategory(r.Kind) == category)
				.ToList();
			if (group.Count == 0)
				continue;
			if (sb.Length > 0)
				sb.AppendLine();
			sb.AppendLine($"{category}:");
			foreach (var result in group)
			{
				var token = "0x" + unchecked((uint)result.Token).ToString("X8", CultureInfo.InvariantCulture);
				var title = result.Kind == SearchResultKind.String
					? $"\"{result.Title}\""
					: CleanSignature(result.Title);
				var subtitle = CleanSignature(result.Subtitle);
				var line = $"  {result.KindLabel,-8} {token} {title} — {subtitle}";
				if (!string.IsNullOrEmpty(result.Detail))
					line += $" [{CleanSignature(result.Detail)}]";
				sb.AppendLine(line);
			}
		}
		sb.AppendLine();
		var ms = response.Elapsed.TotalMilliseconds.ToString("0.##", CultureInfo.InvariantCulture);
		var truncated = response.Truncated ? " (truncated)" : "";
		sb.Append($"{response.Results.Count} result(s) in {ms} ms{truncated}");
		return sb.ToString();
	}

	private string Analyze(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssembly(args);
		var node = McpTargetResolver.ResolveAnalyzeNode(assembly, GetRequiredString(args, "target"));
		var result = _analyzer.Analyze(_workspace, node, cancellationToken);
		var sb = new StringBuilder();
		sb.AppendLine($"Target: {CleanSignature(result.TargetTitle)}");
		sb.AppendLine($"Summary: {result.Summary}");
		foreach (var group in result.Groups)
		{
			sb.AppendLine();
			var header = group.Title;
			if (!header.Contains($"({group.Items.Count})", StringComparison.Ordinal))
				header = $"{header} ({group.Items.Count})";
			sb.AppendLine(header);
			if (group.Items.Count == 0)
			{
				sb.AppendLine("  (none)");
				continue;
			}
			foreach (var item in group.Items)
			{
				var token = item.Token != 0
					? "0x" + unchecked((uint)item.Token).ToString("X8", CultureInfo.InvariantCulture)
					: "external";
				sb.AppendLine($"  {token}  {CleanSignature(item.Title)} — {CleanSignature(item.Subtitle)}");
			}
		}
		return sb.ToString().TrimEnd();
	}

	private string FindStrings(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssembly(args);
		var query = GetRequiredString(args, "query");
		var matchCase = GetOptionalBool(args, "matchCase", false);
		var useRegex = GetOptionalBool(args, "regex", false);
		var wholeWord = GetOptionalBool(args, "wholeWord", false);
		var limit = GetOptionalInt(args, "limit", 2000);
		if (limit <= 0)
			throw new McpToolException("Argument 'limit' must be a positive integer.");

		var options = new SearchOptions(query, SearchKind.Strings, matchCase, useRegex, wholeWord, limit)
		{
			Assembly = assembly,
		};
		var response = _search.Search(_workspace, options, cancellationToken);
		if (response.Error is not null)
			throw new McpToolException(response.Error);

		if (response.Results.Count == 0)
			return $"No string literal matches for '{query}' in {assembly.Name}.";

		var sb = new StringBuilder();
		foreach (var hit in response.Results)
		{
			var ownerToken = "0x" + unchecked((uint)hit.Token).ToString("X8", CultureInfo.InvariantCulture);
			var detail = string.IsNullOrEmpty(hit.Detail) ? "" : $" ({CleanSignature(hit.Detail)})";
			sb.AppendLine($"{hit.KindLabel} {ownerToken} \"{hit.Title}\" — {CleanSignature(hit.Subtitle)}{detail}");
		}
		var ms = response.Elapsed.TotalMilliseconds.ToString("0.##", CultureInfo.InvariantCulture);
		var truncated = response.Truncated ? " (truncated)" : "";
		sb.Append($"{response.Results.Count} string hit(s) in {ms} ms{truncated}");
		return sb.ToString();
	}

	private string RenameSymbol(JsonObject args)
	{
		var assembly = ResolveAssembly(args);
		var target = GetRequiredString(args, "target");
		var newName = GetRequiredString(args, "new_name");
		var saveAs = GetOptionalString(args, "save_as");
		if (saveAs is not null && string.IsNullOrWhiteSpace(saveAs))
			throw new McpToolException("Argument 'save_as' cannot be empty.");

		var node = McpTargetResolver.ResolveRenameNode(assembly, target);
		RenameResult? captured = null;
		if (_appHost is not null)
		{
			_appHost.ApplyRename(assembly, node.Token, () => captured = _editor.Rename(node, newName), () => { }, "rename_symbol");
		}
		else
		{
			captured = _editor.Rename(node, newName);
		}
		var result = captured ?? RenameResult.Fail("Rename failed.");
		if (!result.Success)
			throw new McpToolException(result.Error ?? "Rename failed.");
		_appHost?.RefreshDecompiledViews(assembly, "rename_symbol");

		var kind = node.Kind.ToString().ToLowerInvariant();
		var sb = new StringBuilder();
		sb.Append($"Success: renamed {kind} '{result.OldName ?? node.DisplayName}' to '{result.NewName ?? newName.Trim()}'");
		if (saveAs is not null)
		{
			try
			{
				_editor.SaveAs(assembly, saveAs);
			}
			catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				throw new McpToolException($"Renamed in memory but saving to '{saveAs}' failed: {ex.Message}");
			}
			sb.Append($"\nSaved to {Path.GetFullPath(saveAs)}");
		}
		else
		{
			sb.Append("\nChanges are in memory only; pass save_as to write a new file.");
		}
		return sb.ToString();
	}

	private string ExportProject(JsonObject args, CancellationToken cancellationToken)
	{
		var assembly = ResolveAssembly(args);
		var directory = GetRequiredString(args, "directory");
		var unpackResources = GetOptionalBool(args, "unpackResources",
			GetOptionalBool(args, "includeResources", GetOptionalBool(args, "unpack_resources", true)));
		var createResX = GetOptionalBool(args, "createResX", GetOptionalBool(args, "create_resx", true));
		var decompileXaml = GetOptionalBool(args, "decompileXaml", GetOptionalBool(args, "decompile_xaml", true));
		var createSolution = GetOptionalBool(args, "createSolution", GetOptionalBool(args, "create_solution", true));
		var solutionFilename = GetOptionalString(args, "solutionFilename") ?? GetOptionalString(args, "sln_name") ?? "solution.sln";
		var sdkProject = GetOptionalBool(args, "sdkProject", GetOptionalBool(args, "sdk_project", false));
		var exportLanguageText = GetOptionalString(args, "language") ?? GetOptionalString(args, "lang");
		var exportLanguage = ProjectExportLanguage.CSharp;
		if (!string.IsNullOrWhiteSpace(exportLanguageText))
		{
			var parsedLanguage = ParseLanguage(exportLanguageText);
			if (parsedLanguage == DecompilerLanguage.IL)
				throw new McpToolException("Project export does not support IL language.");
			exportLanguage = parsedLanguage == DecompilerLanguage.VisualBasic ? ProjectExportLanguage.VisualBasic : ProjectExportLanguage.CSharp;
		}

		var baml = new DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension();
		ProjectExportBamlDecompiler? bamlCallback = null;
		if (decompileXaml)
		{
			bamlCallback = (asm, resourceName, entryName, bytes, ct) =>
			{
				try
				{
					var result = baml.DecompileBytes(bytes, asm, ct);
					if (result.Success && !string.IsNullOrEmpty(result.Xaml))
						return ProjectExportBamlResult.Ok(result.Xaml, ((DnSpy.Extensions.IBamlDecompilerExtension)baml).ReferencedAssemblies);
					return ProjectExportBamlResult.Fail(result.Error ?? "BAML decompilation failed.");
				}
				catch (Exception ex)
				{
					return ProjectExportBamlResult.Fail(ex.Message);
				}
			};
		}

		var options = new ProjectExportOptions
		{
			TargetDirectory = directory,
			CreateSolution = createSolution,
			SolutionFilename = createSolution ? solutionFilename : null,
			UnpackResources = unpackResources,
			CreateResX = createResX,
			DecompileXaml = decompileXaml,
			BamlDecompiler = bamlCallback,
			UseSdkStyleProjectFormat = sdkProject,
			Language = exportLanguage,
		};
		ProjectExportResult result;
		try
		{
			result = _exporter.Export(assembly, options, null, cancellationToken);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			throw new McpToolException($"Export failed: {ex.Message}");
		}

		// Preserve the single-module legacy layout (project directly in the target directory) while
		// still exporting through the options-driven multi-module exporter.
		try
		{
			directory = Path.GetFullPath(directory);
			if (result.ProjectFiles.Count == 1)
			{
				var nestedDir = Path.GetDirectoryName(result.ProjectFiles[0]);
				if (!string.IsNullOrEmpty(nestedDir) && !string.Equals(Path.GetFullPath(nestedDir), directory, StringComparison.OrdinalIgnoreCase))
				{
					foreach (var file in Directory.EnumerateFiles(nestedDir, "*", SearchOption.AllDirectories))
					{
						var relative = Path.GetRelativePath(nestedDir, file);
						var destination = Path.Combine(directory, relative);
						var destDir = Path.GetDirectoryName(destination);
						if (!string.IsNullOrEmpty(destDir))
							Directory.CreateDirectory(destDir);
						if (!File.Exists(destination))
							File.Copy(file, destination);
					}
				}
			}
		}
		catch
		{
			// layout compatibility copy is best effort
		}

		var projectFile = result.ProjectFiles.FirstOrDefault() ?? "";
		if (result.ProjectFiles.Count == 1)
		{
			var candidate = Path.Combine(Path.GetFullPath(directory), Path.GetFileName(result.ProjectFiles[0]));
			if (File.Exists(candidate))
				projectFile = candidate;
		}

		var sb = new StringBuilder();
		sb.AppendLine($"Exported {assembly.Name} to {result.ProjectDirectory}");
		sb.AppendLine($"Files: {result.Files.Count}");
		sb.AppendLine($"Project file: {(string.IsNullOrEmpty(projectFile) ? "(none)" : projectFile)}");
		if (!string.IsNullOrEmpty(result.SolutionFile))
			sb.AppendLine($"Solution file: {result.SolutionFile}");
		sb.AppendLine($"Errors: {result.Errors.Count}");
		foreach (var error in result.Errors)
			sb.AppendLine($"  {error}");
		foreach (var warning in result.Warnings)
			sb.AppendLine($"  warning: {warning}");
		return sb.ToString().TrimEnd();
	}

	private async Task<string> AssembleIlAsync(JsonObject args, CancellationToken cancellationToken)
	{
		var il = GetRequiredString(args, "il");
		var output = GetRequiredString(args, "output");
		var dll = GetOptionalBool(args, "dll", true);
		var service = new AsmEditorExtension().ILAssembly;
		var result = await service.AssembleAsync(il, output, dll, cancellationToken).ConfigureAwait(false);
		if (!result.Success)
			throw new McpToolException(result.Error ?? "IL assembly failed.");
		var sb = new StringBuilder();
		var ms = result.Elapsed.TotalMilliseconds.ToString("0.#", CultureInfo.InvariantCulture);
		sb.Append($"Assembled IL to {result.OutputPath ?? output} successfully in {ms} ms.");
		if (!string.IsNullOrWhiteSpace(result.Output))
			sb.Append('\n').Append(result.Output.TrimEnd());
		return sb.ToString();
	}

	// ---------------------------------------------------------------------
	// Assembly and argument helpers
	// ---------------------------------------------------------------------

	private LoadedAssembly ResolveAssembly(JsonObject args, string argumentName = "assembly")
	{
		var spec = TryGetNonEmptyString(args, argumentName);
		if (spec is null && argumentName == "assembly")
			spec = TryGetNonEmptyString(args, "assembly_name");
		if (spec is null)
			throw new McpToolException($"Missing required argument '{argumentName}'.");
		var loaded = _workspace.FindByName(spec);
		if (loaded is not null)
			return loaded;

		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(spec);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new McpToolException($"Invalid assembly path '{spec}': {ex.Message}");
		}

		loaded = _workspace.FindByPath(fullPath);
		if (loaded is not null)
			return loaded;
		if (File.Exists(fullPath))
			return LoadAssemblyFile(fullPath);

		throw new McpToolException($"Assembly '{spec}' is not loaded and no file exists at '{fullPath}'. Use load_assembly first or pass a valid assembly path.");
	}

	private LoadedAssembly? ResolveOptionalAssembly(JsonObject args)
	{
		var assemblySpec = TryGetNonEmptyString(args, "assembly") ?? TryGetNonEmptyString(args, "assembly_name");
		if (assemblySpec is null)
			return null;
		return ResolveAssembly(new JsonObject { ["assembly"] = assemblySpec });
	}

	private LoadedAssembly LoadAssemblyFile(string path)
	{
		try
		{
			if (_appHost is not null)
			{
				var opened = _appHost.OpenDocument(path);
				if (opened is not null)
					return opened;
			}
			return _workspace.LoadAssembly(path);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			throw new McpToolException($"Could not load assembly '{path}': {ex.Message}", ex);
		}
	}

	private static string GetRequiredString(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			throw new McpToolException($"Missing required argument '{name}'.");
		if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
			throw new McpToolException($"Argument '{name}' must be a string.");
		if (string.IsNullOrWhiteSpace(text))
			throw new McpToolException($"Argument '{name}' cannot be empty.");
		return text;
	}

	private static string? GetOptionalString(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return null;
		if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
			throw new McpToolException($"Argument '{name}' must be a string.");
		return text;
	}

	private static bool GetOptionalBool(JsonObject args, string name, bool defaultValue)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return defaultValue;
		if (node is JsonValue value && value.TryGetValue<bool>(out var result))
			return result;
		if (node is JsonValue stringValue && stringValue.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed))
			return parsed;
		throw new McpToolException($"Argument '{name}' must be a boolean.");
	}

	private static int GetOptionalInt(JsonObject args, string name, int defaultValue)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return defaultValue;
		if (node is JsonValue value)
		{
			if (value.TryGetValue<int>(out var intValue))
				return intValue;
			if (value.TryGetValue<long>(out var longValue) && longValue is >= int.MinValue and <= int.MaxValue)
				return (int)longValue;
			if (value.TryGetValue<string>(out var text) &&
				int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
				return parsed;
		}
		throw new McpToolException($"Argument '{name}' must be an integer.");
	}

	private static DecompilerLanguage ParseLanguage(string? languageText)
	{
		if (string.IsNullOrWhiteSpace(languageText))
			return DecompilerLanguage.CSharp;
		return languageText.Trim().ToLowerInvariant() switch
		{
			"csharp" or "cs" or "c#" => DecompilerLanguage.CSharp,
			"vb" or "visual basic" or "visualbasic" or "visualbasic.net" or "vb.net" => DecompilerLanguage.VisualBasic,
			"il" => DecompilerLanguage.IL,
			_ => throw new McpToolException($"Invalid language '{languageText}': expected 'csharp', 'vb' or 'il'."),
		};
	}

	private static SearchKind ParseSearchKind(string? kindText)
	{
		if (string.IsNullOrWhiteSpace(kindText))
			return SearchKind.All;
		return kindText.Trim().ToLowerInvariant() switch
		{
			"all" => SearchKind.All,
			"types" => SearchKind.Types,
			"members" => SearchKind.Members,
			"strings" => SearchKind.Strings,
			_ => throw new McpToolException($"Invalid kind '{kindText}': expected 'all', 'types', 'members' or 'strings'."),
		};
	}

	private static bool NamespaceMatches(TypeDef type, string? namespaceFilter)
	{
		if (namespaceFilter is null)
			return true;
		var typeNamespace = McpTargetResolver.GetNamespace(type);
		if (namespaceFilter.Length == 0)
			return typeNamespace.Length == 0;
		return string.Equals(typeNamespace, namespaceFilter, StringComparison.Ordinal) ||
			typeNamespace.StartsWith(namespaceFilter + ".", StringComparison.Ordinal);
	}

	private static string DescribeTypeKind(TypeDef type)
	{
		var kind = type.IsInterface ? "interface"
			: type.IsEnum ? "enum"
			: type.IsDelegate ? "delegate"
			: type.IsValueType ? "struct"
			: "class";
		var access = type.Visibility switch
		{
			TypeAttributes.Public or TypeAttributes.NestedPublic => "public",
			TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem or TypeAttributes.NestedFamANDAssem => "protected",
			TypeAttributes.NestedPrivate => "private",
			_ => "internal",
		};
		return $"{kind}/{access}";
	}

	private static string SearchCategory(SearchResultKind kind) => kind switch
	{
		SearchResultKind.Type => "Types",
		SearchResultKind.String => "Strings",
		_ => "Members",
	};

	private static string CleanSignature(string text) =>
		string.IsNullOrEmpty(text) || !text.Contains("(, ", StringComparison.Ordinal)
			? text
			: text.Replace("(, ", "(", StringComparison.Ordinal);

	// ---------------------------------------------------------------------
	// Tool definitions
	// ---------------------------------------------------------------------

	private static List<McpToolDefinition> CreateDefinitions() =>
	[
		new("load_assembly",
			"Load a .NET assembly from disk into the workspace so later tools can address it by short name or file name.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"path": { "type": "string", "description": "Path to the assembly (.dll or .exe) to load." }
			  },
			  "required": ["path"]
			}
			""")),
		new("list_assemblies",
			"List assemblies currently loaded in the MCP workspace with name, path and type/method counts.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"name_filter": { "type": "string", "description": "Optional case-insensitive substring or '*' wildcard filter on the assembly name." }
			  }
			}
			""")),
		new("list_types",
			"List types in a loaded assembly, optionally filtered by namespace (exact or parent prefix), name substring, kind, base type, and paginated with page_size/cursor. Also accepts assembly_name as an alias for assembly.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"assembly_name": { "type": "string", "description": "Alias for assembly." },
				"namespace": { "type": "string", "description": "Optional namespace filter (exact or parent prefix)." },
				"search": { "type": "string", "description": "Optional case-insensitive substring filter on type names." },
				"kind": { "type": "string", "enum": ["all", "type", "class", "interface", "enum", "struct", "delegate"], "description": "Optional type kind filter." },
				"include_nested": { "type": "boolean", "description": "Include nested types; defaults to true." },
				"base_type": { "type": "string", "description": "Optional base type name substring filter." },
				"names_only": { "type": "boolean", "description": "Return only full type names; defaults to false." },
				"page_size": { "type": "integer", "minimum": 1, "description": "Optional page size when paginating." },
				"cursor": { "type": "string", "description": "Optional pagination cursor from a previous call." }
			  },
			  "required": ["assembly"]
			}
			""")),
		new("list_members",
			"List fields, properties, events and methods of a type with their metadata tokens.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type": { "type": "string", "description": "Type full name, simple unique name or metadata token." }
			  },
			  "required": ["assembly", "type"]
			}
			""")),
		new("decompile_type",
			"Decompile a type to C# (default) or IL.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type": { "type": "string", "description": "Type full name, simple unique name or metadata token." },
				"language": { "type": "string", "enum": ["csharp", "vb", "il"], "description": "Output language; defaults to csharp." }
			  },
			  "required": ["assembly", "type"]
			}
			""")),
		new("decompile_method",
			"Decompile a method (matched by name, signature or metadata token) to C# (default) or IL.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type": { "type": "string", "description": "Declaring type full name, simple name or token." },
				"method": { "type": "string", "description": "Method name, signature like 'Name(int, string)', Type::Method or metadata token." },
				"language": { "type": "string", "enum": ["csharp", "vb", "il"], "description": "Output language; defaults to csharp." },
				"include_state_machine": { "type": "boolean", "description": "Append raw state-machine MoveNext body for async/iterator methods when decompiler cannot inline it; defaults to true." }
			  },
			  "required": ["assembly", "type", "method"]
			}
			""")),
		new("disassemble_method",
			"Disassemble a method to IL text.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"type": { "type": "string", "description": "Declaring type full name, simple name or token." },
				"method": { "type": "string", "description": "Method name, signature, Type::Method or metadata token." }
			  },
			  "required": ["assembly", "type", "method"]
			}
			""")),
		new("decompile_assembly",
			"Decompile the whole module to C# (default) or IL. Output is capped at 200000 chars by default.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"language": { "type": "string", "enum": ["csharp", "vb", "il"], "description": "Output language; defaults to csharp." },
				"maxChars": { "type": "integer", "minimum": 1, "description": "Optional maximum characters to return; defaults to 200000." }
			  },
			  "required": ["assembly"]
			}
			""")),
		new("metadata",
			"Return the full metadata overview of an assembly (headers, table counts, references, resources and attributes).",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." }
			  },
			  "required": ["assembly"]
			}
			""")),
		new("search",
			"Search types, members and string literals across one assembly or all loaded assemblies.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Optional assembly name, file name or path; omit to search every loaded assembly." },
				"query": { "type": "string", "description": "Text or regex to search for." },
				"kind": { "type": "string", "enum": ["all", "types", "members", "strings"], "description": "Entity kind filter; defaults to all." },
				"matchCase": { "type": "boolean", "description": "Use case-sensitive matching; defaults to false." },
				"regex": { "type": "boolean", "description": "Treat query as a regular expression; defaults to false." },
				"wholeWord": { "type": "boolean", "description": "Match whole words only; defaults to false." },
				"limit": { "type": "integer", "minimum": 1, "description": "Maximum results; defaults to 2000." }
			  },
			  "required": ["query"]
			}
			""")),
		new("analyze",
			"Analyze a type or member: callers, callees, field accesses, type references, hierarchy or members with metadata tokens.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"target": { "type": "string", "description": "Target as 'Type', 'Type::Member' or metadata token." }
			  },
			  "required": ["assembly", "target"]
			}
			""")),
		new("find_strings",
			"Find string literals in method bodies with owner method, IL offset and user string token.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"query": { "type": "string", "description": "Text or regex to find in string literals." },
				"matchCase": { "type": "boolean", "description": "Use case-sensitive matching; defaults to false." },
				"regex": { "type": "boolean", "description": "Treat query as a regular expression; defaults to false." },
				"wholeWord": { "type": "boolean", "description": "Match whole words only; defaults to false." },
				"limit": { "type": "integer", "minimum": 1, "description": "Maximum results; defaults to 2000." }
			  },
			  "required": ["assembly", "query"]
			}
			""")),
		new("rename_symbol",
			"Rename a type, member or namespace in a loaded assembly using Core AssemblyEditor, optionally saving to a new file.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"target": { "type": "string", "description": "Target as 'Type', 'Type::Member', 'Namespace' or metadata token." },
				"new_name": { "type": "string", "description": "New simple name (or new namespace for namespace targets)." },
				"save_as": { "type": "string", "description": "Optional output path to save the edited assembly to." }
			  },
			  "required": ["assembly", "target", "new_name"]
			}
			""")),
		new("export_project",
			"Export an assembly as a decompiled C# project into an empty or new directory.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"assembly": { "type": "string", "description": "Loaded assembly name, file name or path." },
				"directory": { "type": "string", "description": "Target directory." },
				"includeResources": { "type": "boolean", "description": "Legacy alias for unpackResources; defaults to true." },
				"unpackResources": { "type": "boolean", "description": "Extract embedded resources to files; defaults to true." },
				"createResX": { "type": "boolean", "description": "Convert .resources containers to .resx; defaults to true." },
				"decompileXaml": { "type": "boolean", "description": "Decompile BAML resources to XAML; defaults to true." },
				"language": { "type": "string", "enum": ["csharp", "vb"], "description": "Project language; defaults to csharp." }
			  },
			  "required": ["assembly", "directory"]
			}
			""")),
		new("assemble_il",
			"Assemble textual IL into a PE assembly using the AsmEditor extension's Microsoft ILAsm service.",
			Schema("""
			{
			  "type": "object",
			  "properties": {
				"il": { "type": "string", "description": "IL source text to assemble." },
				"output": { "type": "string", "description": "Output path for the assembled assembly." },
				"dll": { "type": "boolean", "description": "True for a DLL (default), false for an EXE." }
			  },
			  "required": ["il", "output"]
			}
			""")),
	];

	private static JsonObject Schema(string json) => (JsonObject)JsonNode.Parse(json)!;
}
