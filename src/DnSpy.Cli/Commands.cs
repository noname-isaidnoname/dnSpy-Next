using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Cli;

internal sealed class CliUsageException : Exception
{
	public CliUsageException(string message) : base(message) { }
}

internal sealed class CliOperationException : Exception
{
	public CliOperationException(string message) : base(message) { }
}

internal static class ArgParsing
{
	public static bool TryOption(string arg, out string name, out string? inlineValue)
	{
		inlineValue = null;
		if (arg == "-o")
		{
			name = "-o";
			return true;
		}
		if (arg == "-h")
		{
			name = "--help";
			return true;
		}
		if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length <= 2)
		{
			name = "";
			return false;
		}
		var equals = arg.IndexOf('=');
		if (equals > 0)
		{
			name = arg[..equals];
			inlineValue = arg[(equals + 1)..];
		}
		else
		{
			name = arg;
		}
		return true;
	}

	public static string RequireValue(string[] args, ref int index, string option, string? inlineValue)
	{
		if (inlineValue is not null)
			return inlineValue;
		if (index + 1 >= args.Length)
			throw new CliUsageException($"Option '{option}' requires a value.");
		index++;
		return args[index];
	}

	public static void RejectInlineValue(string option, string? inlineValue)
	{
		if (inlineValue is not null)
			throw new CliUsageException($"Option '{option}' does not take a value.");
	}
}

internal static class Commands
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	public static int Info(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		var json = false;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--json":
						ArgParsing.RejectInlineValue(name, inline);
						json = true;
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'info'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var assemblyPath = RequirePositionals(positionals, 1, "info", "<assembly>")[0];
		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);
		var summary = workspace.Metadata.GetSummary(assembly);
		var mvid = assembly.Mvid != Guid.Empty ? assembly.Mvid.ToString() : summary.Mvid;

		if (json)
		{
			WriteJson(new
			{
				name = summary.Name,
				version = summary.Version,
				path = assembly.Path,
				moduleName = assembly.ModuleName,
				assemblyFullName = assembly.FullAssemblyName,
				runtimeVersion = summary.RuntimeVersion,
				architecture = summary.Architecture,
				moduleKind = summary.ModuleKind,
				mvid = mvid,
				fileSize = summary.FileSize,
				typeCount = summary.TypeCount,
				methodCount = summary.MethodCount,
				fieldCount = summary.FieldCount,
				propertyCount = summary.PropertyCount,
				eventCount = summary.EventCount,
				referenceCount = summary.AssemblyReferenceCount,
				resourceCount = summary.ResourceCount,
				hasStrongName = summary.HasStrongName,
				hasDebugDirectory = summary.HasDebugDirectory,
				entryPoint = summary.EntryPoint,
				targetFramework = summary.TargetFramework,
			});
			return 0;
		}

		Console.WriteLine($"Name:             {summary.Name}");
		Console.WriteLine($"Version:          {summary.Version}");
		Console.WriteLine($"Path:             {assembly.Path}");
		Console.WriteLine($"Assembly:         {assembly.FullAssemblyName}");
		Console.WriteLine($"Module:           {assembly.ModuleName}");
		Console.WriteLine($"Runtime:          {summary.RuntimeVersion}");
		Console.WriteLine($"Architecture:     {summary.Architecture}");
		Console.WriteLine($"Module kind:      {summary.ModuleKind}");
		Console.WriteLine($"MVID:             {mvid}");
		Console.WriteLine($"File size:        {summary.FileSize.ToString("N0", CultureInfo.InvariantCulture)} bytes");
		Console.WriteLine($"Target framework: {summary.TargetFramework ?? "(unknown)"}");
		Console.WriteLine($"Entry point:      {summary.EntryPoint ?? "(none)"}");
		Console.WriteLine($"Strong name:      {(summary.HasStrongName ? "yes" : "no")}");
		Console.WriteLine($"Debug directory:  {(summary.HasDebugDirectory ? "yes" : "no")}");
		Console.WriteLine($"Types:            {summary.TypeCount}");
		Console.WriteLine($"Methods:          {summary.MethodCount}");
		Console.WriteLine($"Fields:           {summary.FieldCount}");
		Console.WriteLine($"Properties:       {summary.PropertyCount}");
		Console.WriteLine($"Events:           {summary.EventCount}");
		Console.WriteLine($"References:       {summary.AssemblyReferenceCount}");
		Console.WriteLine($"Resources:        {summary.ResourceCount}");
		return 0;
	}

	public static int List(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		var listTypes = false;
		var listMembers = false;
		string? namespaceFilter = null;
		string? searchFilter = null;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--types":
						ArgParsing.RejectInlineValue(name, inline);
						listTypes = true;
						break;
					case "--members":
						ArgParsing.RejectInlineValue(name, inline);
						listMembers = true;
						break;
					case "--namespace":
						namespaceFilter = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--search":
						searchFilter = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'list'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		if (listTypes && listMembers)
			throw new CliUsageException("Options '--types' and '--members' are mutually exclusive.");
		var assemblyPath = RequirePositionals(positionals, 1, "list", "<assembly>")[0];
		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);

		var types = assembly.Module.GetTypes()
			.OrderBy(t => DisplayFormatter.FormatTypeDefFullName(t), StringComparer.OrdinalIgnoreCase)
			.ThenBy(t => DisplayFormatter.FormatTypeDefFullName(t), StringComparer.Ordinal)
			.ToList();

		if (!listMembers)
		{
			var rows = new List<(string Label, string Text)>();
			foreach (var type in types)
			{
				if (!NamespaceMatches(type, namespaceFilter))
					continue;
				var fullName = DisplayFormatter.FormatTypeDefFullName(type);
				if (!MatchesSearch(searchFilter, fullName))
					continue;
				rows.Add((TargetResolver.GetTypeLabel(type), fullName));
			}
			WriteRows(rows);
			return 0;
		}
		else
		{
			var rows = new List<(int Order, string Label, string Text, string SortKey)>();
			foreach (var type in types)
			{
				if (!NamespaceMatches(type, namespaceFilter))
					continue;
				var typeFull = DisplayFormatter.FormatTypeDefFullName(type);
				foreach (var field in type.Fields)
				{
					var text = $"{typeFull}::{DisplayFormatter.FormatField(field)}";
					if (MatchesSearch(searchFilter, text))
						rows.Add((0, "field", text, $"{typeFull}\0field\0{field.Name?.String}"));
				}
				foreach (var property in type.Properties)
				{
					var text = $"{typeFull}::{DisplayFormatter.FormatProperty(property)}";
					if (MatchesSearch(searchFilter, text))
						rows.Add((1, "property", text, $"{typeFull}\0property\0{property.Name?.String}"));
				}
				foreach (var evt in type.Events)
				{
					var text = $"{typeFull}::{DisplayFormatter.FormatEvent(evt)}";
					if (MatchesSearch(searchFilter, text))
						rows.Add((2, "event", text, $"{typeFull}\0event\0{evt.Name?.String}"));
				}
				foreach (var method in type.Methods)
				{
					var display = Formatting.FormatMethodSignature(method);
					var text = $"{typeFull}::{display}";
					if (MatchesSearch(searchFilter, text))
						rows.Add((3, "method", text, $"{typeFull}\0method\0{display}"));
				}
			}
			var ordered = rows
				.OrderBy(r => r.Text[..r.Text.IndexOf("::", StringComparison.Ordinal)], StringComparer.OrdinalIgnoreCase)
				.ThenBy(r => r.Text[..r.Text.IndexOf("::", StringComparison.Ordinal)], StringComparer.Ordinal)
				.ThenBy(r => r.Order)
				.ThenBy(r => r.SortKey, StringComparer.OrdinalIgnoreCase)
				.ThenBy(r => r.SortKey, StringComparer.Ordinal)
				.Select(r => (r.Label, r.Text))
				.ToList();
			WriteRows(ordered);
			return 0;
		}
	}

	public static int Decompile(string[] args, DecompilerLanguage language)
	{
		var commandName = language == DecompilerLanguage.CSharp ? "decompile" : "il";
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		string? typeTarget = null;
		string? methodTarget = null;
		string? tokenTarget = null;
		string? output = null;
		var whole = false;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--type":
						if (typeTarget is not null)
							throw new CliUsageException("Option '--type' was specified more than once.");
						typeTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--method":
						if (methodTarget is not null)
							throw new CliUsageException("Option '--method' was specified more than once.");
						methodTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--token":
						if (tokenTarget is not null)
							throw new CliUsageException("Option '--token' was specified more than once.");
						tokenTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--whole":
						ArgParsing.RejectInlineValue(name, inline);
						whole = true;
						break;
					case "-o":
					case "--output":
						output = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for '{commandName}'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var targetCount = (typeTarget is not null ? 1 : 0) + (methodTarget is not null ? 1 : 0) +
			(tokenTarget is not null ? 1 : 0) + (whole ? 1 : 0);
		if (targetCount == 0)
			throw new CliUsageException($"'{commandName}' requires one of --type, --method, --token, or --whole.");
		if (targetCount > 1)
			throw new CliUsageException($"Options --type, --method, --token, and --whole are mutually exclusive.");
		var assemblyPath = RequirePositionals(positionals, 1, commandName, "<assembly>")[0];

		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);
		DecompileResult result;
		if (whole)
		{
			result = workspace.Decompiler.DecompileAssembly(assembly, language);
		}
		else
		{
			ResolvedTarget target = typeTarget is not null
				? TargetResolver.ResolveType(assembly, typeTarget)
				: methodTarget is not null
					? TargetResolver.ResolveMethod(assembly, methodTarget)
					: TargetResolver.ResolveToken(assembly, tokenTarget!);
			result = workspace.Decompiler.Decompile(assembly, target.Token, language);
		}

		WriteTextOutput(output, result.Text);
		if (result.Error is not null)
		{
			Console.Error.WriteLine($"error: {result.Error}");
			return 1;
		}
		return 0;
	}

	public static int Metadata(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		string? output = null;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "-o":
					case "--output":
						output = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'metadata'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var assemblyPath = RequirePositionals(positionals, 1, "metadata", "<assembly>")[0];
		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);
		var text = workspace.Metadata.FormatAssembly(assembly);
		WriteTextOutput(output, text);
		return 0;
	}

	public static int Search(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		string? kindText = null;
		var matchCase = false;
		var useRegex = false;
		var wholeWord = false;
		var json = false;
		var limit = 2000;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--kind":
						kindText = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--case":
						ArgParsing.RejectInlineValue(name, inline);
						matchCase = true;
						break;
					case "--regex":
						ArgParsing.RejectInlineValue(name, inline);
						useRegex = true;
						break;
					case "--whole":
						ArgParsing.RejectInlineValue(name, inline);
						wholeWord = true;
						break;
					case "--limit":
						var limitText = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(limitText, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit <= 0)
							throw new CliUsageException($"Invalid --limit value '{limitText}': expected a positive integer.");
						break;
					case "--json":
						ArgParsing.RejectInlineValue(name, inline);
						json = true;
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'search'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var required = RequirePositionals(positionals, 2, "search", "<assembly>", "<query>");
		var kind = SearchKind.All;
		if (kindText is not null)
		{
			kind = kindText.ToLowerInvariant() switch
			{
				"all" => SearchKind.All,
				"types" => SearchKind.Types,
				"members" => SearchKind.Members,
				"strings" => SearchKind.Strings,
				_ => throw new CliUsageException($"Invalid --kind value '{kindText}': expected all, types, members, or strings."),
			};
		}

		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, required[0], asmPaths);
		var options = new SearchOptions(required[1], kind, matchCase, useRegex, wholeWord, limit)
		{
			Assembly = assembly,
		};
		var service = new AssemblySearchService();
		var response = service.Search(workspace, options);
		var elapsedMs = Math.Round(response.Elapsed.TotalMilliseconds, 2);

		if (response.Error is not null)
		{
			if (json)
			{
				WriteJson(new
				{
					totalCount = response.TotalCount,
					elapsedMs,
					truncated = response.Truncated,
					error = response.Error,
					results = Array.Empty<object>(),
				});
			}
			Console.Error.WriteLine($"error: {response.Error}");
			return 1;
		}

		if (json)
		{
			var results = response.Results.Select(r => new
			{
				assembly = r.Assembly.Name,
				kind = r.KindLabel,
				token = TargetResolver.FormatToken(r.Token),
				title = r.Kind == SearchResultKind.String ? r.Title : Formatting.CleanSignature(r.Title),
				subtitle = r.Kind == SearchResultKind.String ? r.Subtitle : Formatting.CleanSignature(r.Subtitle),
				detail = r.Detail,
			}).ToList();
			WriteJson(new
			{
				totalCount = response.TotalCount,
				elapsedMs,
				truncated = response.Truncated,
				error = (string?)null,
				results,
			});
			return 0;
		}

		foreach (var result in response.Results)
		{
			var isString = result.Kind == SearchResultKind.String;
			var cleanTitle = isString ? result.Title : Formatting.CleanSignature(result.Title);
			var title = isString ? $"\"{cleanTitle}\"" : cleanTitle;
			var subtitle = isString ? result.Subtitle : Formatting.CleanSignature(result.Subtitle);
			var line = $"{result.KindLabel,-8} {title} — {subtitle}";
			if (!string.IsNullOrEmpty(result.Detail))
				line += $" [{result.Detail}]";
			Console.WriteLine(line);
		}
		var ms = elapsedMs.ToString("0.##", CultureInfo.InvariantCulture);
		var suffix = response.Truncated ? " (truncated)" : "";
		Console.WriteLine($"{response.Results.Count} match(es) in {ms} ms{suffix}");
		return 0;
	}

	public static int Analyze(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		var json = false;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--json":
						ArgParsing.RejectInlineValue(name, inline);
						json = true;
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'analyze'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var required = RequirePositionals(positionals, 2, "analyze", "<assembly>", "<target>");
		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, required[0], asmPaths);
		var node = TargetResolver.ResolveAnalyzeNode(assembly, required[1]);
		var analyzer = new AssemblyAnalyzer();
		var result = analyzer.Analyze(workspace, node);
		var elapsedMs = Math.Round(result.Elapsed.TotalMilliseconds, 2);

		if (json)
		{
			var groups = result.Groups.Select(g => new
			{
				title = g.Title,
				count = g.Items.Count,
				items = g.Items.Select(item => new
				{
					kind = JsonNamingPolicy.CamelCase.ConvertName(item.Kind.ToString()),
					title = Formatting.CleanSignature(item.Title),
					subtitle = Formatting.CleanSignature(item.Subtitle),
					token = TargetResolver.FormatToken(item.Token),
					assembly = item.Assembly.Name,
					isLocal = item.IsLocal,
				}).ToList(),
			}).ToList();
			WriteJson(new
			{
				target = Formatting.CleanSignature(result.TargetTitle),
				summary = result.Summary,
				elapsedMs,
				groups,
			});
			return 0;
		}

		Console.WriteLine($"Target: {Formatting.CleanSignature(result.TargetTitle)}");
		Console.WriteLine($"Summary: {result.Summary}");
		foreach (var group in result.Groups)
		{
			Console.WriteLine();
			var header = group.Title;
			if (!header.Contains($"({group.Items.Count})", StringComparison.Ordinal))
				header = $"{header} ({group.Items.Count})";
			Console.WriteLine(header);
			foreach (var item in group.Items)
				Console.WriteLine($"  {Formatting.CleanSignature(item.Title)} — {Formatting.CleanSignature(item.Subtitle)}");
		}
		return 0;
	}

	public static int Export(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		string? outputDirectory = null;
		var noResources = false;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "-o":
					case "--output":
						outputDirectory = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--no-resources":
						ArgParsing.RejectInlineValue(name, inline);
						noResources = true;
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'export'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		if (string.IsNullOrWhiteSpace(outputDirectory))
			throw new CliUsageException("'export' requires -o <directory>.");
		var assemblyPath = RequirePositionals(positionals, 1, "export", "<assembly>")[0];

		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);
		var exporter = new ProjectExporter();
		ExportResult result;
		try
		{
			result = exporter.Export(assembly, new ExportOptions(outputDirectory, IncludeResources: !noResources, IncludeDebugInfo: true));
		}
		catch (InvalidOperationException ex)
		{
			throw new CliOperationException(ex.Message);
		}
		catch (IOException ex)
		{
			throw new CliOperationException($"Export failed: {ex.Message}");
		}
		catch (UnauthorizedAccessException ex)
		{
			throw new CliOperationException($"Export failed: {ex.Message}");
		}

		if (result.Errors.Count > 0)
		{
			foreach (var error in result.Errors)
				Console.Error.WriteLine($"error: {error}");
			return 1;
		}

		Console.WriteLine($"Exported {assembly.Name} to {result.ProjectDirectory} ({result.Files.Count} files)");
		if (!string.IsNullOrEmpty(result.ProjectFile))
			Console.WriteLine($"Project: {result.ProjectFile}");
		return 0;
	}

	public static int Tokens(string[] args)
	{
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		string? typeTarget = null;
		var endOfOptions = false;
		for (var i = 0; i < args.Length; i++)
		{
			var arg = args[i];
			if (!endOfOptions && arg == "--")
			{
				endOfOptions = true;
				continue;
			}
			if (!endOfOptions && ArgParsing.TryOption(arg, out var name, out var inline))
			{
				switch (name)
				{
					case "--type":
						typeTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--asm-path":
						asmPaths.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					default:
						throw new CliUsageException($"Unknown option '{name}' for 'tokens'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var assemblyPath = RequirePositionals(positionals, 1, "tokens", "<assembly>")[0];
		using var workspace = new AssemblyWorkspace();
		var assembly = LoadAssembly(workspace, assemblyPath, asmPaths);

		if (typeTarget is null)
		{
			var types = assembly.Module.GetTypes()
				.OrderBy(t => unchecked((uint)t.MDToken.Raw))
				.ToList();
			foreach (var type in types)
			{
				var token = unchecked((int)type.MDToken.Raw);
				Console.WriteLine($"{TargetResolver.FormatToken(token)}  Type  {DisplayFormatter.FormatTypeDefFullName(type)}");
			}
			return 0;
		}

		var targetType = TargetResolver.ResolveTypeDef(assembly, typeTarget);
		var members = new List<(uint Raw, string Kind, string Display)>();
		foreach (var field in targetType.Fields)
			members.Add((field.MDToken.Raw, "Field", DisplayFormatter.FormatField(field)));
		foreach (var property in targetType.Properties)
			members.Add((property.MDToken.Raw, "Property", DisplayFormatter.FormatProperty(property)));
		foreach (var evt in targetType.Events)
			members.Add((evt.MDToken.Raw, "Event", DisplayFormatter.FormatEvent(evt)));
		foreach (var method in targetType.Methods)
			members.Add((method.MDToken.Raw, "Method", Formatting.FormatMethodSignature(method)));
		foreach (var entry in members.OrderBy(m => m.Raw))
			Console.WriteLine($"{TargetResolver.FormatToken(unchecked((int)entry.Raw))}  {entry.Kind}  {entry.Display}");
		return 0;
	}

	private static LoadedAssembly LoadAssembly(AssemblyWorkspace workspace, string path, List<string> asmPaths)
	{
		try
		{
			return workspace.LoadAssembly(path, new AssemblyLoadOptions { SearchDirectories = asmPaths });
		}
		catch (FileNotFoundException ex)
		{
			throw new CliOperationException(ex.Message);
		}
		catch (DirectoryNotFoundException ex)
		{
			throw new CliOperationException(ex.Message);
		}
		catch (InvalidDataException ex)
		{
			throw new CliOperationException(ex.Message);
		}
		catch (BadImageFormatException ex)
		{
			throw new CliOperationException($"Could not load '{path}' as a .NET module: {ex.Message}");
		}
		catch (IOException ex)
		{
			throw new CliOperationException($"Could not read '{path}': {ex.Message}");
		}
		catch (UnauthorizedAccessException ex)
		{
			throw new CliOperationException($"Could not read '{path}': {ex.Message}");
		}
	}

	private static List<string> RequirePositionals(List<string> positionals, int count, string command, params string[] names)
	{
		if (positionals.Count < count)
		{
			var missing = names[positionals.Count];
			throw new CliUsageException($"'{command}' is missing required argument {missing}.");
		}
		if (positionals.Count > count)
			throw new CliUsageException($"'{command}' received unexpected argument '{positionals[count]}'.");
		return positionals;
	}

	private static bool NamespaceMatches(TypeDef type, string? namespaceFilter)
	{
		if (namespaceFilter is null)
			return true;
		var typeNamespace = TargetResolver.GetNamespace(type);
		if (namespaceFilter.Length == 0)
			return typeNamespace.Length == 0;
		return string.Equals(typeNamespace, namespaceFilter, StringComparison.Ordinal) ||
			typeNamespace.StartsWith(namespaceFilter + ".", StringComparison.Ordinal);
	}

	private static bool MatchesSearch(string? search, string text) =>
		string.IsNullOrEmpty(search) || text.Contains(search, StringComparison.OrdinalIgnoreCase);

	private static void WriteRows(List<(string Label, string Text)> rows)
	{
		if (rows.Count == 0)
			return;
		var width = rows.Max(r => r.Label.Length);
		foreach (var row in rows)
			Console.WriteLine($"{row.Label.PadRight(width)}  {row.Text}");
	}

	private static void WriteTextOutput(string? outputPath, string text)
	{
		if (string.IsNullOrEmpty(outputPath))
		{
			Console.Out.Write(text);
			if (!text.EndsWith('\n'))
				Console.Out.WriteLine();
			return;
		}
		var fullPath = Path.GetFullPath(outputPath);
		var directory = Path.GetDirectoryName(fullPath);
		if (!string.IsNullOrEmpty(directory))
			Directory.CreateDirectory(directory);
		var content = text.EndsWith('\n') ? text : text + "\n";
		File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		Console.WriteLine($"Wrote {fullPath}");
	}

	private static void WriteJson(object value)
	{
		Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
	}
}
