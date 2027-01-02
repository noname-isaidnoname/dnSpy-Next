using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using dnlib.DotNet;
using DnSpy.Core;
using DnSpy.Extensions;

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
		if (arg is "-o" or "-r" or "-l" or "-t")
		{
			name = arg;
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

/// <summary>
/// Parses the dnSpy.Console-style generated decompiler options (for example
/// <c>--no-async</c>, <c>--tokens</c>, <c>--member-order mpeft</c>, <c>--bytes</c>) and maps
/// them onto <see cref="DecompilerPreferences"/> properties alongside <c>--option key=value</c>.
/// </summary>
internal static class LegacyDecompilerOptions
{
	private static readonly Dictionary<string, string> CSharpBoolFlags = new(StringComparer.Ordinal)
	{
		["anon-methods"] = nameof(DecompilerPreferences.AnonymousMethods),
		["expr-trees"] = nameof(DecompilerPreferences.ExpressionTrees),
		["yield"] = nameof(DecompilerPreferences.YieldReturn),
		["async"] = nameof(DecompilerPreferences.AsyncAwait),
		["auto-props"] = nameof(DecompilerPreferences.AutomaticProperties),
		["auto-events"] = nameof(DecompilerPreferences.AutomaticEvents),
		["using-stmt"] = nameof(DecompilerPreferences.UsingStatement),
		["foreach-stmt"] = nameof(DecompilerPreferences.ForEachStatement),
		["lock-stmt"] = nameof(DecompilerPreferences.LockStatement),
		["switch-string"] = nameof(DecompilerPreferences.SwitchStatementOnString),
		["using-decl"] = nameof(DecompilerPreferences.UsingDeclarations),
		["query-expr"] = nameof(DecompilerPreferences.QueryExpressions),
		["ambig-full-names"] = nameof(DecompilerPreferences.FullyQualifyAmbiguousTypeNames),
		["full-names"] = nameof(DecompilerPreferences.FullyQualifyAllTypes),
		["use-debug-syms"] = nameof(DecompilerPreferences.UseDebugSymbols),
		["obj-inits"] = nameof(DecompilerPreferences.ObjectOrCollectionInitializers),
		["xml-doc"] = nameof(DecompilerPreferences.ShowXmlDocumentation),
		["remove-emtpy-ctors"] = nameof(DecompilerPreferences.RemoveEmptyDefaultConstructors),
		["remove-empty-ctors"] = nameof(DecompilerPreferences.RemoveEmptyDefaultConstructors),
		["inc-dec"] = nameof(DecompilerPreferences.IntroduceIncrementAndDecrement),
		["make-assign-expr"] = nameof(DecompilerPreferences.MakeAssignmentExpressions),
		["always-create-ex-var"] = nameof(DecompilerPreferences.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject),
		["tokens"] = nameof(DecompilerPreferences.ShowTokenAndRvaComments),
		["sort-members"] = nameof(DecompilerPreferences.SortMembers),
		["show-all"] = nameof(DecompilerPreferences.ForceShowAllMembers),
		["system-first"] = nameof(DecompilerPreferences.SortSystemUsingStatementsFirst),
		["sort-custom-attrs"] = nameof(DecompilerPreferences.SortCustomAttributes),
		["src-order"] = nameof(DecompilerPreferences.UseSourceCodeOrder),
		["field-initializers"] = nameof(DecompilerPreferences.AllowFieldInitializers),
		["one-ca-per-line"] = nameof(DecompilerPreferences.OneCustomAttributePerLine),
		["internal-modifier-type"] = nameof(DecompilerPreferences.TypeAddInternalModifier),
		["private-modifier-member"] = nameof(DecompilerPreferences.MemberAddPrivateModifier),
		["remove-new-delegate-class"] = nameof(DecompilerPreferences.RemoveNewDelegateClass),
		["hex"] = nameof(DecompilerPreferences.HexadecimalNumbers),
		["emit-calli-as-invoke"] = nameof(DecompilerPreferences.EmitCalliAsInvocationExpression),
		["insert-parentheses-for-readability"] = nameof(DecompilerPreferences.InsertParenthesesForReadability),
	};

	private static readonly Dictionary<string, string> IlBoolFlags = new(StringComparer.Ordinal)
	{
		["comments"] = nameof(DecompilerPreferences.ILShowILComments),
		["xml-doc"] = nameof(DecompilerPreferences.ILShowXmlDocumentation),
		["tokens"] = nameof(DecompilerPreferences.ILShowTokenAndRvaComments),
		["sort-members"] = nameof(DecompilerPreferences.ILSortMembers),
		["hex"] = nameof(DecompilerPreferences.ILHexadecimalNumbers),
	};

	private static readonly HashSet<string> ValueFlags = new(StringComparer.Ordinal)
	{
		"member-order",
		"max-array-elems",
		"max-string-length",
	};

	private static bool IsKnownBoolFlag(string name) =>
		CSharpBoolFlags.ContainsKey(name) || IlBoolFlags.ContainsKey(name) || name == "bytes" || name == "pdb-info";

	public static bool TryParseArgument(string[] args, ref int index, string optionName, string? inlineValue, out (string Name, string Value) parsed)
	{
		parsed = default;
		if (!optionName.StartsWith("--", StringComparison.Ordinal))
			return false;
		var raw = optionName[2..];
		var value = "true";
		var name = raw;
		if (raw.StartsWith("no-", StringComparison.Ordinal) && IsKnownBoolFlag(raw[3..]))
		{
			name = raw[3..];
			value = "false";
		}
		else if (raw.StartsWith("dont-", StringComparison.Ordinal) && IsKnownBoolFlag(raw[5..]))
		{
			name = raw[5..];
			value = "false";
		}
		if (IsKnownBoolFlag(name))
		{
			if (inlineValue is not null)
				throw new CliUsageException($"Option '{optionName}' does not take a value.");
			parsed = (name, value);
			return true;
		}
		if (ValueFlags.Contains(name))
		{
			var text = inlineValue;
			if (text is null)
			{
				if (index + 1 >= args.Length)
					throw new CliUsageException($"Option '{optionName}' requires a value.");
				text = args[++index];
			}
			parsed = (name, text);
			return true;
		}
		return false;
	}

	public static void Resolve(DecompilerLanguage language, IEnumerable<(string Name, string Value)> legacyOptions, List<(string Key, string Value)> options)
	{
		var isIl = language == DecompilerLanguage.IL;
		foreach (var (name, value) in legacyOptions)
		{
			if (name == "member-order")
			{
				if (isIl)
					throw new CliUsageException("Unknown option '--member-order' for IL.");
				options.Add(("member-order", value));
				continue;
			}
			if (name is "max-array-elems" or "max-string-length")
			{
				if (isIl && name == "max-array-elems")
					throw new CliUsageException("Unknown option '--max-array-elems' for IL.");
				if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
					throw new CliUsageException($"Invalid value '{value}' for option '--{name}'.");
				options.Add((isIl ? nameof(DecompilerPreferences.ILMaxStringLength) : name == "max-array-elems"
					? nameof(DecompilerPreferences.MaxArrayElements)
					: nameof(DecompilerPreferences.MaxStringLength), value));
				continue;
			}
			if (isIl && name == "bytes")
			{
				options.Add((nameof(DecompilerPreferences.ILShowInstructionBytes), value));
				options.Add((nameof(DecompilerPreferences.ILShowRawRVAOffsetAndBytes), value));
				continue;
			}
			if (isIl && name == "pdb-info")
			{
				options.Add((nameof(DecompilerPreferences.ILShowLineNumbersAndFilenames), value));
				options.Add((nameof(DecompilerPreferences.ILShowSequencePoints), value));
				continue;
			}
			var map = isIl ? IlBoolFlags : CSharpBoolFlags;
			if (!map.TryGetValue(name, out var propertyName))
				throw new CliUsageException($"Unknown option '--{name}' for {language}.");
			options.Add((propertyName, value));
		}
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
		var positionals = new List<string>();
		var asmPaths = new List<string>();
		var userGacPaths = new List<string>();
		var gacFiles = new List<string>();
		var decompilerOptions = new List<(string Key, string Value)>();
		var legacyOptions = new List<(string Name, string Value)>();
		string? typeTarget = null;
		string? methodTarget = null;
		string? fieldTarget = null;
		string? propertyTarget = null;
		string? eventTarget = null;
		string? tokenTarget = null;
		string? output = null;
		string? languageText = null;
		var whole = false;
		var useGac = true;
		var spaces = -1;
		var endOfOptions = false;
		var commandName = language switch
		{
			DecompilerLanguage.IL => "il",
			_ => "decompile",
		};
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
					case "-t":
						if (typeTarget is not null)
							throw new CliUsageException("Option '--type' was specified more than once.");
						typeTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--method":
						if (methodTarget is not null)
							throw new CliUsageException("Option '--method' was specified more than once.");
						methodTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--field":
						fieldTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--property":
						propertyTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--event":
						eventTarget = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--token":
					case "--md":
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
						asmPaths.AddRange(SplitPaths(ArgParsing.RequireValue(args, ref i, name, inline)));
						break;
					case "--user-gac":
						userGacPaths.AddRange(SplitPaths(ArgParsing.RequireValue(args, ref i, name, inline)));
						break;
					case "--no-gac":
						ArgParsing.RejectInlineValue(name, inline);
						useGac = false;
						break;
					case "--gac-file":
						gacFiles.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					case "-l":
					case "--lang":
						languageText = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--spaces":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out spaces) || spaces < 0 || spaces > 100)
							throw new CliUsageException("Invalid --spaces value: expected an integer between 0 and 100.");
						break;
					}
					case "--no-color":
					case "-r":
					case "--recursive":
					case "--sdk-project":
					case "--no-sln":
					case "--slnx":
					case "--no-resources":
					case "--no-resx":
					case "--no-baml":
					case "--no-stdlib":
						ArgParsing.RejectInlineValue(name, inline);
						break;
					case "--sln-name":
					{
						var slnName = ArgParsing.RequireValue(args, ref i, name, inline);
						if (Path.IsPathRooted(slnName))
							throw new CliUsageException($"Invalid solution name '{slnName}': must be relative.");
						break;
					}
					case "--vs":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vs) ||
							vs is not (2005 or 2008 or 2010 or 2012 or 2013 or 2015 or 2017 or 2019 or 2022))
							throw new CliUsageException($"Invalid Visual Studio version '{text}': expected 2005..2022.");
						break;
					}
					case "--project-guid":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!Guid.TryParse(text, out _))
							throw new CliUsageException($"Invalid project GUID '{text}'.");
						break;
					}
					case "--output-dir":
						// Baseline global export flag; accepted and ignored for member decompilation.
						ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--threads":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
							throw new CliUsageException($"Invalid --threads value '{text}'.");
						break;
					}
					case "--option":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						var eq = text.IndexOf('=');
						if (eq <= 0)
							throw new CliUsageException($"Invalid --option value '{text}': expected key=value.");
						decompilerOptions.Add((text[..eq].Trim(), text[(eq + 1)..].Trim()));
						break;
					}
					default:
						if (LegacyDecompilerOptions.TryParseArgument(args, ref i, name, inline, out var legacy))
						{
							legacyOptions.Add(legacy);
							break;
						}
						throw new CliUsageException($"Unknown option '{name}' for '{commandName}'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		if (languageText is not null)
		{
			language = ParseLanguage(languageText, allowIl: true);
			commandName = language switch { DecompilerLanguage.IL => "il", _ => "decompile" };
		}
		LegacyDecompilerOptions.Resolve(language, legacyOptions, decompilerOptions);

		var targetCount = (typeTarget is not null ? 1 : 0) + (methodTarget is not null ? 1 : 0) +
			(fieldTarget is not null ? 1 : 0) + (propertyTarget is not null ? 1 : 0) + (eventTarget is not null ? 1 : 0) +
			(tokenTarget is not null ? 1 : 0) + (whole ? 1 : 0);
		if (targetCount == 0)
			throw new CliUsageException($"'{commandName}' requires one of --type, --method, --field, --property, --event, --token/--md or --whole.");
		if (targetCount > 1)
			throw new CliUsageException($"Options --type, --method, --field, --property, --event, --token/--md and --whole are mutually exclusive.");
		if (positionals.Count == 0 && gacFiles.Count == 0)
			throw new CliUsageException($"'{commandName}' is missing required argument <assembly>.");
		if (positionals.Count > 1)
			throw new CliUsageException($"'{commandName}' received unexpected argument '{positionals[1]}'.");

		var searchDirs = new List<string>();
		foreach (var dir in asmPaths.Concat(userGacPaths))
			if (Directory.Exists(dir))
				searchDirs.Add(Path.GetFullPath(dir));
		AddDotNetSearchDirectories(searchDirs);

		using var workspace = new AssemblyWorkspace { UseClassicGac = useGac };
		workspace.Decompiler.Preferences.ILShowMetadataTokens = true;
		ApplyDecompilerOptions(workspace.Decompiler.Preferences, decompilerOptions);
		if (spaces > 0)
			workspace.Decompiler.Preferences.IndentationString = new string(' ', spaces);
		else if (spaces == 0)
			workspace.Decompiler.Preferences.IndentationString = "\t";

		LoadedAssembly assembly;
		if (positionals.Count == 1)
		{
			assembly = LoadAssembly(workspace, positionals[0], searchDirs);
		}
		else
		{
			var gacPath = ResolveGacFile(gacFiles[0], searchDirs, useGac);
			assembly = LoadAssembly(workspace, gacPath, searchDirs);
		}

		// --gac-file may be used together with an explicit assembly to add resolver search paths.
		foreach (var extra in gacFiles.Skip(positionals.Count == 0 ? 1 : 0))
		{
			var path = ResolveGacFile(extra, searchDirs, useGac);
			var dir = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
				workspace.LoadAssembly(path, new AssemblyLoadOptions { SearchDirectories = searchDirs });
		}

		DecompileResult result;
		if (whole)
		{
			result = workspace.Decompiler.DecompileAssembly(assembly, language);
		}
		else
		{
			ResolvedTarget target;
			if (typeTarget is not null)
				target = TargetResolver.ResolveType(assembly, typeTarget);
			else if (methodTarget is not null)
				target = TargetResolver.ResolveMethod(assembly, methodTarget);
			else if (fieldTarget is not null)
				target = TargetResolver.ResolveField(assembly, fieldTarget);
			else if (propertyTarget is not null)
				target = TargetResolver.ResolveProperty(assembly, propertyTarget);
			else if (eventTarget is not null)
				target = TargetResolver.ResolveEvent(assembly, eventTarget);
			else
				target = TargetResolver.ResolveToken(assembly, tokenTarget!);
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
		var analyzerExtension = CliExtensions.Get<IAnalyzerExtension>();
		var result = analyzerExtension is not null
			? analyzerExtension.Analyze(workspace, node)
			: new AssemblyAnalyzer().Analyze(workspace, node);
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
		var userGacPaths = new List<string>();
		var gacFiles = new List<string>();
		var decompilerOptions = new List<(string Key, string Value)>();
		var legacyOptions = new List<(string Name, string Value)>();
		string? outputDirectory = null;
		string? slnName = "solution.sln";
		string? languageText = null;
		var noSln = false;
		var useSlnx = false;
		var sdkProject = false;
		var noResources = false;
		var noResX = false;
		var noBaml = false;
		var useGac = true;
		var recursive = false;
		var addCorlibRef = true;
		var projectVersion = ProjectVersion.VS2010;
		Guid? projectGuid = null;
		var spaces = -1;
		var threads = 0;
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
					case "--output-dir":
						outputDirectory = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--sdk-project":
						ArgParsing.RejectInlineValue(name, inline);
						sdkProject = true;
						break;
					case "--no-sln":
						ArgParsing.RejectInlineValue(name, inline);
						noSln = true;
						break;
					case "--sln-name":
						slnName = ArgParsing.RequireValue(args, ref i, name, inline);
						if (Path.IsPathRooted(slnName))
							throw new CliUsageException($"Invalid solution name '{slnName}': must be relative.");
						break;
					case "--slnx":
						ArgParsing.RejectInlineValue(name, inline);
						useSlnx = true;
						break;
					case "--threads":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out threads))
							throw new CliUsageException($"Invalid --threads value '{text}'.");
						break;
					}
					case "--no-resources":
						ArgParsing.RejectInlineValue(name, inline);
						noResources = true;
						break;
					case "--no-resx":
						ArgParsing.RejectInlineValue(name, inline);
						noResX = true;
						break;
					case "--no-baml":
						ArgParsing.RejectInlineValue(name, inline);
						noBaml = true;
						break;
					case "--no-color":
						ArgParsing.RejectInlineValue(name, inline);
						break;
					case "--no-stdlib":
						ArgParsing.RejectInlineValue(name, inline);
						addCorlibRef = false;
						break;
					case "--user-gac":
						userGacPaths.AddRange(SplitPaths(ArgParsing.RequireValue(args, ref i, name, inline)));
						break;
					case "--no-gac":
						ArgParsing.RejectInlineValue(name, inline);
						useGac = false;
						break;
					case "--asm-path":
						asmPaths.AddRange(SplitPaths(ArgParsing.RequireValue(args, ref i, name, inline)));
						break;
					case "--gac-file":
						gacFiles.Add(ArgParsing.RequireValue(args, ref i, name, inline));
						break;
					case "--vs":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vs))
							throw new CliUsageException($"Invalid --vs version '{text}'.");
						projectVersion = vs switch
						{
							2005 => ProjectVersion.VS2005,
							2008 => ProjectVersion.VS2008,
							2010 => ProjectVersion.VS2010,
							2012 => ProjectVersion.VS2012,
							2013 => ProjectVersion.VS2013,
							2015 => ProjectVersion.VS2015,
							2017 => ProjectVersion.VS2017,
							2019 => ProjectVersion.VS2019,
							2022 => ProjectVersion.VS2022,
							_ => throw new CliUsageException($"Invalid Visual Studio version '{text}': expected 2005..2022."),
						};
						break;
					}
					case "--project-guid":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!Guid.TryParse(text, out var parsed))
							throw new CliUsageException($"Invalid project GUID '{text}'.");
						projectGuid = parsed;
						break;
					}
					case "-r":
					case "--recursive":
						ArgParsing.RejectInlineValue(name, inline);
						recursive = true;
						break;
					case "-l":
					case "--lang":
						languageText = ArgParsing.RequireValue(args, ref i, name, inline);
						break;
					case "--spaces":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out spaces) || spaces < 0 || spaces > 100)
							throw new CliUsageException("Invalid --spaces value: expected an integer between 0 and 100.");
						break;
					}
					case "--option":
					{
						var text = ArgParsing.RequireValue(args, ref i, name, inline);
						var eq = text.IndexOf('=');
						if (eq <= 0)
							throw new CliUsageException($"Invalid --option value '{text}': expected key=value.");
						decompilerOptions.Add((text[..eq].Trim(), text[(eq + 1)..].Trim()));
						break;
					}
					default:
						if (LegacyDecompilerOptions.TryParseArgument(args, ref i, name, inline, out var legacy))
						{
							legacyOptions.Add(legacy);
							break;
						}
						throw new CliUsageException($"Unknown option '{name}' for 'export'.");
				}
				continue;
			}
			positionals.Add(arg);
		}

		var exportLanguage = ProjectExportLanguage.CSharp;
		var decompilerLanguage = DecompilerLanguage.CSharp;
		if (languageText is not null)
		{
			var lang = ParseLanguage(languageText, allowIl: true);
			if (lang == DecompilerLanguage.IL)
				throw new CliUsageException("Project export does not support IL language.");
			exportLanguage = lang == DecompilerLanguage.VisualBasic ? ProjectExportLanguage.VisualBasic : ProjectExportLanguage.CSharp;
			decompilerLanguage = lang;
		}
		LegacyDecompilerOptions.Resolve(decompilerLanguage, legacyOptions, decompilerOptions);
		if (string.IsNullOrWhiteSpace(outputDirectory))
			throw new CliUsageException("'export' requires -o <directory>.");
		if (positionals.Count == 0 && gacFiles.Count == 0)
			throw new CliUsageException("'export' requires at least one assembly, directory, pattern or --gac-file.");

		var searchDirs = new List<string>();
		foreach (var dir in asmPaths.Concat(userGacPaths))
			if (Directory.Exists(dir))
				searchDirs.Add(Path.GetFullPath(dir));
		AddDotNetSearchDirectories(searchDirs);

		using var workspace = new AssemblyWorkspace { UseClassicGac = useGac };
		ApplyDecompilerOptions(workspace.Decompiler.Preferences, decompilerOptions);
		if (spaces > 0)
			workspace.Decompiler.Preferences.IndentationString = new string(' ', spaces);
		else if (spaces == 0)
			workspace.Decompiler.Preferences.IndentationString = "\t";
		var assemblies = new List<LoadedAssembly>();
		var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var input in positionals)
		{
			foreach (var file in EnumerateInputFiles(input, recursive))
			{
				LoadedAssembly assembly;
				try
				{
					assembly = workspace.LoadAssembly(file, new AssemblyLoadOptions { SearchDirectories = searchDirs });
				}
				catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException or UnauthorizedAccessException or ArgumentException)
				{
					Console.Error.WriteLine($"warning: skipped '{file}': {ex.Message}");
					continue;
				}
				if (seenPaths.Add(Path.GetFullPath(assembly.Path)))
					assemblies.Add(assembly);
			}
		}
		foreach (var gac in gacFiles)
		{
			var path = ResolveGacFile(gac, searchDirs, useGac);
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { SearchDirectories = searchDirs });
			if (seenPaths.Add(Path.GetFullPath(assembly.Path)))
				assemblies.Add(assembly);
		}
		if (assemblies.Count == 0)
			throw new CliOperationException("No .NET assemblies were found in the given inputs.");

		ProjectExportBamlDecompiler? bamlCallback = null;
		if (!noBaml && !noResources)
		{
			IBamlDecompilerExtension? baml = null;
			try { baml = CliExtensions.Get<IBamlDecompilerExtension>(); } catch { }
			baml ??= new DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension();
			var bamlDecompiler = baml;
			bamlCallback = (assembly, resourceName, entryName, bytes, ct) =>
			{
				try
				{
					var result = bamlDecompiler.DecompileBytes(bytes, assembly, ct);
					if (result.Success && !string.IsNullOrEmpty(result.Xaml))
						return ProjectExportBamlResult.Ok(result.Xaml, bamlDecompiler.ReferencedAssemblies);
					return ProjectExportBamlResult.Fail(result.Error ?? "BAML decompilation failed.");
				}
				catch (Exception ex)
				{
					return ProjectExportBamlResult.Fail(ex.Message);
				}
			};
		}

		string? solutionFilename = null;
		if (!noSln)
		{
			solutionFilename = useSlnx ? Path.ChangeExtension(slnName, ".slnx") : slnName;
		}
		var options = new ProjectExportOptions
		{
			TargetDirectory = outputDirectory,
			CreateSolution = !noSln,
			SolutionFilename = solutionFilename,
			ProjectVersion = projectVersion,
			UseSdkStyleProjectFormat = sdkProject,
			UnpackResources = !noResources,
			CreateResX = !noResX,
			DecompileXaml = !noBaml,
			BamlDecompiler = bamlCallback,
			ProjectGuid = projectGuid,
			UserGacPaths = userGacPaths.ToList(),
			DontReferenceStdLib = !addCorlibRef,
			IncludeDebugInfo = true,
			Language = exportLanguage,
			Preferences = workspace.Decompiler.Preferences,
			NumberOfThreads = threads,
		};

		var exporter = new ProjectExporter();
		ProjectExportResult result;
		try
		{
			result = exporter.Export(assemblies, options, progress: null, cancellationToken: default);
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

		foreach (var warning in result.Warnings)
			Console.Error.WriteLine($"warning: {warning}");
		if (result.Errors.Count > 0)
		{
			foreach (var error in result.Errors)
				Console.Error.WriteLine($"error: {error}");
			return 1;
		}

		var names = string.Join(", ", assemblies.Select(a => a.Name));
		Console.WriteLine($"Exported {names} to {result.ProjectDirectory} ({result.Files.Count} files)");
		foreach (var project in result.ProjectFiles)
			Console.WriteLine($"Project: {project}");
		if (!string.IsNullOrEmpty(result.SolutionFile))
			Console.WriteLine($"Solution: {result.SolutionFile}");
		return 0;
	}

	public static int Legacy(string[] args)
	{
		// Baseline dnSpy.Console style invocation: with -o and no member target it exports a project;
		// with a type/token target it decompiles to stdout.
		var hasTarget = args.Any(a => a is "-t" or "--type" or "--md" or "--token" or "--method" or "--field" or "--property" or "--event" or "--whole");
		if (hasTarget)
			return Decompile(args, DecompilerLanguage.CSharp);
		return Export(args);
	}

	private static DecompilerLanguage ParseLanguage(string text, bool allowIl)
	{
		if (Guid.TryParse((text ?? "").Trim(), out var guid))
		{
			if (guid == new Guid("F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0") ||
				guid == new Guid("4162DADA-67C3-4DE4-A5F3-6552C8353ECE"))
				return DecompilerLanguage.CSharp;
			if (guid == new Guid("B6849618-8239-4FBB-8DFF-D45EB023C193") ||
				guid == new Guid("BBA40092-76B2-4184-8E81-0F1E3ED14E72"))
				return DecompilerLanguage.VisualBasic;
			if (allowIl && (guid == new Guid("9EF276FD-3293-42A4-B48A-1D6A69086B3D") ||
				guid == new Guid("A4F35508-691F-4BD0-B74D-D5D5D1D0E8E6")))
				return DecompilerLanguage.IL;
		}
		var lang = (text ?? "").Trim().ToLowerInvariant();
		return lang switch
		{
			"csharp" or "cs" or "c#" => DecompilerLanguage.CSharp,
			"vb" or "visual basic" or "visualbasic" or "visualbasic.net" or "vb.net" => DecompilerLanguage.VisualBasic,
			"il" when allowIl => DecompilerLanguage.IL,
			"il" => throw new CliUsageException("Project export does not support IL language."),
			_ => throw new CliUsageException($"Unknown language '{text}': expected csharp, vb or il."),
		};
	}

	private static IEnumerable<string> SplitPaths(string value) =>
		value.Split(new[] { Path.PathSeparator, ';' }, StringSplitOptions.RemoveEmptyEntries);

	private static void AddDotNetSearchDirectories(List<string> searchDirs)
	{
		void Add(string? dir)
		{
			if (string.IsNullOrWhiteSpace(dir))
				return;
			try
			{
				var full = Path.GetFullPath(dir);
				if (Directory.Exists(full) && !searchDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
					searchDirs.Add(full);
			}
			catch { }
		}
		Add(Path.GetDirectoryName(typeof(object).Assembly.Location));
		try
		{
			var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
			if (!string.IsNullOrEmpty(runtimeDir))
				Add(Path.GetFullPath(Path.Combine(runtimeDir, "..")));
		}
		catch { }
	}

	private static string ResolveGacFile(string spec, List<string> searchDirs, bool useGac)
	{
		if (string.IsNullOrWhiteSpace(spec))
			throw new CliUsageException("--gac-file requires an assembly name.");
		var parsedName = spec.Trim();
		if (File.Exists(parsedName))
			return Path.GetFullPath(parsedName);
		var simpleName = parsedName;
		var comma = simpleName.IndexOf(',');
		var versionPart = "";
		if (comma >= 0)
		{
			foreach (var part in parsedName[(comma + 1)..].Split(',', StringSplitOptions.TrimEntries))
			{
				if (part.StartsWith("Version=", StringComparison.OrdinalIgnoreCase))
					versionPart = part["Version=".Length..].Trim();
			}
			simpleName = simpleName[..comma].Trim();
		}
		if (simpleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || simpleName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
			simpleName = Path.GetFileNameWithoutExtension(simpleName);
		var candidates = new List<string>();
		// --no-gac skips system GAC roots but still honors explicit --user-gac directories.
		var gacPath = ClassicGacCatalog.FindInGac(parsedName, searchDirs, includeSystemRoots: useGac);
		if (gacPath is not null)
			candidates.Add(gacPath);
		var isMscorlib = simpleName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase);
		if (simpleName.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
			simpleName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
			simpleName.Equals("netstandard", StringComparison.OrdinalIgnoreCase))
		{
			var core = typeof(object).Assembly.Location;
			if (!string.IsNullOrEmpty(core) && File.Exists(core))
				candidates.Add(core);
		}
		else if (isMscorlib && string.IsNullOrEmpty(versionPart))
		{
			// Simple-name mscorlib keeps the modern CoreLib alias; versioned classic .NET Framework
			// requests (mscorlib, Version=4.0.0.0) resolve to a classic GAC assembly instead.
			var core = typeof(object).Assembly.Location;
			if (!string.IsNullOrEmpty(core) && File.Exists(core))
				candidates.Add(core);
		}
		var classicMscorlibRequest = isMscorlib && !string.IsNullOrEmpty(versionPart);
		if (!classicMscorlibRequest)
		{
			void AddFlatCandidates(string dir)
			{
				foreach (var ext in new[] { ".dll", ".exe" })
				{
					try
					{
						var candidate = Path.Combine(dir, simpleName + ext);
						if (File.Exists(candidate) && AssemblyFileMatchesSpec(candidate, parsedName))
							candidates.Add(Path.GetFullPath(candidate));
					}
					catch { }
				}
			}
			foreach (var dir in searchDirs)
				AddFlatCandidates(dir);
			// Runtime assemblies are valid resolution targets on Linux (there is no GAC).
			try
			{
				var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
				if (!string.IsNullOrEmpty(runtimeDir))
					AddFlatCandidates(runtimeDir);
			}
			catch { }
		}
		var match = candidates.Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
		if (match is null)
			throw new CliOperationException($"Could not resolve GAC file '{spec}'" + (useGac ? "." : " (GAC disabled; pass --asm-path/--user-gac)."));
		return match;
	}

	private static bool AssemblyFileMatchesSpec(string candidate, string spec)
	{
		var parts = spec.Split(',', StringSplitOptions.TrimEntries);
		var simpleName = parts.Length > 0 ? parts[0] : "";
		if (simpleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || simpleName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
			simpleName = Path.GetFileNameWithoutExtension(simpleName);
		string? version = null;
		string? culture = null;
		var hasPublicKeyToken = false;
		string? publicKeyToken = null;
		foreach (var part in parts.Skip(1))
		{
			var eq = part.IndexOf('=');
			if (eq <= 0)
				continue;
			var key = part[..eq].Trim();
			var value = part[(eq + 1)..].Trim();
			if (key.Equals("Version", StringComparison.OrdinalIgnoreCase))
				version = value;
			else if (key.Equals("Culture", StringComparison.OrdinalIgnoreCase))
				culture = value.Equals("neutral", StringComparison.OrdinalIgnoreCase) ? "" : value;
			else if (key.Equals("PublicKeyToken", StringComparison.OrdinalIgnoreCase))
			{
				hasPublicKeyToken = true;
				publicKeyToken = value.Equals("null", StringComparison.OrdinalIgnoreCase) ? "" : value.ToLowerInvariant();
			}
		}
		try
		{
			var name = System.Reflection.AssemblyName.GetAssemblyName(candidate);
			if (!string.Equals(name.Name, simpleName, StringComparison.OrdinalIgnoreCase))
				return false;
			if (!string.IsNullOrEmpty(version))
			{
				if (name.Version is null || !Version.TryParse(version, out var requested))
					return false;
				var actual = name.Version;
				var same = actual.Major == requested.Major && actual.Minor == requested.Minor &&
					actual.Build == requested.Build && actual.Revision == requested.Revision;
				var sameMajor = actual.Major == requested.Major;
				var frameworkRedirect = requested.Major < 4 && actual.Major >= 4;
				if (!same && !sameMajor && !frameworkRedirect)
					return false;
			}
			if (culture is not null)
			{
				var actualCulture = string.IsNullOrWhiteSpace(name.CultureName) || name.CultureName.Equals("neutral", StringComparison.OrdinalIgnoreCase)
					? ""
					: name.CultureName;
				if (!string.Equals(actualCulture, culture, StringComparison.OrdinalIgnoreCase))
					return false;
			}
			if (hasPublicKeyToken)
			{
				var bytes = name.GetPublicKeyToken();
				var token = bytes is { Length: > 0 } ? Convert.ToHexString(bytes).ToLowerInvariant() : "";
				if (!string.Equals(token, publicKeyToken, StringComparison.OrdinalIgnoreCase))
					return false;
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static IEnumerable<string> EnumerateInputFiles(string input, bool recursive)
	{
		if (string.IsNullOrWhiteSpace(input))
			yield break;
		string full;
		try { full = Path.GetFullPath(input); }
		catch { yield break; }
		if (File.Exists(full))
		{
			yield return full;
			yield break;
		}
		if (Directory.Exists(full))
		{
			var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
			IEnumerable<string> files;
			try { files = Directory.EnumerateFiles(full, "*", option); }
			catch { yield break; }
			foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
			{
				var ext = Path.GetExtension(file);
				if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
					ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
					ext.Equals(".netmodule", StringComparison.OrdinalIgnoreCase))
					yield return file;
			}
			yield break;
		}
		// Wildcard pattern (e.g. dir/*.dll).
		var directory = Path.GetDirectoryName(full);
		var pattern = Path.GetFileName(full);
		if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory) && !string.IsNullOrEmpty(pattern))
		{
			var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
			IEnumerable<string> files;
			try { files = Directory.EnumerateFiles(directory, pattern, option); }
			catch { yield break; }
			foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
				yield return file;
		}
	}

	private static void ApplyDecompilerOptions(DecompilerPreferences preferences, IEnumerable<(string Key, string Value)> options)
	{
		foreach (var (key, value) in options)
		{
			var normalized = new string(key.Where(c => c != '-' && c != '_' && !char.IsWhiteSpace(c)).ToArray());
			if (string.Equals(normalized, "memberorder", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(normalized, "decompilationorder", StringComparison.OrdinalIgnoreCase))
			{
				var order = new int[5];
				if (value.Length != 5)
					throw new CliUsageException($"Invalid member order '{value}': expected 5 characters from t, f, e, p, m.");
				for (var i = 0; i < 5; i++)
				{
					order[i] = char.ToLowerInvariant(value[i]) switch
					{
						't' => 0,
						'f' => 1,
						'e' => 2,
						'p' => 3,
						'm' => 4,
						_ => throw new CliUsageException($"Invalid member order '{value}': expected 5 characters from t, f, e, p, m."),
					};
				}
				preferences.SetDecompilationOrder(order);
				continue;
			}
			var property = typeof(DecompilerPreferences).GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.FirstOrDefault(p => string.Equals(p.Name, normalized, StringComparison.OrdinalIgnoreCase));
			if (property is null || !property.CanWrite)
				throw new CliUsageException($"Unknown decompiler option '{key}'.");
			try
			{
				if (property.PropertyType == typeof(bool))
				{
					var parsed = value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" ||
						value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("on", StringComparison.OrdinalIgnoreCase);
					if (!parsed && !(value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0" ||
						value.Equals("no", StringComparison.OrdinalIgnoreCase) || value.Equals("off", StringComparison.OrdinalIgnoreCase)))
						throw new CliUsageException($"Invalid boolean value '{value}' for option '{key}'.");
					property.SetValue(preferences, parsed);
				}
				else if (property.PropertyType == typeof(int))
					property.SetValue(preferences, int.Parse(value, CultureInfo.InvariantCulture));
				else if (property.PropertyType == typeof(string))
					property.SetValue(preferences, value);
				else
					throw new CliUsageException($"Option '{key}' has unsupported type {property.PropertyType.Name}.");
			}
			catch (CliUsageException) { throw; }
			catch (Exception ex)
			{
				throw new CliUsageException($"Invalid value '{value}' for option '{key}': {ex.Message}");
			}
		}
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
