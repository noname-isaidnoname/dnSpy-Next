// Advanced search model and engine adapted from dnSpy's search settings/kinds (GPLv3, dnSpyEx).
// Supports baseline options (match any term, decompile resources, framework assemblies,
// compiler-generated members, locations/scoped type, implicit /regex/ and rich target kinds)
// while keeping the legacy SearchResult API untouched for CLI/extension compatibility.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>What kind of metadata/code entity the advanced search looks for.</summary>
public enum SearchTargetKind
{
	Any,
	Types,
	Members,
	Strings,
	Assembly,
	Module,
	Namespace,
	Type,
	Class,
	Interface,
	Struct,
	Enum,
	Delegate,
	GenericType,
	NonGenericType,
	Field,
	Method,
	Property,
	Event,
	Parameter,
	Local,
	ParameterOrLocal,
	Member,
	Resource,
	Literal,
	AssemblyRef,
	ModuleRef,
}

/// <summary>Result kind produced by <see cref="AssemblySearchService.SearchAdvanced"/>.</summary>
public enum AdvancedSearchResultKind
{
	Assembly,
	Module,
	Namespace,
	Type,
	Field,
	Method,
	Property,
	Event,
	Parameter,
	Local,
	Resource,
	String,
	Literal,
	AssemblyReference,
	ModuleReference,
}

/// <summary>One rich search hit. <see cref="Token"/> is the entity opened in the document area.</summary>
public sealed record AdvancedSearchResult(
	LoadedAssembly Assembly,
	AdvancedSearchResultKind Kind,
	int Token,
	string Title,
	string Subtitle,
	string? Detail = null,
	int? StringToken = null,
	string? ResourceName = null,
	string? FindText = null,
	int ILOffset = -1)
{
	public string KindLabel => Kind switch
	{
		AdvancedSearchResultKind.Assembly => "assembly",
		AdvancedSearchResultKind.Module => "module",
		AdvancedSearchResultKind.Namespace => "namespace",
		AdvancedSearchResultKind.Type => "type",
		AdvancedSearchResultKind.Field => "field",
		AdvancedSearchResultKind.Method => "method",
		AdvancedSearchResultKind.Property => "property",
		AdvancedSearchResultKind.Event => "event",
		AdvancedSearchResultKind.Parameter => "parameter",
		AdvancedSearchResultKind.Local => "local",
		AdvancedSearchResultKind.Resource => "resource",
		AdvancedSearchResultKind.String => "string",
		AdvancedSearchResultKind.Literal => "literal",
		AdvancedSearchResultKind.AssemblyReference => "assembly ref",
		AdvancedSearchResultKind.ModuleReference => "module ref",
		_ => "item",
	};

	/// <summary>Maps to the historical flat result kind for legacy consumers.</summary>
	public SearchResultKind LegacyKind => Kind switch
	{
		AdvancedSearchResultKind.Field => SearchResultKind.Field,
		AdvancedSearchResultKind.Method or AdvancedSearchResultKind.Parameter or AdvancedSearchResultKind.Local => SearchResultKind.Method,
		AdvancedSearchResultKind.Property => SearchResultKind.Property,
		AdvancedSearchResultKind.Event => SearchResultKind.Event,
		AdvancedSearchResultKind.String or AdvancedSearchResultKind.Literal or AdvancedSearchResultKind.Resource => SearchResultKind.String,
		_ => SearchResultKind.Type,
	};

	/// <summary>Converts this hit into the legacy flat <see cref="SearchResult"/> shape.</summary>
	public SearchResult ToLegacyResult() =>
		new(Assembly, LegacyKind, Token, Title, Subtitle, Detail, StringToken);
}

/// <summary>Options for the baseline-style advanced search.</summary>
public sealed class AdvancedSearchOptions
{
	public string Query { get; init; } = "";
	public SearchTargetKind Target { get; init; } = SearchTargetKind.Any;
	public bool MatchCase { get; init; }
	public bool UseRegex { get; init; }
	public bool WholeWord { get; init; }
	/// <summary>Baseline MatchAnySearchTerm: true matches any whitespace-separated term, false requires all terms.</summary>
	public bool MatchAnyTerm { get; init; }
	public bool DecompileResources { get; init; } = true;
	public bool SearchFrameworkAssemblies { get; init; } = true;
	public bool SearchCompilerGeneratedMembers { get; init; } = true;
	public int MaxResults { get; init; } = 10000;
	/// <summary>Search just this assembly (legacy scope).</summary>
	public LoadedAssembly? Assembly { get; init; }
	/// <summary>Explicit assembly set (selected files / same folder scopes).</summary>
	public IReadOnlyList<LoadedAssembly>? Assemblies { get; init; }
	/// <summary>When non-zero, only this type and its nested types are searched.</summary>
	public int TypeScopeToken { get; init; }
	public LoadedAssembly? TypeScopeAssembly { get; init; }
	public ModuleDef? Module { get; init; }
	/// <summary>
	/// Optional resource decompiler used when searching embedded BAML resources. Receives the
	/// owning assembly, resource name, element name (inside a .resources bundle), raw bytes and
	/// cancellation token; returns decompiled text (XAML/disassembly) or null when not applicable.
	/// </summary>
	public Func<LoadedAssembly, string, string?, byte[], CancellationToken, string?>? ResourceDecompiler { get; init; }
}

/// <summary>Outcome of <see cref="AssemblySearchService.SearchAdvanced"/>.</summary>
public sealed record AdvancedSearchResponse(
	IReadOnlyList<AdvancedSearchResult> Results,
	int TotalCount,
	TimeSpan Elapsed,
	string? Error = null,
	bool Truncated = false,
	int Limit = 0);

/// <summary>Classifies framework assemblies using public key tokens and runtime shared-framework paths
/// (adapted from dnSpy's FrameworkFileUtils behavior).</summary>
public static class FrameworkAssemblyDetector
{
	private static readonly HashSet<string> FrameworkTokens = new(StringComparer.OrdinalIgnoreCase)
	{
		"b77a5c561934e089", // ECMA / System.*
		"b03f5f7f11d50a3a", // Microsoft / .NET Framework
		"31bf3856ad364e35", // Microsoft signed
		"7cec85d7bea7798e", // .NET Core / System.Runtime
		"cc7b13ffcd2ddd51", // .NET Core
		"adb9793829ddae60", // ASP.NET Core
		"0738eb9f132ed756", // Mono
		"b03f5f7f11d50a3b",
	};

	private static readonly string RuntimeDirectory = GetRuntimeDirectory();

	private static string GetRuntimeDirectory()
	{
		try
		{
			var location = typeof(object).Assembly.Location;
			return string.IsNullOrEmpty(location) ? "" : Path.GetFullPath(Path.GetDirectoryName(location) ?? "");
		}
		catch
		{
			return "";
		}
	}

	public static bool IsFrameworkAssembly(LoadedAssembly assembly)
	{
		if (assembly is null)
			return false;
		return IsFrameworkAssembly(assembly.Path, assembly.Assembly);
	}

	public static bool IsFrameworkAssembly(string? path, AssemblyDef? assembly)
	{
		try
		{
			var token = assembly?.PublicKeyToken?.ToString();
			if (!string.IsNullOrEmpty(token) && FrameworkTokens.Contains(token))
				return true;
		}
		catch
		{
			// Ignore malformed public key tokens.
		}

		if (string.IsNullOrWhiteSpace(path))
			return false;

		string fullPath;
		try
		{
			fullPath = Path.GetFullPath(path);
		}
		catch
		{
			return false;
		}

		if (!string.IsNullOrEmpty(RuntimeDirectory))
		{
			if (fullPath.StartsWith(RuntimeDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		var normalized = fullPath.Replace('\\', '/');
		if (normalized.Contains("/shared/Microsoft.NETCore.App/", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/shared/Microsoft.AspNetCore.App/", StringComparison.OrdinalIgnoreCase) ||
			normalized.Contains("/shared/Microsoft.WindowsDesktop.App/", StringComparison.OrdinalIgnoreCase))
			return true;

		var name = assembly?.Name?.String ?? Path.GetFileNameWithoutExtension(fullPath);
		if (string.IsNullOrEmpty(name))
			return false;
		// System.* / Microsoft.* assemblies shipped alongside the runtime.
		if (string.Equals(Path.GetDirectoryName(fullPath), RuntimeDirectory, StringComparison.OrdinalIgnoreCase) &&
			(name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
			 name.Equals("System", StringComparison.OrdinalIgnoreCase) ||
			 name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
			 name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
			 name.Equals("netstandard", StringComparison.OrdinalIgnoreCase)))
			return true;
		return false;
	}
}

internal static class AdvancedSearchEngine
{
	private const int DefaultMaxResults = 10000;

	public static AdvancedSearchResponse Search(
		AssemblyWorkspace workspace,
		AdvancedSearchOptions options,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(options);

		var stopwatch = Stopwatch.StartNew();
		var query = options.Query ?? "";
		if (string.IsNullOrWhiteSpace(query))
			return new AdvancedSearchResponse(Array.Empty<AdvancedSearchResult>(), 0, stopwatch.Elapsed, Limit: options.MaxResults);

		var matchQuery = query;
		if (options.Target == SearchTargetKind.Literal)
		{
			var trimmedQuery = query.Trim();
			if (trimmedQuery.Length >= 2 && trimmedQuery[0] == '"' && trimmedQuery[^1] == '"')
				matchQuery = trimmedQuery[1..^1];
		}
		var matcher = AdvancedSearchMatcher.Create(matchQuery, options.MatchCase, options.WholeWord, options.UseRegex, options.MatchAnyTerm, out var regexError);
		if (matcher is null)
			return new AdvancedSearchResponse(Array.Empty<AdvancedSearchResult>(), 0, stopwatch.Elapsed, Error: regexError, Limit: options.MaxResults);

		var maxResults = options.MaxResults > 0 ? options.MaxResults : DefaultMaxResults;
		var assemblies = ResolveAssemblies(workspace, options);
		var results = new List<AdvancedSearchResult>(Math.Min(maxResults, 256));
		var truncated = false;

		bool Add(AdvancedSearchResult result)
		{
			if (results.Count >= maxResults)
			{
				truncated = true;
				return false;
			}
			results.Add(result);
			return true;
		}

		var scanner = new Scanner(options, matcher, Add, cancellationToken);
		scanner.Scan(assemblies);

		stopwatch.Stop();
		var total = truncated ? results.Count + 1 : results.Count;
		return new AdvancedSearchResponse(results, total, stopwatch.Elapsed, Error: null, Truncated: truncated, Limit: maxResults);
	}

	private static IReadOnlyList<LoadedAssembly> ResolveAssemblies(AssemblyWorkspace workspace, AdvancedSearchOptions options)
	{
		IEnumerable<LoadedAssembly> source;
		if (options.Assemblies is not null)
			source = options.Assemblies;
		else if (options.Assembly is not null)
			source = new[] { options.Assembly };
		else
			source = workspace.Assemblies;

		if (!options.SearchFrameworkAssemblies)
			source = source.Where(a => !FrameworkAssemblyDetector.IsFrameworkAssembly(a));
		return source.Distinct().ToArray();
	}

	private sealed class Scanner
	{
		private readonly AdvancedSearchOptions _options;
		private readonly AdvancedSearchMatcher _matcher;
		private readonly Func<AdvancedSearchResult, bool> _add;
		private readonly CancellationToken _ct;
		private readonly SearchTargetKind _target;
		private readonly bool _wantAssembly;
		private readonly bool _wantModule;
		private readonly bool _wantNamespace;
		private readonly bool _wantTypes;
		private readonly bool _wantFields;
		private readonly bool _wantMethods;
		private readonly bool _wantProperties;
		private readonly bool _wantEvents;
		private readonly bool _wantParameters;
		private readonly bool _wantLocals;
		private readonly bool _wantStrings;
		private readonly bool _wantResources;
		private readonly bool _wantLiterals;
		private readonly bool _wantAssemblyRefs;
		private readonly bool _wantModuleRefs;

		public Scanner(AdvancedSearchOptions options, AdvancedSearchMatcher matcher, Func<AdvancedSearchResult, bool> add, CancellationToken ct)
		{
			_options = options;
			_matcher = matcher;
			_add = add;
			_ct = ct;
			_target = options.Target;
			_wantAssembly = _target is SearchTargetKind.Any or SearchTargetKind.Assembly;
			_wantModule = _target is SearchTargetKind.Any or SearchTargetKind.Module;
			_wantNamespace = _target is SearchTargetKind.Any or SearchTargetKind.Namespace;
			_wantTypes = _target is SearchTargetKind.Any or SearchTargetKind.Types or SearchTargetKind.Type or
				SearchTargetKind.Class or SearchTargetKind.Interface or SearchTargetKind.Struct or
				SearchTargetKind.Enum or SearchTargetKind.Delegate or SearchTargetKind.GenericType or
				SearchTargetKind.NonGenericType;
			_wantFields = _target is SearchTargetKind.Any or SearchTargetKind.Members or SearchTargetKind.Member or SearchTargetKind.Field;
			_wantMethods = _target is SearchTargetKind.Any or SearchTargetKind.Members or SearchTargetKind.Member or SearchTargetKind.Method;
			_wantProperties = _target is SearchTargetKind.Any or SearchTargetKind.Members or SearchTargetKind.Member or SearchTargetKind.Property;
			_wantEvents = _target is SearchTargetKind.Any or SearchTargetKind.Members or SearchTargetKind.Member or SearchTargetKind.Event;
			_wantParameters = _target is SearchTargetKind.Any or SearchTargetKind.Parameter or SearchTargetKind.ParameterOrLocal;
			_wantLocals = _target is SearchTargetKind.Any or SearchTargetKind.Local or SearchTargetKind.ParameterOrLocal;
			_wantStrings = _target is SearchTargetKind.Any or SearchTargetKind.Strings;
			_wantResources = _target is SearchTargetKind.Any or SearchTargetKind.Resource;
			_wantLiterals = _target is SearchTargetKind.Literal;
			_wantAssemblyRefs = _target is SearchTargetKind.Any or SearchTargetKind.AssemblyRef;
			_wantModuleRefs = _target is SearchTargetKind.Any or SearchTargetKind.ModuleRef;
		}

		public void Scan(IReadOnlyList<LoadedAssembly> assemblies)
		{
			for (int i = 0; i < assemblies.Count; i++)
			{
				_ct.ThrowIfCancellationRequested();
				var assembly = assemblies[i];
				if (_options.Module is { } moduleFilter && !ReferenceEquals(moduleFilter, assembly.Module))
					continue;
				if (!ScanAssembly(assembly))
					return;
			}
		}

		private bool ScanAssembly(LoadedAssembly assembly)
		{
			var module = assembly.Module;

			if (_wantAssembly && MatchesAssembly(assembly, module))
			{
				var title = assembly.Assembly?.FullName ?? assembly.DisplayName;
				if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Assembly, 0, title,
					$"assembly in {assembly.FileName}", $"assembly · {assembly.Path}")))
					return false;
			}

			if (_wantModule)
			{
				var moduleName = module.Name?.String ?? assembly.FileName;
				if (_matcher.IsMatch(moduleName) || _matcher.IsMatch(assembly.Name + "/" + moduleName))
				{
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Module, 0, moduleName,
						$"module in {assembly.Name}", $"module · {module.Name}")))
						return false;
				}
			}

			if (_wantAssemblyRefs)
			{
				foreach (var reference in module.GetAssemblyRefs())
				{
					_ct.ThrowIfCancellationRequested();
					var name = reference.FullName ?? reference.Name?.String ?? "";
					if (!_matcher.IsMatch(name) && !_matcher.IsMatch(reference.Name?.String ?? ""))
						continue;
					var token = unchecked((int)reference.MDToken.Raw);
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.AssemblyReference, token,
						reference.Name?.String ?? name, $"assembly reference in {assembly.Name}", $"reference · 0x{token:X8}")))
						return false;
				}
			}

			if (_wantModuleRefs)
			{
				foreach (var reference in module.GetModuleRefs())
				{
					_ct.ThrowIfCancellationRequested();
					var name = reference.Name?.String ?? "";
					if (!_matcher.IsMatch(name))
						continue;
					var token = unchecked((int)reference.MDToken.Raw);
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.ModuleReference, token,
						name, $"module reference in {assembly.Name}", $"reference · 0x{token:X8}")))
						return false;
				}
			}

			if (_wantNamespace)
			{
				var seen = new HashSet<string>(StringComparer.Ordinal);
				foreach (var type in module.GetTypes())
				{
					if (type.DeclaringType is not null)
						continue;
					var ns = type.Namespace?.String ?? "";
					var display = ns.Length == 0 ? "{ }" : ns;
					if (!seen.Add(ns))
						continue;
					if (!_matcher.IsMatch(display) && !_matcher.IsMatch(ns))
						continue;
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Namespace, 0, display,
						$"namespace in {assembly.Name}", "namespace")))
						return false;
				}
			}

			if (!ScanOwnerCustomAttributes(assembly, assembly.Assembly, AdvancedSearchResultKind.Assembly, 0,
				assembly.Assembly?.FullName ?? assembly.DisplayName,
				$"assembly in {assembly.FileName}", "custom attribute argument"))
				return false;
			if (!ScanOwnerCustomAttributes(assembly, module, AdvancedSearchResultKind.Module, 0,
				module.Name?.String ?? assembly.FileName,
				$"module in {assembly.Name}", "custom attribute argument"))
				return false;

			foreach (var type in module.GetTypes())
			{
				_ct.ThrowIfCancellationRequested();
				if (!ShouldScanType(type, assembly))
					continue;
				var typeFullNameForCa = DisplayFormatter.FormatTypeDefFullName(type);
				if (!ScanOwnerCustomAttributes(assembly, type, AdvancedSearchResultKind.Type, unchecked((int)type.MDToken.Raw),
					typeFullNameForCa, $"type in {assembly.Name}", "custom attribute argument"))
					return false;
				if (_wantTypes && MatchesTypeTarget(type) && MatchesTypeQuery(type))
				{
					var fullName = DisplayFormatter.FormatTypeDefFullName(type);
					var token = unchecked((int)type.MDToken.Raw);
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Type, token, fullName,
						$"type in {assembly.Name}", DescribeType(type, token))))
						return false;
				}

				if (!ScanTypeMembers(assembly, module, type))
					return false;
			}

			if (_wantResources && !ScanResources(assembly, module))
				return false;
			return true;
		}

		private bool MatchesAssembly(LoadedAssembly assembly, ModuleDef module)
		{
			var name = assembly.Assembly?.Name?.String ?? assembly.Name;
			var full = assembly.Assembly?.FullName ?? assembly.DisplayName;
			return _matcher.IsMatch(name) || _matcher.IsMatch(full) ||
				_matcher.IsMatch(module.Name?.String ?? assembly.FileName);
		}

		private bool ShouldScanType(TypeDef type, LoadedAssembly assembly)
		{
			if (_options.TypeScopeToken != 0)
			{
				if (_options.TypeScopeAssembly is not null && !ReferenceEquals(_options.TypeScopeAssembly, assembly))
					return false;
				var scopeToken = _options.TypeScopeToken;
				bool inScope = false;
				for (var current = type; current is not null; current = current.DeclaringType)
				{
					if (unchecked((int)current.MDToken.Raw) == scopeToken)
					{
						inScope = true;
						break;
					}
				}
				if (!inScope)
					return false;
			}
			if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedType(type))
				return false;
			return true;
		}

		private bool MatchesTypeTarget(TypeDef type)
		{
			return _target switch
			{
				SearchTargetKind.Class => !type.IsInterface && !type.IsValueType && !type.IsDelegate,
				SearchTargetKind.Interface => type.IsInterface,
				SearchTargetKind.Struct => type.IsValueType && !type.IsEnum && !type.IsDelegate,
				SearchTargetKind.Enum => type.IsEnum,
				SearchTargetKind.Delegate => type.IsDelegate,
				SearchTargetKind.GenericType => type.HasGenericParameters,
				SearchTargetKind.NonGenericType => !type.HasGenericParameters,
				_ => true,
			};
		}

		private bool MatchesTypeQuery(TypeDef type)
		{
			var fullName = DisplayFormatter.FormatTypeDefFullName(type);
			var shortName = DisplayFormatter.FormatTypeDefName(type);
			return _matcher.IsMatch(fullName) || _matcher.IsMatch(shortName) ||
				_matcher.IsMatch(fullName.Replace('/', '.'));
		}

		private bool ScanTypeMembers(LoadedAssembly assembly, ModuleDef module, TypeDef type)
		{
			var typeFullName = DisplayFormatter.FormatTypeDefFullName(type);
			var typeShort = DisplayFormatter.FormatTypeDefName(type);
			var anyMemberTarget = _wantFields || _wantMethods || _wantProperties || _wantEvents || _wantParameters || _wantLocals || _wantStrings || _wantLiterals;
			if (!anyMemberTarget)
				return true;

			if (_wantFields)
			{
				foreach (var field in type.Fields)
				{
					_ct.ThrowIfCancellationRequested();
					if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedMember(field))
						continue;
					var display = DisplayFormatter.FormatField(field);
					if (!MatchesMemberQuery(display, typeShort, typeFullName))
						continue;
					var token = unchecked((int)field.MDToken.Raw);
					if (!_add(CreateMemberResult(assembly, AdvancedSearchResultKind.Field, token, display, typeShort, typeFullName)))
						return false;
				}
			}

			if (_wantProperties)
			{
				foreach (var property in type.Properties)
				{
					_ct.ThrowIfCancellationRequested();
					if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedMember(property))
						continue;
					var display = DisplayFormatter.FormatProperty(property);
					if (!MatchesMemberQuery(display, typeShort, typeFullName))
						continue;
					var token = unchecked((int)property.MDToken.Raw);
					if (!_add(CreateMemberResult(assembly, AdvancedSearchResultKind.Property, token, display, typeShort, typeFullName)))
						return false;
				}
			}

			if (_wantEvents)
			{
				foreach (var evt in type.Events)
				{
					_ct.ThrowIfCancellationRequested();
					if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedMember(evt))
						continue;
					var display = DisplayFormatter.FormatEvent(evt);
					if (!MatchesMemberQuery(display, typeShort, typeFullName))
						continue;
					var token = unchecked((int)evt.MDToken.Raw);
					if (!_add(CreateMemberResult(assembly, AdvancedSearchResultKind.Event, token, display, typeShort, typeFullName)))
						return false;
				}
			}

			if (_wantMethods)
			{
				foreach (var method in type.Methods)
				{
					_ct.ThrowIfCancellationRequested();
					if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedMember(method))
						continue;
					var display = DisplayFormatter.FormatMethodSignature(method);
					if (!MatchesMemberQuery(display, typeShort, typeFullName))
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!_add(CreateMemberResult(assembly, AdvancedSearchResultKind.Method, token, display, typeShort, typeFullName)))
						return false;
				}
			}

			if (_wantParameters || _wantLocals || _wantStrings || _wantLiterals)
			{
				foreach (var method in type.Methods)
				{
					_ct.ThrowIfCancellationRequested();
					if (!_options.SearchCompilerGeneratedMembers && IsCompilerGeneratedMember(method))
						continue;
					var methodToken = unchecked((int)method.MDToken.Raw);
					var methodDisplay = DisplayFormatter.FormatMethodSignature(method);

					if (_wantParameters && method.HasParamDefs)
					{
						foreach (var parameter in method.Parameters)
						{
							if (parameter.IsHiddenThisParameter)
								continue;
							var param = parameter.ParamDef;
							if (param is null || param.Sequence == 0)
								continue;
							var name = param.Name?.String ?? "";
							if (string.IsNullOrEmpty(name) || !_matcher.IsMatch(name))
								continue;
							var title = $"{typeShort}.{methodDisplay} : {name}";
							var subtitle = $"parameter in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
							if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Parameter, methodToken, title, subtitle,
								$"parameter · 0x{methodToken:X8}", FindText: name)))
								return false;
						}
					}

					if ((_wantLocals || _wantLiterals || _wantStrings) && method.HasBody)
					{
						CilBody? body;
						try { body = method.Body; }
						catch { body = null; }
						if (body is not null)
						{
							if (_wantLocals && body.Variables.Count > 0)
							{
								var pdbNames = GetLocalNames(assembly);
								Dictionary<int, string>? methodPdbNames = null;
								if (pdbNames is not null)
									pdbNames.TryGetValue(methodToken, out methodPdbNames);
								for (int localIndex = 0; localIndex < body.Variables.Count; localIndex++)
								{
									_ct.ThrowIfCancellationRequested();
									var local = body.Variables[localIndex];
									var name = local.Name ?? "";
									if (string.IsNullOrEmpty(name) && methodPdbNames is not null &&
										methodPdbNames.TryGetValue(local.Index, out var pdbName))
										name = pdbName;
									if (string.IsNullOrEmpty(name) || !_matcher.IsMatch(name))
										continue;
									var title = $"{typeShort}.{methodDisplay} : {name}";
									var subtitle = $"local in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
									if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Local, methodToken, title, subtitle,
										$"local · IL_{local.Index:X4}", FindText: name)))
										return false;
								}
							}

							if (_wantStrings || _wantLiterals)
							{
								foreach (var instruction in body.Instructions)
								{
									_ct.ThrowIfCancellationRequested();
									var code = instruction.OpCode.Code;
									if (_wantStrings && code == Code.Ldstr && instruction.Operand is string literal)
									{
										if (!_matcher.IsMatch(literal))
											continue;
										var result = CreateStringResult(assembly, typeFullName, method, instruction, literal, module);
										if (!_add(result))
											return false;
									}
									else if (_wantLiterals && code == Code.Ldstr && instruction.Operand is string strLiteral)
									{
										if (!_matcher.IsMatch(strLiteral))
											continue;
										var title = Trim(strLiteral);
										var subtitle = $"literal in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
										if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Literal, methodToken, title, subtitle,
											$"string literal · IL_{instruction.Offset:X4}", FindText: strLiteral, ILOffset: unchecked((int)instruction.Offset))))
											return false;
									}
									else if (_wantLiterals && TryGetNumericLiteral(instruction, out var numericValue))
									{
										var text = Convert.ToString(numericValue, CultureInfo.InvariantCulture) ?? "";
										if (!_matcher.IsMatch(text) && !NumericQueryMatches(_options.Query, numericValue))
											continue;
										var subtitle = $"literal in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
										if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Literal, methodToken, text, subtitle,
											$"numeric literal · IL_{instruction.Offset:X4}", FindText: text, ILOffset: unchecked((int)instruction.Offset))))
											return false;
									}
								}
							}
						}
					}

					if (_wantLiterals)
					{
						foreach (var param in method.ParamDefs)
						{
							if (param.Sequence == 0 || param.Constant is null)
								continue;
							var text = ConstantToText(param.Constant);
							if (text is null || !LiteralMatches(text, param.Constant))
								continue;
							var subtitle = $"literal in {typeFullName}.{methodDisplay} — {assembly.Name}";
							if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Literal, methodToken,
								param.Name?.String is { Length: > 0 } pname ? $"{pname} = {text}" : text, subtitle, "parameter default literal")))
								return false;
						}
					}
				}
			}

			if (_wantLiterals)
			{
				foreach (var field in type.Fields)
				{
					if (field.Constant is null)
						continue;
					var text = ConstantToText(field.Constant);
					if (text is null || !LiteralMatches(text, field.Constant))
						continue;
					var token = unchecked((int)field.MDToken.Raw);
					var subtitle = $"literal in {typeFullName}.{DisplayFormatter.FormatField(field)} — {assembly.Name}";
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Literal, token, $"{field.Name} = {text}", subtitle, "constant literal")))
						return false;
				}
				foreach (var property in type.Properties)
				{
					if (property is not IHasConstant hc || hc.Constant is null)
						continue;
					var text = ConstantToText(hc.Constant);
					if (text is null || !LiteralMatches(text, hc.Constant))
						continue;
					var token = unchecked((int)property.MDToken.Raw);
					var subtitle = $"literal in {typeFullName}.{DisplayFormatter.FormatProperty(property)} — {assembly.Name}";
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Literal, token, $"{property.Name} = {text}", subtitle, "constant literal")))
						return false;
				}
			}

			// Custom attribute constructor/named arguments (recursively through arrays/boxed
			// values) on types' members and parameters.
			if (WantsCustomAttributeScan)
			{
				foreach (var field in type.Fields)
				{
					_ct.ThrowIfCancellationRequested();
					if (!ScanOwnerCustomAttributes(assembly, field, AdvancedSearchResultKind.Field, unchecked((int)field.MDToken.Raw),
						$"{typeShort}.{field.Name}", $"field in {typeFullName} — {assembly.Name}", "custom attribute argument"))
						return false;
				}
				foreach (var property in type.Properties)
				{
					_ct.ThrowIfCancellationRequested();
					if (!ScanOwnerCustomAttributes(assembly, property, AdvancedSearchResultKind.Property, unchecked((int)property.MDToken.Raw),
						$"{typeShort}.{DisplayFormatter.FormatProperty(property)}", $"property in {typeFullName} — {assembly.Name}", "custom attribute argument"))
						return false;
				}
				foreach (var evt in type.Events)
				{
					_ct.ThrowIfCancellationRequested();
					if (!ScanOwnerCustomAttributes(assembly, evt, AdvancedSearchResultKind.Event, unchecked((int)evt.MDToken.Raw),
						$"{typeShort}.{evt.Name}", $"event in {typeFullName} — {assembly.Name}", "custom attribute argument"))
						return false;
				}
				foreach (var method in type.Methods)
				{
					_ct.ThrowIfCancellationRequested();
					var methodDisplayCa = DisplayFormatter.FormatMethodSignature(method);
					if (!ScanOwnerCustomAttributes(assembly, method, AdvancedSearchResultKind.Method, unchecked((int)method.MDToken.Raw),
						$"{typeShort}.{methodDisplayCa}", $"method in {typeFullName} — {assembly.Name}", "custom attribute argument"))
						return false;
					foreach (var param in method.ParamDefs)
					{
						if (param.Sequence == 0)
							continue;
						_ct.ThrowIfCancellationRequested();
						if (!ScanOwnerCustomAttributes(assembly, param, AdvancedSearchResultKind.Parameter, unchecked((int)method.MDToken.Raw),
							$"{typeShort}.{methodDisplayCa} : {param.Name?.String}", $"parameter in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}", "custom attribute argument"))
							return false;
					}
				}
			}

			return true;
		}

		private static string TruncateForDetail(string value)
		{
			if (string.IsNullOrEmpty(value))
				return "";
			return value.Length <= 80 ? value : value[..77] + "...";
		}

		private bool WantsCustomAttributeScan =>
			_wantLiterals || _wantStrings || _target == SearchTargetKind.Any;

		private bool ScanOwnerCustomAttributes(
			LoadedAssembly assembly,
			IHasCustomAttribute? owner,
			AdvancedSearchResultKind ownerKind,
			int token,
			string title,
			string subtitle,
			string detailPrefix)
		{
			if (!WantsCustomAttributeScan || owner is null)
				return true;
			try
			{
				foreach (var attribute in owner.CustomAttributes)
				{
					_ct.ThrowIfCancellationRequested();
					foreach (var argument in attribute.ConstructorArguments)
					{
						if (TryMatchCustomAttributeArgument(argument, out var matchedValue))
						{
							var kind = _target == SearchTargetKind.Literal ? AdvancedSearchResultKind.Literal
								: _target == SearchTargetKind.Strings ? AdvancedSearchResultKind.String
								: ownerKind;
							var resultTitle = _target == SearchTargetKind.Literal || _target == SearchTargetKind.Strings
								? (string.IsNullOrEmpty(matchedValue) ? title : matchedValue)
								: title;
							var detail = $"{detailPrefix} · {attribute.TypeFullName} · {TruncateForDetail(matchedValue)}";
							if (!_add(new AdvancedSearchResult(assembly, kind, token, resultTitle,
								subtitle + " (custom attribute)", detail, FindText: matchedValue)))
								return false;
							return true;
						}
					}
					foreach (var named in attribute.NamedArguments)
					{
						_ct.ThrowIfCancellationRequested();
						if (TryMatchCustomAttributeArgument(named.Argument, out var matchedValue))
						{
							var kind = _target == SearchTargetKind.Literal ? AdvancedSearchResultKind.Literal
								: _target == SearchTargetKind.Strings ? AdvancedSearchResultKind.String
								: ownerKind;
							var resultTitle = _target == SearchTargetKind.Literal || _target == SearchTargetKind.Strings
								? (string.IsNullOrEmpty(matchedValue) ? title : matchedValue)
								: title;
							var detail = $"{detailPrefix} · {attribute.TypeFullName}.{named.Name} · {TruncateForDetail(matchedValue)}";
							if (!_add(new AdvancedSearchResult(assembly, kind, token, resultTitle,
								subtitle + " (custom attribute)", detail, FindText: matchedValue)))
								return false;
							return true;
						}
					}
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch
			{
				// Malformed custom attribute blobs are ignored.
			}
			return true;
		}

		private bool TryMatchCustomAttributeArgument(CAArgument argument, out string matchedValue)
		{
			matchedValue = "";
			return TryMatchCustomAttributeValue(argument.Value, out matchedValue);
		}

		private bool TryMatchCustomAttributeValue(object? value, out string matchedValue)
		{
			matchedValue = "";
			if (value is null)
				return false;
			switch (value)
			{
				case CAArgument nested:
					return TryMatchCustomAttributeValue(nested.Value, out matchedValue);
				case UTF8String utf8:
					return MatchCustomAttributeText(utf8.String, out matchedValue);
				case string str:
					return MatchCustomAttributeText(str, out matchedValue);
			}
			if (value is System.Collections.IList list && value is not string)
			{
				foreach (var item in list)
				{
					if (TryMatchCustomAttributeValue(item, out matchedValue))
						return true;
				}
				return false;
			}
			if (value is TypeSig typeSig)
				return MatchCustomAttributeText(typeSig.FullName, out matchedValue);
			if (value is ITypeDefOrRef typeRef)
				return MatchCustomAttributeText(typeRef.FullName, out matchedValue);
			return MatchCustomAttributeText(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "", out matchedValue, value);
		}

		private bool MatchCustomAttributeText(string text, out string matchedValue, object? numericValue = null)
		{
			matchedValue = "";
			if (text is null)
				return false;
			if (!_matcher.IsMatch(text) && !(numericValue is not null && NumericQueryMatches(_options.Query, numericValue)) &&
				!_matcher.IsMatch($"0x{TryFormatHex(numericValue)}"))
				return false;
			matchedValue = text;
			return true;

			static string TryFormatHex(object? value)
			{
				try
				{
					switch (value)
					{
						case int i: return unchecked((uint)i).ToString("X", CultureInfo.InvariantCulture);
						case uint u: return u.ToString("X", CultureInfo.InvariantCulture);
						case long l: return l.ToString("X", CultureInfo.InvariantCulture);
						case ulong ul: return ul.ToString("X", CultureInfo.InvariantCulture);
						case short sh: return sh.ToString("X", CultureInfo.InvariantCulture);
						case ushort ush: return ush.ToString("X", CultureInfo.InvariantCulture);
						case byte b: return b.ToString("X", CultureInfo.InvariantCulture);
						case sbyte sb: return sb.ToString("X", CultureInfo.InvariantCulture);
						default: return "x";
					}
				}
				catch { return "x"; }
			}
		}

		private bool LiteralMatches(string text, Constant constant)
		{
			if (_matcher.IsMatch(text))
				return true;
			var value = constant.Value is UTF8String u ? u.String : constant.Value;
			return value is not null && NumericQueryMatches(_options.Query, value);
		}

		private bool MatchesMemberQuery(string memberDisplay, string typeShort, string typeFullName)
		{
			if (_matcher.IsMatch(memberDisplay))
				return true;
			var typeFullDot = typeFullName.Replace('/', '.');
			if (_matcher.IsMatch(typeFullDot))
				return true;
			if (_matcher.IsMatch($"{typeFullDot}.{memberDisplay}"))
				return true;
			if (_matcher.IsMatch($"{typeFullDot} {memberDisplay}"))
				return true;
			if (_matcher.IsMatch($"{typeShort}.{memberDisplay}"))
				return true;
			if (_matcher.IsMatch($"{typeShort} {memberDisplay}"))
				return true;
			return false;
		}

		private static AdvancedSearchResult CreateMemberResult(
			LoadedAssembly assembly,
			AdvancedSearchResultKind kind,
			int token,
			string display,
			string typeShort,
			string typeFullName)
		{
			var kindLabel = kind switch
			{
				AdvancedSearchResultKind.Method => "method",
				AdvancedSearchResultKind.Field => "field",
				AdvancedSearchResultKind.Property => "property",
				AdvancedSearchResultKind.Event => "event",
				_ => "member",
			};
			return new AdvancedSearchResult(
				assembly,
				kind,
				token,
				$"{typeShort}.{display}",
				$"{kindLabel} in {typeFullName} — {assembly.Name}",
				$"{kindLabel} · 0x{token:X8}");
		}

		private AdvancedSearchResult CreateStringResult(
			LoadedAssembly assembly,
			string typeFullName,
			MethodDef method,
			Instruction instruction,
			string value,
			ModuleDef module)
		{
			var methodToken = unchecked((int)method.MDToken.Raw);
			var map = GetUserStringTokenMap(assembly, module);
			int? stringToken = map.TryGetValue(value, out var found) ? found : null;
			var subtitle = $"string in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
			var detail = stringToken is { } st
				? $"user string 0x{st:X8} · IL_{instruction.Offset:X4}"
				: $"IL_{instruction.Offset:X4}";
			return new AdvancedSearchResult(
				assembly,
				AdvancedSearchResultKind.String,
				methodToken,
				Trim(value),
				subtitle,
				detail,
				StringToken: stringToken,
				FindText: value,
				ILOffset: unchecked((int)instruction.Offset));
		}

		private readonly Dictionary<LoadedAssembly, Dictionary<string, int>> _stringTokenCache = new();
		private readonly Dictionary<LoadedAssembly, Dictionary<int, Dictionary<int, string>>?> _localNameCache = new();

		private Dictionary<int, Dictionary<int, string>>? GetLocalNames(LoadedAssembly assembly)
		{
			if (_localNameCache.TryGetValue(assembly, out var cached))
				return cached;
			var names = PortablePdbLocalNames.TryRead(assembly);
			_localNameCache[assembly] = names;
			return names;
		}

		private Dictionary<string, int> GetUserStringTokenMap(LoadedAssembly assembly, ModuleDef module)
		{
			if (_stringTokenCache.TryGetValue(assembly, out var cached))
				return cached;
			var map = BuildUserStringTokenMap(module);
			_stringTokenCache[assembly] = map;
			return map;
		}

		private bool ScanResources(LoadedAssembly assembly, ModuleDef module)
		{
			foreach (var resource in module.Resources)
			{
				_ct.ThrowIfCancellationRequested();
				var name = resource.Name?.String ?? "";
				var token = unchecked((int)resource.MDToken.Raw);
				if (_matcher.IsMatch(name))
				{
					if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Resource, token, name,
						$"resource in {assembly.Name}", $"resource · {resource.ResourceType}", ResourceName: name)))
						return false;
				}
				if (!_options.DecompileResources || resource is not EmbeddedResource embedded)
					continue;
				byte[] data;
				try
				{
					data = embedded.CreateReader().ToArray();
				}
				catch
				{
					continue;
				}
				if (data.Length == 0)
					continue;

				// .resources containers hold resource elements (strings, BAML byte arrays,
				// serialized payloads) that old dnSpy searches through its resource-node providers.
				if (ResourceElementCodec.IsResourcesContainer(data))
				{
					var read = ResourceElementCodec.Read(module, data, name);
					if (read.Success && read.Elements.Count > 0)
					{
						foreach (var element in read.Elements)
						{
							_ct.ThrowIfCancellationRequested();
							if (!ScanResourceElement(assembly, module, resource, token, name, element))
								return false;
						}
						continue;
					}
				}

				var topText = GetTopLevelResourceText(assembly, name, data);
				if (string.IsNullOrEmpty(topText) || !_matcher.IsMatch(topText))
					continue;
				var snippet = BuildSnippet(topText, _options.Query);
				if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Resource, token, name,
					$"resource text in {assembly.Name} — {snippet}", $"resource · {resource.ResourceType}", ResourceName: name, FindText: _options.Query.Trim())))
					return false;
			}
			return true;
		}

		private bool ScanResourceElement(LoadedAssembly assembly, ModuleDef module, Resource resource, int token, string containerName, ResourceElementOptions element)
		{
			var elementName = (element.Name ?? "").Trim();
			if (elementName.Length == 0)
				return true;
			bool nameMatch = _matcher.IsMatch(elementName);
			string? unescaped = null;
			if (!nameMatch)
			{
				try
				{
					unescaped = Uri.UnescapeDataString(elementName);
					if (!string.Equals(unescaped, elementName, StringComparison.Ordinal))
						nameMatch = _matcher.IsMatch(unescaped);
				}
				catch
				{
					unescaped = null;
				}
			}
			if (nameMatch)
			{
				if (!_add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Resource, token, elementName,
					$"resource in {assembly.Name} — {containerName}", $"resource element · {element.Type}", ResourceName: containerName)))
					return false;
			}

			string? text = null;
			if (element.Type == ResourceElementType.String)
			{
				if (_matcher.IsMatch(element.StringValue))
					text = element.StringValue ?? "";
			}
			else if (element.Type is ResourceElementType.ByteArray or ResourceElementType.Stream)
			{
				byte[]? bytes = element.Data;
				if (bytes is { Length: > 0 })
				{
					if (IsBamlHeader(bytes) && _options.ResourceDecompiler is { } decompiler)
					{
						string? decompiled = null;
						try { decompiled = decompiler(assembly, containerName, elementName, bytes, _ct); }
						catch (OperationCanceledException) { throw; }
						catch { decompiled = null; }
						if (!string.IsNullOrEmpty(decompiled))
							text = decompiled;
					}
					if (text is null)
						text = TryDecodeResourceText(bytes);
				}
			}
			else if (element.Type == ResourceElementType.SerializedType)
			{
				byte[]? bytes = element.Data;
				if (bytes is { Length: > 0 })
					text = TryDecodeResourceText(bytes);
			}
			else if (element.Type is ResourceElementType.DateTime or ResourceElementType.TimeSpan)
			{
				// Baseline compares DateTime/TimeSpan values by ticks for resource elements.
				if (element.Value is DateTime dt && _matcher.IsMatch(dt.Ticks.ToString(CultureInfo.InvariantCulture)))
					text = dt.ToString(CultureInfo.InvariantCulture);
				else if (element.Value is TimeSpan ts && _matcher.IsMatch(ts.Ticks.ToString(CultureInfo.InvariantCulture)))
					text = ts.ToString();
			}
			else if (element.Value is not null && element.Value is not byte[])
			{
				var formatted = ResourceElementCodec.FormatValueText(element);
				if (formatted.Length > 0 && _matcher.IsMatch(formatted))
					text = formatted;
			}

			if (string.IsNullOrEmpty(text) || !_matcher.IsMatch(text))
				return true;
			var snippet = BuildSnippet(text, _options.Query);
			var subtitle = $"resource text in {assembly.Name} — {elementName}: {snippet}";
			return _add(new AdvancedSearchResult(assembly, AdvancedSearchResultKind.Resource, token, elementName,
				subtitle, $"resource element · {element.Type}", ResourceName: containerName, FindText: _options.Query.Trim()));
		}

		private string GetTopLevelResourceText(LoadedAssembly assembly, string name, byte[] data)
		{
			if (IsBamlHeader(data) && _options.ResourceDecompiler is { } decompiler)
			{
				try
				{
					var decompiled = decompiler(assembly, name, null, data, _ct);
					if (!string.IsNullOrEmpty(decompiled))
						return decompiled!;
				}
				catch (OperationCanceledException) { throw; }
				catch { }
			}
			return TryDecodeResourceText(data);
		}

		private static bool IsBamlHeader(byte[] data)
		{
			if (data is null || data.Length < 16)
				return false;
			// UTF-16LE "MSBAML" prefixed by its byte length (12), matching BamlReader.IsBamlHeader.
			if (data[0] != 0x0C || data[1] != 0x00 || data[2] != 0x00 || data[3] != 0x00)
				return false;
			const string signature = "MSBAML";
			for (int i = 0; i < signature.Length; i++)
			{
				if (data[4 + i * 2] != signature[i] || data[5 + i * 2] != 0x00)
					return false;
			}
			return true;
		}
	}

	private static string TryDecodeResourceText(byte[] data)
	{
		if (data is null || data.Length == 0)
			return "";
		try
		{
			// Explicit BOMs first.
			if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
				return TryDecodeWithEncoding(data, 3, Encoding.UTF8) ?? "";
			if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
				return TryDecodeWithEncoding(data, 2, Encoding.Unicode) ?? "";
			if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
				return TryDecodeWithEncoding(data, 2, Encoding.BigEndianUnicode) ?? "";
			string? utf8 = TryDecodeWithEncoding(data, 0, Encoding.UTF8);
			if (utf8 is not null)
				return utf8;
			// Heuristic UTF-16LE (many ASCII characters with zero high bytes).
			if (LooksLikeUtf16(data))
			{
				string? utf16 = TryDecodeWithEncoding(data, 0, Encoding.Unicode);
				if (utf16 is not null)
					return utf16;
			}
			return "";
		}
		catch
		{
			return "";
		}
	}

	private static bool LooksLikeUtf16(byte[] data)
	{
		int limit = Math.Min(data.Length, 2048);
		if (limit < 4)
			return false;
		int pairs = limit / 2;
		int zeroHigh = 0;
		for (int i = 1; i < limit; i += 2)
		{
			if (data[i] == 0)
				zeroHigh++;
		}
		return zeroHigh > pairs * 0.5;
	}

	private static string? TryDecodeWithEncoding(byte[] data, int offset, Encoding encoding)
	{
		try
		{
			int length = data.Length - offset;
			if (length <= 0)
				return null;
			var decoder = encoding.GetDecoder();
			var chars = new char[encoding.GetMaxCharCount(length)];
			int count = decoder.GetChars(data, offset, length, chars, 0, flush: true);
			if (count == 0)
				return null;
			int sample = Math.Min(count, 4096);
			int printable = 0;
			for (int i = 0; i < sample; i++)
			{
				char c = chars[i];
				if (c == '\uFFFD' || c == '\0')
					return null;
				if (c >= 0x20 || c is '\n' or '\r' or '\t')
					printable++;
			}
			if (printable < sample * 0.85)
				return null;
			return new string(chars, 0, count);
		}
		catch
		{
			return null;
		}
	}

	private static string BuildSnippet(string text, string query)
	{
		var needle = query.Trim().Trim('/');
		int index = needle.Length > 0 ? text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) : -1;
		if (index < 0)
			index = 0;
		int start = Math.Max(0, index - 24);
		int length = Math.Min(96, text.Length - start);
		var snippet = text.Substring(start, length).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
		snippet = Regex.Replace(snippet, @"\s+", " ").Trim();
		return start > 0 ? "…" + snippet : snippet;
	}

	private static string DescribeType(TypeDef type, int token)
	{
		var access = type.Visibility switch
		{
			TypeAttributes.Public or TypeAttributes.NestedPublic => "public",
			TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem or TypeAttributes.NestedFamANDAssem => "protected",
			TypeAttributes.NestedPrivate => "private",
			_ => "internal",
		};
		var kind = type.IsInterface ? "interface"
			: type.IsEnum ? "enum"
			: type.IsValueType ? "struct"
			: type.IsDelegate ? "delegate"
			: "class";
		var detail = $"{access} {kind}";
		var baseName = type.BaseType?.FullName;
		if (!string.IsNullOrEmpty(baseName) &&
			baseName is not ("System.Object" or "System.ValueType" or "System.Enum"))
			detail += $" : {baseName}";
		detail += $" · 0x{token:X8}";
		return detail;
	}

	internal static bool IsCompilerGeneratedType(TypeDef type)
	{
		if (HasCompilerGeneratedAttribute(type))
			return true;
		for (var current = type; current is not null; current = current.DeclaringType)
		{
			if (IsCompilerGeneratedName(current.Name?.String))
				return true;
		}
		return false;
	}

	private static bool IsCompilerGeneratedMember(IMemberDef member)
	{
		if (member is IHasCustomAttribute provider && HasCompilerGeneratedAttribute(provider))
			return true;
		return IsCompilerGeneratedName(member.Name?.String);
	}

	private static bool HasCompilerGeneratedAttribute(IHasCustomAttribute? provider)
	{
		try
		{
			foreach (var attribute in provider?.CustomAttributes ?? Enumerable.Empty<CustomAttribute>())
			{
				var full = attribute.TypeFullName;
				if (full == "System.Runtime.CompilerServices.CompilerGeneratedAttribute")
					return true;
			}
		}
		catch
		{
			// Ignore malformed custom attribute rows.
		}
		return false;
	}

	private static bool IsCompilerGeneratedName(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return false;
		return name.StartsWith("<", StringComparison.Ordinal) ||
			name.Contains(">b__", StringComparison.Ordinal) ||
			name.Contains(">d__", StringComparison.Ordinal) ||
			name.Contains(">c__", StringComparison.Ordinal) ||
			name.StartsWith("CS$<>", StringComparison.Ordinal) ||
			name.StartsWith("VB$", StringComparison.Ordinal);
	}

	private static bool TryGetNumericLiteral(Instruction instruction, out object? value)
	{
		value = null;
		switch (instruction.OpCode.Code)
		{
			case Code.Ldc_I4_M1: value = -1; return true;
			case Code.Ldc_I4_0: value = 0; return true;
			case Code.Ldc_I4_1: value = 1; return true;
			case Code.Ldc_I4_2: value = 2; return true;
			case Code.Ldc_I4_3: value = 3; return true;
			case Code.Ldc_I4_4: value = 4; return true;
			case Code.Ldc_I4_5: value = 5; return true;
			case Code.Ldc_I4_6: value = 6; return true;
			case Code.Ldc_I4_7: value = 7; return true;
			case Code.Ldc_I4_8: value = 8; return true;
			case Code.Ldc_I4_S:
			case Code.Ldc_I4:
			case Code.Ldc_I8:
			case Code.Ldc_R4:
			case Code.Ldc_R8:
				value = instruction.Operand;
				return value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double;
			default:
				return false;
		}
	}

	private static string? ConstantToText(Constant constant)
	{
		var value = constant.Value;
		if (value is null)
			return null;
		if (value is UTF8String utf8)
			return utf8.String is { Length: > 0 } s ? TrimQuoted(s) : null;
		if (value is string str)
			return str.Length > 0 ? TrimQuoted(str) : null;
		if (value is char c)
			return c.ToString();
		return Convert.ToString(value, CultureInfo.InvariantCulture);
	}

	private static string TrimQuoted(string value)
	{
		if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
			return value[1..^1];
		return value;
	}

	private static bool NumericQueryMatches(string query, object? actual)
	{
		if (actual is null)
			return false;
		var q = query.Trim();
		if (q.Length == 0)
			return false;
		try
		{
			decimal? parsed = null;
			if (q.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			{
				if (ulong.TryParse(q[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ul))
					parsed = ul;
			}
			else if (long.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
			{
				parsed = l;
			}
			else if (ulong.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ul2))
			{
				parsed = ul2;
			}
			else if (double.TryParse(q, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
			{
				if (actual is float f)
					return Math.Abs(f - d) < 1e-6;
				if (actual is double dd)
					return Math.Abs(dd - d) < 1e-9;
				parsed = (decimal)d;
			}
			if (parsed is null)
				return false;
			if (actual is string s)
			{
				if (decimal.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sv))
					return sv == parsed.Value;
				if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var su))
					return su == parsed.Value;
				return false;
			}
			if (actual is bool)
				return false;
			decimal actualDecimal;
			try
			{
				actualDecimal = Convert.ToDecimal(actual, CultureInfo.InvariantCulture);
			}
			catch
			{
				return false;
			}
			return actualDecimal == parsed.Value;
		}
		catch
		{
			return false;
		}
	}

	private static bool NumericQueryMatches(string query, Constant constant)
	{
		if (constant.Value is UTF8String u)
			return NumericQueryMatches(query, u.String);
		return NumericQueryMatches(query, constant.Value);
	}

	private static string Trim(string value)
	{
		const int maxLength = 80;
		if (value.Length <= maxLength)
			return value;
		return value[..(maxLength - 1)] + "…";
	}

	private static Dictionary<string, int> BuildUserStringTokenMap(ModuleDef module)
	{
		var map = new Dictionary<string, int>(StringComparer.Ordinal);
		if (module is not ModuleDefMD md)
			return map;
		try
		{
			var us = md.USStream;
			if (us is null || us.StreamLength <= 1)
				return map;
			var location = md.Location;
			if (string.IsNullOrEmpty(location) || !File.Exists(location))
				return map;

			var start = (long)us.StartOffset;
			var length = (int)us.StreamLength;
			using var stream = File.OpenRead(location);
			if (start < 0 || length <= 0 || start + length > stream.Length)
				return map;
			stream.Position = start;
			var bytes = new byte[length];
			stream.ReadExactly(bytes);

			uint position = 1;
			while (position < (uint)bytes.Length)
			{
				var entryOffset = position;
				var first = bytes[position++];
				int byteLength;
				if ((first & 0x80) == 0)
				{
					byteLength = first;
				}
				else
				{
					if (position >= (uint)bytes.Length)
						break;
					byteLength = ((first & 0x3F) << 8) | bytes[position++];
				}
				if (byteLength == 0)
					continue;
				if (position + (uint)byteLength > (uint)bytes.Length)
					break;
				position += (uint)byteLength;

				var token = unchecked((int)(0x70000000u | entryOffset));
				string? value;
				try
				{
					value = md.ReadUserString(unchecked((uint)token));
				}
				catch
				{
					value = null;
				}
				if (value is not null && !map.ContainsKey(value))
					map[value] = token;
			}
		}
		catch
		{
			// In-memory modules fall back to hits without a #US token.
		}
		return map;
	}

	internal sealed class AdvancedSearchMatcher
	{
		private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
		private readonly string[] _terms;
		private readonly bool _matchCase;
		private readonly bool _wholeWord;
		private readonly bool _matchAnyTerm;
		private readonly Regex? _regex;
		private readonly string _regexSource;

		private AdvancedSearchMatcher(string[] terms, bool matchCase, bool wholeWord, bool matchAnyTerm, Regex? regex, string regexSource)
		{
			_terms = terms;
			_matchCase = matchCase;
			_wholeWord = wholeWord;
			_matchAnyTerm = matchAnyTerm;
			_regex = regex;
			_regexSource = regexSource;
		}

		public static AdvancedSearchMatcher? Create(
			string query,
			bool matchCase,
			bool wholeWord,
			bool useRegex,
			bool matchAnyTerm,
			out string? error)
		{
			error = null;
			var trimmed = query.Trim();
			if (useRegex)
			{
				var regex = TryCompileRegex(trimmed, matchCase);
				if (regex is null)
				{
					error = $"Invalid regular expression '{trimmed}'.";
					return null;
				}
				return new AdvancedSearchMatcher(Array.Empty<string>(), matchCase, wholeWord, matchAnyTerm, regex, trimmed);
			}
			// Baseline implicit regex syntax: /pattern/ (invalid fallback to literal terms).
			if (trimmed.Length > 2 && trimmed[0] == '/' && trimmed[^1] == '/')
			{
				var regex = TryCompileRegex(trimmed[1..^1], matchCase);
				if (regex is not null)
					return new AdvancedSearchMatcher(Array.Empty<string>(), matchCase, wholeWord, matchAnyTerm, regex, trimmed[1..^1]);
			}

			var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
			if (terms.Length == 0)
				terms = new[] { query };
			return new AdvancedSearchMatcher(terms, matchCase, wholeWord, matchAnyTerm, null, query);
		}

		private static Regex? TryCompileRegex(string pattern, bool matchCase)
		{
			try
			{
				var regexOptions = RegexOptions.CultureInvariant;
				if (!matchCase)
					regexOptions |= RegexOptions.IgnoreCase;
				return new Regex(pattern, regexOptions, RegexTimeout);
			}
			catch (ArgumentException)
			{
				return null;
			}
		}

		public bool IsMatch(string? text)
		{
			if (string.IsNullOrEmpty(text))
				return false;
			if (_regex is not null)
			{
				try
				{
					return _regex.IsMatch(text);
				}
				catch (RegexMatchTimeoutException)
				{
					return false;
				}
			}
			if (_matchAnyTerm)
			{
				foreach (var term in _terms)
				{
					if (MatchesTerm(text, term))
						return true;
				}
				return false;
			}
			foreach (var term in _terms)
			{
				if (!MatchesTerm(text, term))
					return false;
			}
			return true;
		}

		private bool MatchesTerm(string text, string term)
		{
			if (term.Length == 0)
				return false;
			var comparison = _matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			if (!_wholeWord)
				return text.IndexOf(term, comparison) >= 0;

			var termStartsIdent = IsIdentifierChar(term[0]);
			var termEndsIdent = IsIdentifierChar(term[^1]);
			var index = 0;
			while (index <= text.Length - term.Length)
			{
				var found = text.IndexOf(term, index, comparison);
				if (found < 0)
					return false;
				var startOk = !termStartsIdent || found == 0 || !IsIdentifierChar(text[found - 1]);
				var end = found + term.Length;
				var endOk = !termEndsIdent || end >= text.Length || !IsIdentifierChar(text[end]);
				if (startOk && endOk)
					return true;
				index = found + 1;
			}
			return false;
		}

		private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
	}
}
