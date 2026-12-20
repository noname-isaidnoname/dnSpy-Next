// String reference search model adapted from dnSpy.StringSearcher (GPLv3, Washi 2025)
// and integrated into DnSpy.Core so extensions, CLI and UI share one scanner.
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

public enum StringReferenceKind
{
	IL,
	Constant,
	Attribute,
}

[Flags]
public enum StringReferenceKinds
{
	None = 0,
	IL = 1 << 0,
	Constant = 1 << 1,
	Attribute = 1 << 2,
	All = IL | Constant | Attribute,
}

public readonly record struct StringMatchSpan(int Start, int Length)
{
	public int End => Start + Length;
}

/// <summary>
/// One string reference discovered in metadata or IL. Mirrors baseline dnSpy.StringSearcher's
/// StringReference hierarchy (ILStringReference, ConstantStringReference,
/// CustomAttributeStringReference) with WPF-free display metadata.
/// </summary>
public sealed record StringReferenceInfo(
	LoadedAssembly Assembly,
	StringReferenceKind Kind,
	string Literal,
	string FormattedLiteral,
	bool IsVerbatim,
	string ModuleName,
	string TypeFullName,
	string MemberName,
	int ContainerToken,
	int ReferrerToken,
	int TypeToken,
	int? UserStringToken,
	int ILOffset,
	string ContainerKind)
{
	public string? ArgumentName { get; init; }
	public string? AttributeTypeName { get; init; }
	public string DisplayText { get; init; } = "";
	/// <summary>The text that was searched (raw literal or formatted literal).</summary>
	public string MatchText { get; init; } = "";
	/// <summary>Match spans within <see cref="MatchText"/> for highlighting.</summary>
	public IReadOnlyList<StringMatchSpan> MatchSpans { get; init; } = Array.Empty<StringMatchSpan>();

	public string KindLabel => Kind switch
	{
		StringReferenceKind.IL => "IL",
		StringReferenceKind.Constant => "Constant",
		StringReferenceKind.Attribute => "Attribute",
		_ => "String",
	};

	public string IconHint => Kind switch
	{
		StringReferenceKind.IL => "MethodPublic",
		StringReferenceKind.Constant => "FieldPublic",
		StringReferenceKind.Attribute => "Attribute",
		_ => "TextFile",
	};

	public string ReferrerDisplay => DisplayText;

	/// <summary>Baseline-compatible navigation token (method for IL, referrer for constants, container for attributes).</summary>
	public int Token => Kind == StringReferenceKind.Attribute ? ContainerToken : ReferrerToken;

	/// <summary>Baseline-compatible IL offset (0 for constants and attributes).</summary>
	public int Offset => ILOffset;

	/// <summary>The loaded dnlib module containing this reference.</summary>
	public ModuleDef Module => Assembly.Module;
}

public sealed class StringReferenceSearchOptions
{
	public string Query { get; init; } = "";
	public bool MatchCase { get; init; }
	public bool UseRegex { get; init; }
	public bool WholeWord { get; init; }
	/// <summary>Match against the C#-escaped literal (baseline SearchMatchFormattedString).</summary>
	public bool MatchFormattedString { get; init; }
	public StringReferenceKinds Kinds { get; init; } = StringReferenceKinds.All;
	/// <summary>When set, only this loaded assembly is searched.</summary>
	public LoadedAssembly? Assembly { get; init; }
	/// <summary>When set, only references in this module are returned.</summary>
	public ModuleDef? Module { get; init; }
	/// <summary>Optional module name filter (matches the dnlib module name / assembly name).</summary>
	public string? ModuleName { get; init; }
	public int MaxResults { get; init; } = int.MaxValue;
}

public sealed record StringReferenceSearchResponse(
	IReadOnlyList<StringReferenceInfo> References,
	int TotalCount,
	TimeSpan Elapsed,
	string? Error = null,
	bool Truncated = false)
{
	public IReadOnlyList<StringReferenceInfo> Results => References;
}

/// <summary>Scans dnlib modules for IL, constant and custom-attribute string references.</summary>
public sealed class StringReferenceSearchService
{
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

	public StringReferenceSearchResponse Search(
		AssemblyWorkspace workspace,
		StringReferenceSearchOptions options,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(options);

		var stopwatch = Stopwatch.StartNew();
		var query = options.Query ?? "";
		var matcher = StringReferenceMatcher.Create(query, options, out var regexError);
		if (matcher is null)
			return new StringReferenceSearchResponse(Array.Empty<StringReferenceInfo>(), 0, stopwatch.Elapsed, Error: regexError);

		var assemblies = options.Assembly is { } scoped ? new[] { scoped } : workspace.Assemblies;
		var maxResults = options.MaxResults > 0 ? options.MaxResults : int.MaxValue;
		var results = new List<StringReferenceInfo>(Math.Min(maxResults, 256));
		var truncated = false;

		bool Add(StringReferenceInfo info)
		{
			if (results.Count >= maxResults) {
				truncated = true;
				return false;
			}
			results.Add(info);
			return true;
		}

		var scanner = new Scanner(options, matcher, Add, cancellationToken);
		scanner.Scan(assemblies);

		stopwatch.Stop();
		var total = truncated ? results.Count + 1 : results.Count;
		return new StringReferenceSearchResponse(results, total, stopwatch.Elapsed, Error: null, Truncated: truncated);
	}

	internal static string FormatLiteral(string value, out bool isVerbatim) =>
		StringLiteralFormatter.ToFormattedString(value, out isVerbatim);

	internal static string? GetStringValue(object? value) => value switch
	{
		UTF8String utf8 => utf8.String,
		string str => str,
		_ => null,
	};

	internal static int GetToken(object? obj) =>
		obj is IMDTokenProvider provider ? unchecked((int)provider.MDToken.Raw) : 0;

	private sealed class Scanner
	{
		private readonly StringReferenceSearchOptions _options;
		private readonly StringReferenceMatcher _matcher;
		private readonly Func<StringReferenceInfo, bool> _add;
		private readonly CancellationToken _ct;
		private readonly bool _searchILKind;
		private readonly bool _searchConstantKind;
		private readonly bool _searchAttributeKind;

		public Scanner(
			StringReferenceSearchOptions options,
			StringReferenceMatcher matcher,
			Func<StringReferenceInfo, bool> add,
			CancellationToken ct)
		{
			_options = options;
			_matcher = matcher;
			_add = add;
			_ct = ct;
			_searchILKind = (options.Kinds & StringReferenceKinds.IL) != 0;
			_searchConstantKind = (options.Kinds & StringReferenceKinds.Constant) != 0;
			_searchAttributeKind = (options.Kinds & StringReferenceKinds.Attribute) != 0;
		}

		public void Scan(IReadOnlyList<LoadedAssembly> assemblies)
		{
			for (int i = 0; i < assemblies.Count; i++) {
				_ct.ThrowIfCancellationRequested();
				var assembly = assemblies[i];
				if (_options.Module is { } moduleFilter && !ReferenceEquals(moduleFilter, assembly.Module))
					continue;
				if (!string.IsNullOrEmpty(_options.ModuleName)) {
					var moduleName = assembly.Module.Name?.String ?? "";
					if (!string.Equals(moduleName, _options.ModuleName, StringComparison.OrdinalIgnoreCase) &&
						!string.Equals(moduleName, _options.ModuleName + ".dll", StringComparison.OrdinalIgnoreCase) &&
						!string.Equals(assembly.Name, _options.ModuleName, StringComparison.OrdinalIgnoreCase))
						continue;
				}
				ScanAssembly(assembly);
			}
		}

		private void ScanAssembly(LoadedAssembly assembly)
		{
			var module = assembly.Module;
			Dictionary<string, int>? userStringTokens = null;

			Dictionary<string, int> GetUserStringTokens() {
				userStringTokens ??= UserStringTokenMapBuilder.Build(assembly);
				return userStringTokens;
			}

			void AddReference(StringReferenceInfo info)
			{
				if (!_add(info))
					throw new StopScanningException();
			}

			try {
				if (_searchAttributeKind) {
					_ct.ThrowIfCancellationRequested();
					ScanCustomAttributes(assembly, module, module, container: module, type: null, method: null, AddReference);
					if (module.IsManifestModule && module.Assembly is { } asm) {
						_ct.ThrowIfCancellationRequested();
						ScanCustomAttributes(assembly, asm, module, container: asm, type: null, method: null, AddReference);
					}
				}

				var types = module.GetTypes();
				var typeCounter = 0;
				foreach (var type in types) {
					if ((++typeCounter & 0x1F) == 0)
						_ct.ThrowIfCancellationRequested();
					else if (_ct.IsCancellationRequested)
						_ct.ThrowIfCancellationRequested();

					ScanType(assembly, module, type, GetUserStringTokens, AddReference);
				}
			}
			catch (StopScanningException) {
				// MaxResults reached.
			}
		}

		private void ScanType(
			LoadedAssembly assembly,
			ModuleDef module,
			TypeDef type,
			Func<Dictionary<string, int>> getUserStringTokens,
			Action<StringReferenceInfo> add)
		{
			if (_searchAttributeKind) {
				ScanCustomAttributes(assembly, type, module, type, type, null, add);
				if (type.HasGenericParameters)
					ScanGenericParameters(assembly, module, type, null, type.GenericParameters, add);
			}

			if (type.HasFields) {
				foreach (var field in type.Fields) {
					_ct.ThrowIfCancellationRequested();
					if (_searchConstantKind)
						TryAddConstant(assembly, module, type, referrer: field, container: field, method: null, add: add);
					if (_searchAttributeKind)
						ScanCustomAttributes(assembly, field, module, type, type, null, add);
				}
			}

			if (type.HasProperties) {
				foreach (var property in type.Properties) {
					_ct.ThrowIfCancellationRequested();
					if (_searchConstantKind && property is IHasConstant hasConstant)
						TryAddConstant(assembly, module, type, referrer: property, container: property, method: null, add: add);
					if (_searchAttributeKind)
						ScanCustomAttributes(assembly, property, module, type, type, null, add);
				}
			}

			if (type.HasEvents) {
				foreach (var evt in type.Events) {
					_ct.ThrowIfCancellationRequested();
					if (_searchConstantKind && evt is IHasConstant hasConstant)
						TryAddConstant(assembly, module, type, referrer: evt, container: evt, method: null, add: add);
					if (_searchAttributeKind)
						ScanCustomAttributes(assembly, evt, module, type, type, null, add);
				}
			}

			if (type.HasMethods) {
				foreach (var method in type.Methods) {
					_ct.ThrowIfCancellationRequested();
					if (_searchAttributeKind) {
						ScanCustomAttributes(assembly, method, module, method, type, method, add);
						if (method.HasGenericParameters)
							ScanGenericParameters(assembly, module, type, method, method.GenericParameters, add);
					}
					if (method.HasParamDefs) {
						var seenParams = new HashSet<ParamDef>();
						foreach (var param in method.ParamDefs)
							ScanParameter(assembly, module, type, method, param, seenParams, add);
						if (method.Parameters.ReturnParameter?.ParamDef is { } returnParam)
							ScanParameter(assembly, module, type, method, returnParam, seenParams, add);
					}
					if (_searchILKind && method.HasBody) {
						ScanMethodBody(assembly, module, type, method, getUserStringTokens, add);
					}
				}
			}
		}

		private void ScanParameter(
			LoadedAssembly assembly,
			ModuleDef module,
			TypeDef type,
			MethodDef method,
			ParamDef param,
			HashSet<ParamDef> seen,
			Action<StringReferenceInfo> add)
		{
			if (!seen.Add(param))
				return;
			if (_searchConstantKind)
				TryAddConstant(assembly, module, type, referrer: param, container: method, method: method, add: add);
			if (_searchAttributeKind)
				ScanCustomAttributes(assembly, param, module, type, type, method, add);
		}

		private void ScanGenericParameters(
			LoadedAssembly assembly,
			ModuleDef module,
			TypeDef type,
			MethodDef? method,
			IList<GenericParam> genericParameters,
			Action<StringReferenceInfo> add)
		{
			object container = method is not null ? method : type;
			foreach (var gp in genericParameters) {
				_ct.ThrowIfCancellationRequested();
				if (_searchAttributeKind)
					ScanCustomAttributes(assembly, gp, module, container, type, method, add);
			}
		}

		private void TryAddConstant(
			LoadedAssembly assembly,
			ModuleDef module,
			TypeDef type,
			object referrer,
			object container,
			MethodDef? method,
			Action<StringReferenceInfo> add)
		{
			if (referrer is not IHasConstant hasConstant || hasConstant.Constant is not { } constant)
				return;
			if (constant.Type != ElementType.String)
				return;
			var value = GetStringValue(constant.Value);
			if (string.IsNullOrEmpty(value))
				return;
			AddMatchedReference(assembly, module, StringReferenceKind.Constant, value,
				type: type,
				method: method,
				container: container,
				referrer: referrer,
				argumentName: GetConstantArgumentName(referrer),
				attributeTypeName: null,
				userStringToken: null,
				ilOffset: 0,
				containerKind: GetConstantContainerKind(referrer, container),
				add);
		}

		private static string? GetConstantArgumentName(object referrer) => referrer switch
		{
			ParamDef param => param.Name?.String,
			_ => null,
		};

		private static string GetConstantContainerKind(object referrer, object container) => referrer switch
		{
			FieldDef => "field",
			PropertyDef => "property",
			EventDef => "event",
			ParamDef => "parameter",
			GenericParam => "generic-parameter",
			_ => container is MethodDef ? "method" : "constant",
		};

		private void ScanMethodBody(
			LoadedAssembly assembly,
			ModuleDef module,
			TypeDef type,
			MethodDef method,
			Func<Dictionary<string, int>> getUserStringTokens,
			Action<StringReferenceInfo> add)
		{
			CilBody? body;
			try {
				body = method.Body;
			}
			catch {
				return;
			}
			if (body is null || !body.HasInstructions)
				return;

			try {
				var counter = 0;
				foreach (var instruction in body.Instructions) {
					if ((++counter & 0x3FF) == 0)
						_ct.ThrowIfCancellationRequested();
					if (instruction.OpCode.Code != Code.Ldstr)
						continue;
					if (instruction.Operand is not string value || value.Length == 0)
						continue;

					AddMatchedReference(assembly, module, StringReferenceKind.IL, value,
						type: type,
						method: method,
						container: method,
						referrer: method,
						argumentName: null,
						attributeTypeName: null,
						userStringToken: () => {
							var tokens = getUserStringTokens();
							return tokens.TryGetValue(value, out var found) ? found : (int?)null;
						},
						ilOffset: unchecked((int)instruction.Offset),
						containerKind: "method",
						add);
				}
			}
			catch (OperationCanceledException) {
				throw;
			}
			catch {
				// Malformed IL stops scanning this body.
			}
		}

		private void ScanCustomAttributes(
			LoadedAssembly assembly,
			IHasCustomAttribute provider,
			ModuleDef module,
			object container,
			TypeDef? type,
			MethodDef? method,
			Action<StringReferenceInfo> add)
		{
			IList<CustomAttribute> attributes;
			try {
				attributes = provider.CustomAttributes;
			}
			catch {
				return;
			}
			var fixedIndex = 0;
			foreach (var attribute in attributes) {
				_ct.ThrowIfCancellationRequested();
				try {
					var argIndex = 0;
					foreach (var argument in attribute.ConstructorArguments) {
						_ct.ThrowIfCancellationRequested();
						var argName = GetFixedArgumentName(argIndex++);
						ScanCAValue(assembly, module, attribute, provider, container, type, method, argument.Value, argName, add, 0);
					}
					foreach (var named in attribute.NamedArguments) {
						_ct.ThrowIfCancellationRequested();
						var argName = named.Name?.String ?? "";
						var value = named.Argument.Value;
						ScanCAValue(assembly, module, attribute, provider, container, type, method, value, argName, add, 0);
					}
				}
				catch (OperationCanceledException) {
					throw;
				}
				catch {
					// Skip attributes with malformed constructor/named argument blobs.
				}
				fixedIndex++;
			}
		}

		private void ScanCAValue(
			LoadedAssembly assembly,
			ModuleDef module,
			CustomAttribute attribute,
			IHasCustomAttribute referrer,
			object container,
			TypeDef? type,
			MethodDef? method,
			object? value,
			string argumentName,
			Action<StringReferenceInfo> add,
			int depth)
		{
			if (depth > 64)
				return;
			switch (value) {
				case UTF8String utf8:
					if (!string.IsNullOrEmpty(utf8.String)) {
						AddMatchedReference(assembly, module, StringReferenceKind.Attribute, utf8.String,
							type: type,
							method: method,
							container: container,
							referrer: referrer,
							argumentName: argumentName,
							attributeTypeName: AnalysisWorkspaceIndex.GetDisplayTypeName(attribute.AttributeType),
							userStringToken: null,
							ilOffset: 0,
							containerKind: GetAttributeContainerKind(container),
							add);
					}
					break;
				case string str:
					if (!string.IsNullOrEmpty(str)) {
						AddMatchedReference(assembly, module, StringReferenceKind.Attribute, str,
							type: type,
							method: method,
							container: container,
							referrer: referrer,
							argumentName: argumentName,
							attributeTypeName: AnalysisWorkspaceIndex.GetDisplayTypeName(attribute.AttributeType),
							userStringToken: null,
							ilOffset: 0,
							containerKind: GetAttributeContainerKind(container),
							add);
					}
					break;
				case CAArgument ca:
					ScanCAValue(assembly, module, attribute, referrer, container, type, method, ca.Value, argumentName, add, depth + 1);
					break;
				case IEnumerable<CAArgument> list:
					foreach (var item in list)
						ScanCAValue(assembly, module, attribute, referrer, container, type, method, item.Value, argumentName, add, depth + 1);
					break;
				case IList list:
					foreach (var item in list)
						ScanCAValue(assembly, module, attribute, referrer, container, type, method, item, argumentName, add, depth + 1);
					break;
			}
		}

		private static string GetFixedArgumentName(int index) => $"Argument #{index}";

		private static string GetAttributeContainerKind(object container) => container switch
		{
			ModuleDef => "module",
			AssemblyDef => "assembly",
			TypeDef => "type",
			MethodDef => "method",
			_ => "attribute",
		};

		private void AddMatchedReference(
			LoadedAssembly assembly,
			ModuleDef module,
			StringReferenceKind kind,
			string literal,
			TypeDef? type,
			MethodDef? method,
			object container,
			object referrer,
			string? argumentName,
			string? attributeTypeName,
			Func<int?>? userStringToken,
			int ilOffset,
			string containerKind,
			Action<StringReferenceInfo> add)
		{
			_ct.ThrowIfCancellationRequested();

			// Baseline hides empty strings; callers already filtered. Match raw literal first
			// unless formatted matching is requested.
			string formatted;
			bool isVerbatim;
			string matchText;
			IReadOnlyList<StringMatchSpan> spans;
			if (_options.MatchFormattedString) {
				formatted = FormatLiteral(literal, out isVerbatim);
				matchText = formatted;
				if (!_matcher.TryMatch(matchText, out spans))
					return;
			}
			else {
				matchText = literal;
				if (!_matcher.TryMatch(matchText, out spans))
					return;
				formatted = FormatLiteral(literal, out isVerbatim);
			}

			var moduleName = module.Name?.String ?? assembly.Name;
			var typeFullName = type is not null ? DisplayFormatter.FormatTypeDefFullName(type) : "";
			var containerToken = GetToken(container);
			var referrerToken = GetToken(referrer);
			var typeToken = GetToken(type);
			var memberName = GetMemberName(referrer, container, method);
			var display = BuildDisplayText(kind, typeFullName, memberName, container, referrer, method,
				argumentName, attributeTypeName, ilOffset, literal);

			var info = new StringReferenceInfo(
				assembly,
				kind,
				literal,
				formatted,
				isVerbatim,
				moduleName,
				typeFullName,
				memberName,
				containerToken,
				referrerToken,
				typeToken,
				userStringToken?.Invoke(),
				ilOffset,
				containerKind)
			{
				ArgumentName = argumentName,
				AttributeTypeName = attributeTypeName,
				DisplayText = display,
				MatchText = matchText,
				MatchSpans = spans,
			};
			add(info);
		}

		private static string GetMemberName(object referrer, object container, MethodDef? method)
		{
			if (method is not null)
				return DisplayFormatter.FormatMethodSignature(method);
			switch (referrer) {
				case MethodDef md:
					return DisplayFormatter.FormatMethodSignature(md);
				case FieldDef field:
					return DisplayFormatter.FormatField(field);
				case PropertyDef property:
					return DisplayFormatter.FormatProperty(property);
				case EventDef evt:
					return DisplayFormatter.FormatEvent(evt);
				case ParamDef param:
					return param.Name?.String ?? "?";
				case GenericParam gp:
					return gp.Name?.String ?? "?";
				case TypeDef type:
					return DisplayFormatter.FormatTypeDefName(type);
				case ModuleDef module:
					return module.Name?.String ?? "";
				case AssemblyDef asm:
					return asm.Name?.String ?? "";
				default:
					return container.ToString() ?? "";
			}
		}

		private static string BuildDisplayText(
			StringReferenceKind kind,
			string typeFullName,
			string memberName,
			object container,
			object referrer,
			MethodDef? method,
			string? argumentName,
			string? attributeTypeName,
			int ilOffset,
			string literal)
		{
			var typeShort = typeFullName.Replace('/', '.');
			string owner;
			if (container is ModuleDef module)
				owner = module.Name?.String ?? "";
			else if (container is AssemblyDef asm)
				owner = asm.Name?.String ?? "";
			else if (referrer is TypeDef || container is TypeDef && referrer == container)
				owner = typeShort.Length > 0 ? typeShort : memberName;
			else if (typeShort.Length > 0 && memberName.Length > 0)
				owner = $"{typeShort}.{memberName}";
			else
				owner = typeShort.Length > 0 ? typeShort : memberName;

			if (kind == StringReferenceKind.IL)
				return $"{owner}+IL_{ilOffset:X4}";
			if (kind == StringReferenceKind.Constant) {
				if (referrer is ParamDef param)
					return $"{owner} parameter {param.Name}";
				return owner;
			}
			// Attribute
			if (referrer is ParamDef p)
				return $"{owner} parameter {p.Name} attribute {attributeTypeName} ({argumentName})";
			if (referrer is GenericParam gp)
				return $"{owner} generic parameter {gp.Name} attribute {attributeTypeName} ({argumentName})";
			if (referrer is FieldDef field)
				return $"{typeShort}.{field.Name} attribute {attributeTypeName} ({argumentName})";
			if (referrer is PropertyDef property)
				return $"{typeShort}.{property.Name} attribute {attributeTypeName} ({argumentName})";
			if (referrer is EventDef evt)
				return $"{typeShort}.{evt.Name} attribute {attributeTypeName} ({argumentName})";
			if (referrer is MethodDef md)
				return $"{owner} attribute {attributeTypeName} ({argumentName})";
			return $"{owner} attribute {attributeTypeName} ({argumentName})";
		}
	}

	private sealed class StopScanningException : Exception
	{
	}

	private sealed class StringReferenceMatcher
	{
		private readonly string _query;
		private readonly bool _matchCase;
		private readonly bool _wholeWord;
		private readonly Regex? _regex;

		private StringReferenceMatcher(string query, bool matchCase, bool wholeWord, Regex? regex)
		{
			_query = query;
			_matchCase = matchCase;
			_wholeWord = wholeWord;
			_regex = regex;
		}

		public static StringReferenceMatcher? Create(string query, StringReferenceSearchOptions options, out string? error)
		{
			error = null;
			if (options.UseRegex) {
				var regexOptions = RegexOptions.CultureInvariant;
				if (!options.MatchCase)
					regexOptions |= RegexOptions.IgnoreCase;
				try {
					var regex = new Regex(query, regexOptions, RegexTimeout);
					return new StringReferenceMatcher(query, options.MatchCase, options.WholeWord, regex);
				}
				catch (ArgumentException ex) {
					error = ex.Message;
					return null;
				}
			}
			return new StringReferenceMatcher(query, options.MatchCase, options.WholeWord, null);
		}

		public bool TryMatch(string text, out IReadOnlyList<StringMatchSpan> spans)
		{
			spans = Array.Empty<StringMatchSpan>();
			if (text is null)
				return false;

			// Empty query matches everything (baseline String Searcher shows every string when
			// the search box is empty). Existing IStringSearcherExtension keeps its own early
			// empty-query check for compatibility.
			if (_query.Length == 0) {
				spans = new[] { new StringMatchSpan(0, text.Length) };
				return true;
			}
			if (text.Length == 0)
				return false;

			var found = new List<StringMatchSpan>();
			if (_regex is not null) {
				try {
					foreach (Match match in _regex.Matches(text)) {
						if (!_wholeWord || IsWholeWord(text, match.Index, match.Length)) {
							if (match.Length > 0)
								found.Add(new StringMatchSpan(match.Index, match.Length));
							else {
								// zero-length regex matches still count as a match hit
								found.Add(new StringMatchSpan(match.Index, 0));
							}
						}
					}
				}
				catch (RegexMatchTimeoutException) {
					return false;
				}
				spans = found;
				return found.Count > 0;
			}

			var comparison = _matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			var index = 0;
			while (index <= text.Length - _query.Length) {
				var at = text.IndexOf(_query, index, comparison);
				if (at < 0)
					break;
				if (!_wholeWord || IsWholeWord(text, at, _query.Length)) {
					found.Add(new StringMatchSpan(at, _query.Length));
					if (found.Count >= 64)
						break;
				}
				index = at + 1;
			}
			spans = found;
			return found.Count > 0;
		}

		private bool IsWholeWord(string text, int start, int length)
		{
			if (length <= 0)
				return true;
			var queryStartsWithIdent = IsIdentifierChar(_query[0]);
			var queryEndsWithIdent = IsIdentifierChar(_query[^1]);
			var startOk = !queryStartsWithIdent || start == 0 || !IsIdentifierChar(text[start - 1]);
			var end = start + length;
			var endOk = !queryEndsWithIdent || end >= text.Length || !IsIdentifierChar(text[end]);
			return startOk && endOk;
		}

		private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
	}
}

/// <summary>
/// C#-style string literal formatting adapted from dnSpy.StringSearcher's StringFormatter
/// (GPLv3, Washi 2025).
/// </summary>
internal static class StringLiteralFormatter
{
	[ThreadStatic]
	private static StringBuilder? builder;

	public static string ToFormattedString(string value, out bool isVerbatim)
	{
		if (CanUseVerbatimString(value)) {
			isVerbatim = true;
			return GetFormattedVerbatimString(value);
		}
		isVerbatim = false;
		return GetFormattedString(value);
	}

	private static bool CanUseVerbatimString(string s)
	{
		bool foundBackslash = false;
		foreach (var c in s) {
			switch (c) {
				case '"':
					break;
				case '\\':
					foundBackslash = true;
					break;
				case '\a':
				case '\b':
				case '\f':
				case '\n':
				case '\r':
				case '\t':
				case '\v':
				case '\0':
				case '\u0085':
				case '\u2028':
				case '\u2029':
					return false;
				default:
					if (char.IsControl(c))
						return false;
					break;
			}
		}
		return foundBackslash;
	}

	private static string GetFormattedString(string value)
	{
		var sb = GetBuilder(value.Length + 2);
		sb.Append('"');
		foreach (var c in value) {
			switch (c) {
				case '\a': sb.Append(@"\a"); break;
				case '\b': sb.Append(@"\b"); break;
				case '\f': sb.Append(@"\f"); break;
				case '\n': sb.Append(@"\n"); break;
				case '\r': sb.Append(@"\r"); break;
				case '\t': sb.Append(@"\t"); break;
				case '\v': sb.Append(@"\v"); break;
				case '\\': sb.Append(@"\\"); break;
				case '\0': sb.Append(@"\0"); break;
				case '"': sb.Append("\\\""); break;
				default:
					if (char.IsControl(c)) {
						sb.Append(@"\u");
						sb.Append(((ushort)c).ToString("X4", CultureInfo.InvariantCulture));
					}
					else
						sb.Append(c);
					break;
			}
		}
		sb.Append('"');
		return sb.ToString();
	}

	private static string GetFormattedVerbatimString(string value)
	{
		var sb = GetBuilder(value.Length + 3);
		sb.Append("@\"");
		foreach (var c in value) {
			if (c == '"')
				sb.Append("\"\"");
			else
				sb.Append(c);
		}
		sb.Append('"');
		return sb.ToString();
	}

	private static StringBuilder GetBuilder(int capacity)
	{
		if (builder is null)
			builder = new StringBuilder();
		else
			builder.Clear();
		builder.EnsureCapacity(capacity);
		return builder;
	}
}

/// <summary>Reads the #US heap and maps each user string value to its metadata token.</summary>
internal static class UserStringTokenMapBuilder
{
	public static Dictionary<string, int> Build(LoadedAssembly assembly)
	{
		var map = new Dictionary<string, int>(StringComparer.Ordinal);
		try {
			var module = assembly.Module;
			var us = module.USStream;
			if (us is null || us.StreamLength <= 1)
				return map;
			var location = module.Location;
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
			while (position < (uint)bytes.Length) {
				var entryOffset = position;
				var first = bytes[position++];
				int byteLength;
				if ((first & 0x80) == 0) {
					byteLength = first;
				}
				else {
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
				try {
					value = module.ReadUserString(unchecked((uint)token));
				}
				catch {
					value = null;
				}
				if (value is not null && !map.ContainsKey(value))
					map[value] = token;
			}
		}
		catch {
			// If the heap cannot be read (for example an in-memory module), IL hits still
			// appear without a StringToken.
		}
		return map;
	}
}
