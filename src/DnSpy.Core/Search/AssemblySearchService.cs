using System.Diagnostics;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>Searches types, members and user strings across the assemblies loaded in a workspace.</summary>
public sealed class AssemblySearchService
{
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
	private readonly StringReferenceSearchService _stringReferences = new();

	/// <summary>
	/// Rich string-reference scan covering IL ldstr literals, constants and custom attribute
	/// arguments (the baseline String Searcher model). Use <see cref="Search"/> for the legacy
	/// flat SearchResult API.
	/// </summary>
	public StringReferenceSearchResponse SearchStringReferences(
		AssemblyWorkspace workspace,
		StringReferenceSearchOptions options,
		CancellationToken cancellationToken = default) =>
		_stringReferences.Search(workspace, options, cancellationToken);

	/// <summary>
	/// Rich baseline-style search with term matching, resources, framework/compiler-generated
	/// filters, scoped assembly/type locations, rich target kinds and implicit /regex/ syntax.
	/// </summary>
	public AdvancedSearchResponse SearchAdvanced(
		AssemblyWorkspace workspace,
		AdvancedSearchOptions options,
		CancellationToken cancellationToken = default) =>
		AdvancedSearchEngine.Search(workspace, options, cancellationToken);

	/// <summary>Convenience overload collecting rich string references for a query.</summary>
	public IReadOnlyList<StringReferenceInfo> CollectStringReferences(
		AssemblyWorkspace workspace,
		string query,
		bool matchCase = false,
		bool useRegex = false,
		bool wholeWord = false,
		bool matchFormattedString = false,
		StringReferenceKinds kinds = StringReferenceKinds.All,
		LoadedAssembly? assembly = null,
		int maxResults = int.MaxValue,
		CancellationToken cancellationToken = default)
	{
		var options = new StringReferenceSearchOptions {
			Query = query,
			MatchCase = matchCase,
			UseRegex = useRegex,
			WholeWord = wholeWord,
			MatchFormattedString = matchFormattedString,
			Kinds = kinds,
			Assembly = assembly,
			MaxResults = maxResults,
		};
		var response = _stringReferences.Search(workspace, options, cancellationToken);
		return response.Error is null ? response.References : Array.Empty<StringReferenceInfo>();
	}

	public SearchResponse Search(AssemblyWorkspace workspace, SearchOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(options);

		var stopwatch = Stopwatch.StartNew();
		var query = options.Query ?? "";
		if (string.IsNullOrWhiteSpace(query))
			return new SearchResponse(Array.Empty<SearchResult>(), 0, stopwatch.Elapsed);

		var matcher = Matcher.Create(query, options, out var regexError);
		if (matcher is null)
			return new SearchResponse(Array.Empty<SearchResult>(), 0, stopwatch.Elapsed, Error: regexError);

		var maxResults = options.MaxResults > 0 ? options.MaxResults : 2000;
		var assemblies = options.Assembly is { } scoped
			? new[] { scoped }
			: workspace.Assemblies;

		var results = new List<SearchResult>(Math.Min(maxResults, 256));
		var truncated = false;

		bool Add(SearchResult result)
		{
			if (results.Count >= maxResults)
			{
				truncated = true;
				return false;
			}
			results.Add(result);
			return true;
		}

		bool keepGoing = true;
		if (options.Kind is SearchKind.All or SearchKind.Types)
			keepGoing = SearchTypes(assemblies, matcher, Add, cancellationToken);
		if (keepGoing && options.Kind is SearchKind.All or SearchKind.Members)
			keepGoing = SearchMembers(assemblies, matcher, Add, cancellationToken);
		if (keepGoing && options.Kind is SearchKind.All or SearchKind.Strings)
			keepGoing = SearchStrings(assemblies, matcher, Add, cancellationToken);

		stopwatch.Stop();
		var total = truncated ? results.Count + 1 : results.Count;
		return new SearchResponse(results, total, stopwatch.Elapsed, Error: null, Truncated: truncated);
	}

	private static bool SearchTypes(
		IReadOnlyList<LoadedAssembly> assemblies,
		Matcher matcher,
		Func<SearchResult, bool> add,
		CancellationToken cancellationToken)
	{
		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var module = assembly.Module;
			foreach (var type in module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				var fullName = DisplayFormatter.FormatTypeDefFullName(type);
				if (!matcher.IsMatch(fullName))
					continue;

				var token = unchecked((int)type.MDToken.Raw);
				var result = new SearchResult(
					assembly,
					SearchResultKind.Type,
					token,
					fullName,
					$"type in {assembly.Name}",
					Detail: DescribeType(type, token));
				if (!add(result))
					return false;
			}
		}
		return true;
	}

	private static bool SearchMembers(
		IReadOnlyList<LoadedAssembly> assemblies,
		Matcher matcher,
		Func<SearchResult, bool> add,
		CancellationToken cancellationToken)
	{
		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var module = assembly.Module;
			foreach (var type in module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				var typeFullName = DisplayFormatter.FormatTypeDefFullName(type);
				var typeFullDot = typeFullName.Replace('/', '.');
				var typeShort = DisplayFormatter.FormatTypeDefName(type);

				foreach (var field in type.Fields)
				{
					var display = DisplayFormatter.FormatField(field);
					if (!MatchesMember(matcher, display, typeShort, typeFullDot))
						continue;
					if (!add(CreateMemberResult(assembly, SearchResultKind.Field, unchecked((int)field.MDToken.Raw), display, typeShort, typeFullName)))
						return false;
				}

				foreach (var method in type.Methods)
				{
					cancellationToken.ThrowIfCancellationRequested();
					var display = DisplayFormatter.FormatMethodSignature(method);
					if (!MatchesMember(matcher, display, typeShort, typeFullDot))
						continue;
					if (!add(CreateMemberResult(assembly, SearchResultKind.Method, unchecked((int)method.MDToken.Raw), display, typeShort, typeFullName)))
						return false;
				}

				foreach (var property in type.Properties)
				{
					var display = DisplayFormatter.FormatProperty(property);
					if (!MatchesMember(matcher, display, typeShort, typeFullDot))
						continue;
					if (!add(CreateMemberResult(assembly, SearchResultKind.Property, unchecked((int)property.MDToken.Raw), display, typeShort, typeFullName)))
						return false;
				}

				foreach (var evt in type.Events)
				{
					var display = DisplayFormatter.FormatEvent(evt);
					if (!MatchesMember(matcher, display, typeShort, typeFullDot))
						continue;
					if (!add(CreateMemberResult(assembly, SearchResultKind.Event, unchecked((int)evt.MDToken.Raw), display, typeShort, typeFullName)))
						return false;
				}
			}
		}
		return true;
	}

	private static bool MatchesMember(Matcher matcher, string memberDisplay, string typeShort, string typeFullDot)
	{
		if (matcher.IsMatch(memberDisplay))
			return true;
		if (matcher.IsMatch(typeFullDot))
			return true;
		if (matcher.IsMatch($"{typeFullDot}.{memberDisplay}"))
			return true;
		if (matcher.IsMatch($"{typeFullDot} {memberDisplay}"))
			return true;
		if (matcher.IsMatch($"{typeShort}.{memberDisplay}"))
			return true;
		if (matcher.IsMatch($"{typeShort} {memberDisplay}"))
			return true;
		return false;
	}

	private static SearchResult CreateMemberResult(
		LoadedAssembly assembly,
		SearchResultKind kind,
		int token,
		string display,
		string typeShort,
		string typeFullName)
	{
		var kindLabel = kind switch
		{
			SearchResultKind.Method => "method",
			SearchResultKind.Field => "field",
			SearchResultKind.Property => "property",
			SearchResultKind.Event => "event",
			_ => "member",
		};
		return new SearchResult(
			assembly,
			kind,
			token,
			$"{typeShort}.{display}",
			$"{kindLabel} in {typeFullName} — {assembly.Name}",
			Detail: $"{kindLabel} · 0x{token:X8}");
	}

	private static bool SearchStrings(
		IReadOnlyList<LoadedAssembly> assemblies,
		Matcher matcher,
		Func<SearchResult, bool> add,
		CancellationToken cancellationToken)
	{
		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var module = assembly.Module;
			Dictionary<string, int>? stringTokens = null;

			foreach (var type in module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				var typeFullName = DisplayFormatter.FormatTypeDefFullName(type);
				foreach (var method in type.Methods)
				{
					cancellationToken.ThrowIfCancellationRequested();
					CilBody? body;
					try
					{
						body = method.Body;
					}
					catch
					{
						continue;
					}
					if (body is null)
						continue;

					var methodToken = unchecked((int)method.MDToken.Raw);
					foreach (var instruction in body.Instructions)
					{
						if (instruction.OpCode.Code != Code.Ldstr)
							continue;
						var value = instruction.Operand as string;
						if (value is null || !matcher.IsMatch(value))
							continue;

						stringTokens ??= BuildUserStringTokenMap(module);
						int? stringToken = null;
						if (stringTokens.TryGetValue(value, out var foundToken))
							stringToken = foundToken;

						var title = TrimStringValue(value);
						var subtitle = $"string in {typeFullName}.{DisplayFormatter.FormatMethodName(method)} — {assembly.Name}";
						var detail = stringToken is { } st
							? $"user string 0x{st:X8} · IL_{instruction.Offset:X4}"
							: $"IL_{instruction.Offset:X4}";
						var result = new SearchResult(
							assembly,
							SearchResultKind.String,
							methodToken,
							title,
							subtitle,
							Detail: detail,
							StringToken: stringToken);
						if (!add(result))
							return false;
					}
				}
			}
		}
		return true;
	}

	private static string TrimStringValue(string value)
	{
		const int maxLength = 80;
		if (value.Length <= maxLength)
			return value;
		return value[..(maxLength - 1)] + "…";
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

	/// <summary>Maps each user string in the #US heap to its metadata token (0x70xxxxxx).</summary>
	private static Dictionary<string, int> BuildUserStringTokenMap(ModuleDefMD module)
	{
		var map = new Dictionary<string, int>(StringComparer.Ordinal);
		try
		{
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
					value = module.ReadUserString(unchecked((uint)token));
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
			// If the heap cannot be read (for example an in-memory module), hits still appear without a StringToken.
		}
		return map;
	}

	private sealed class Matcher
	{
		private readonly string _query;
		private readonly bool _matchCase;
		private readonly bool _wholeWord;
		private readonly Regex? _regex;

		private Matcher(string query, bool matchCase, bool wholeWord, Regex? regex)
		{
			_query = query;
			_matchCase = matchCase;
			_wholeWord = wholeWord;
			_regex = regex;
		}

		public static Matcher? Create(string query, SearchOptions options, out string? error)
		{
			error = null;
			if (options.UseRegex)
			{
				var regexOptions = RegexOptions.CultureInvariant;
				if (!options.MatchCase)
					regexOptions |= RegexOptions.IgnoreCase;
				try
				{
					var regex = new Regex(query, regexOptions, RegexTimeout);
					return new Matcher(query, options.MatchCase, options.WholeWord, regex);
				}
				catch (ArgumentException ex)
				{
					error = ex.Message;
					return null;
				}
			}
			return new Matcher(query, options.MatchCase, options.WholeWord, null);
		}

		public bool IsMatch(string text)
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

			var comparison = _matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			if (!_wholeWord)
				return text.IndexOf(_query, comparison) >= 0;

			var queryStartsWithIdent = IsIdentifierChar(_query[0]);
			var queryEndsWithIdent = IsIdentifierChar(_query[^1]);
			var index = 0;
			while (index <= text.Length - _query.Length)
			{
				var found = text.IndexOf(_query, index, comparison);
				if (found < 0)
					return false;
				var startOk = !queryStartsWithIdent || found == 0 || !IsIdentifierChar(text[found - 1]);
				var end = found + _query.Length;
				var endOk = !queryEndsWithIdent || end >= text.Length || !IsIdentifierChar(text[end]);
				if (startOk && endOk)
					return true;
				index = found + 1;
			}
			return false;
		}

		private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
	}
}
