using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.App.Services;

public sealed record SymbolNavigationTarget(
	LoadedAssembly? Assembly,
	AssemblyTreeNode? Node,
	bool SameDocument = false,
	int CaretLine = 0,
	int CaretColumn = 0,
	string? DisplayName = null,
	int TargetToken = 0,
	string? RuntimeAssemblyPath = null,
	string? RuntimeAssemblyName = null);

/// <summary>
/// Resolves identifiers and dotted member chains in decompiled C# text to explorer nodes or
/// in-document declarations (locals/parameters). Pure metadata/text logic; never throws.
/// </summary>
public sealed partial class CodeSymbolNavigator
{
	private readonly record struct ResolvedType(LoadedAssembly Assembly, TypeDef Type);

	private readonly record struct MemberMatch(
		LoadedAssembly Assembly,
		AssemblyTreeNode? Node,
		object Metadata,
		string Name,
		string DeclaringKey);

	private readonly record struct LocalDecl(int Line, int Column, string? TypeText);

	private readonly record struct LineInfo(int DepthBefore, int DepthAfter, string Code);

	private readonly record struct Token(string Text, int Start, int End, bool IsIdentifier);

	private sealed class DocumentAnalysisEntry
	{
		public required string Text { get; init; }
		public required string[] Lines { get; init; }
		public required LineInfo[] Infos { get; init; }
	}

	private readonly object _documentCacheLock = new();
	private readonly List<DocumentAnalysisEntry> _documentCache = new();
	private const int MaxDocumentCacheEntries = 8;

	private static readonly HashSet<string> ReservedKeywords = new(StringComparer.Ordinal)
	{
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
		"class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
		"enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
		"foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
		"long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
		"private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
		"try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
		"void", "volatile", "while",
	};

	// Contextual keywords that should not resolve as symbol names when clicked by themselves.
	private static readonly HashSet<string> RejectedContextualKeywords = new(StringComparer.Ordinal)
	{
		"var", "await", "async", "yield", "nameof", "when", "and", "or", "not", "with", "init",
		"required", "scoped", "partial", "alias", "global", "nint", "nuint", "dynamic",
	};

	private static readonly HashSet<string> BuiltInTypeKeywords = new(StringComparer.Ordinal)
	{
		"bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "long",
		"ulong", "short", "ushort", "object", "string", "void", "var", "dynamic", "nint", "nuint",
	};

	private static readonly HashSet<string> TypeDeclarationKeywords = new(StringComparer.Ordinal)
	{
		"class", "struct", "interface", "enum", "record",
	};

	/// <summary>
	/// Resolves the symbol at (lineIndex, columnIndex) (0-based) in a decompiled C# document.
	/// contextNode is the document's entity node (type, method, field, property, event or null).
	/// </summary>
	public SymbolNavigationTarget? Resolve(
		LoadedAssembly assembly,
		AssemblyTreeNode? contextNode,
		string documentText,
		int lineIndex,
		int columnIndex,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null)
	{
		try {
			if (assembly is null || string.IsNullOrEmpty(documentText))
				return null;
			var (rawLines, infos) = GetDocumentAnalysis(documentText);
			if (rawLines.Length == 0 || lineIndex < 0 || lineIndex >= rawLines.Length)
				return null;
			string clickedLine = rawLines[lineIndex];
			if (clickedLine.Length == 0)
				return null;
			int col = Math.Clamp(columnIndex, 0, clickedLine.Length);
			var assemblies = BuildAssemblyList(assembly, otherLoadedAssemblies);
			var contextAssembly = contextNode?.Assembly ?? assembly;
			var contextType = GetContextType(contextNode, contextAssembly);

			if (LooksLikeIL(documentText))
			{
				var ilName = ExtractIdentifierAt(clickedLine, col);
				if (string.IsNullOrEmpty(ilName))
					ilName = WordAt(clickedLine, col);
				var ilTarget = TryResolveIL(assembly, contextNode, documentText, rawLines, lineIndex, col, ilName, assemblies);
				if (ilTarget is not null)
					return ilTarget;
				return null;
			}
			if (LooksLikeVisualBasic(documentText))
			{
				var vbName = WordAt(clickedLine, col);
				var vbTarget = TryResolveVisualBasic(assembly, contextAssembly, contextNode, contextType,
					documentText, rawLines, lineIndex, col, vbName, assemblies);
				if (vbTarget is not null)
					return vbTarget;
				// fall through to generic lexical resolution if the VB heuristic had no answer
			}

			if (!TryExtractChain(clickedLine, col, out var segments, out bool isThis, out bool isBase))
				return null;
			if (segments.Count == 0)
				return null;

			string last = segments[^1];
			if (IsKeywordName(last) && last is not ("base" or "this"))
				return null;

			var scope = FindMemberScope(infos, lineIndex);

			if (segments.Count == 1) {
				var semantic = TryResolveSemantically(assembly, contextAssembly, contextNode, contextType,
					documentText, rawLines, lineIndex, col, segments[0], assemblies);
				if (semantic is not null)
					return semantic;
				return ResolveSingle(assembly, contextAssembly, contextNode, contextType, segments[0],
					rawLines, infos, lineIndex, col, scope, assemblies);
			}

			var semanticQualified = TryResolveSemantically(assembly, contextAssembly, contextNode, contextType,
				documentText, rawLines, lineIndex, col, segments[^1], assemblies);
			if (semanticQualified is not null)
				return semanticQualified;
			return ResolveQualified(assembly, contextAssembly, contextNode, contextType, segments, isThis, isBase,
				rawLines, infos, lineIndex, col, scope, assemblies);
		}
		catch {
			return null;
		}
	}

	private static string WordAt(string line, int column)
	{
		if (string.IsNullOrEmpty(line))
			return "";
		int col = Math.Clamp(column, 0, line.Length);
		int start = col;
		if (start > 0 && (start >= line.Length || !(char.IsLetterOrDigit(line[start]) || line[start] == '_')))
			start--;
		while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_'))
			start--;
		int end = start;
		while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] == '_'))
			end++;
		return end > start ? line[start..end] : "";
	}

	// ---------------------------------------------------------------------
	// Resolution
	// ---------------------------------------------------------------------

	private (string[] Lines, LineInfo[] Infos) GetDocumentAnalysis(string documentText)
	{
		lock (_documentCacheLock)
		{
			for (int i = 0; i < _documentCache.Count; i++) {
				var entry = _documentCache[i];
				if (!ReferenceEquals(entry.Text, documentText))
					continue;
				if (i != _documentCache.Count - 1) {
					_documentCache.RemoveAt(i);
					_documentCache.Add(entry);
				}
				return (entry.Lines, entry.Infos);
			}
		}
		var lines = SplitLines(documentText);
		var infos = BuildLineInfos(lines);
		lock (_documentCacheLock)
		{
			_documentCache.Add(new DocumentAnalysisEntry { Text = documentText, Lines = lines, Infos = infos });
			if (_documentCache.Count > MaxDocumentCacheEntries)
				_documentCache.RemoveRange(0, _documentCache.Count - MaxDocumentCacheEntries);
		}
		return (lines, infos);
	}

	private SymbolNavigationTarget? ResolveSingle(
		LoadedAssembly documentAssembly,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string name,
		string[] rawLines,
		LineInfo[] infos,
		int lineIndex,
		int col,
		(int Start, int End)? scope,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		// 1. Locals and parameters in the current member scope.
		var local = TryResolveLocal(name, infos, rawLines, lineIndex, col, scope, documentAssembly);
		if (local is not null)
			return local;

		// 2. The context type itself.
		if (contextType is not null && TypeMatchesSimpleOrFullName(contextType, name)) {
			var typeNode = FindTypeNode(contextAssembly, contextType) ?? contextNode;
			return new SymbolNavigationTarget(contextAssembly, typeNode, false, 0, 0, typeNode?.DisplayName ?? name);
		}

		// 3. Members of the context type or its hierarchy.
		if (contextType is not null) {
			var root = new ResolvedType(contextAssembly, contextType);
			var member = FindMemberInHierarchy(root, name, assemblies, baseFirst: false, rawLines[lineIndex]);
			if (member is not null)
				return ToTarget(member.Value);
		}

		// 4. Types in the current assembly then other loaded assemblies.
		var resolvedType = TryResolveTypeName(name, assemblies);
		if (resolvedType is not null) {
			var node = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type);
			return new SymbolNavigationTarget(resolvedType.Value.Assembly, node, false, 0, 0,
				node?.DisplayName ?? StripArity(resolvedType.Value.Type.Name?.String));
		}

		// 5. Unique member elsewhere in the loaded assemblies.
		return FindUniqueMember(name, documentAssembly, assemblies);
	}

	private SymbolNavigationTarget? ResolveQualified(
		LoadedAssembly documentAssembly,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		List<string> segments,
		bool isThis,
		bool isBase,
		string[] rawLines,
		LineInfo[] infos,
		int lineIndex,
		int col,
		(int Start, int End)? scope,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		string last = segments[^1];

		if (isThis || isBase) {
			if (contextType is null)
				return null;
			var root = new ResolvedType(contextAssembly, contextType);
			var member = FindMemberInHierarchy(root, last, assemblies, baseFirst: isBase);
			return member is not null ? ToTarget(member.Value) : null;
		}

		// 1. Longest prefix that names a type (covers Namespace.Type.Member and Type.Member).
		for (int k = segments.Count; k >= 1; k--) {
			string prefix = string.Join(".", segments.GetRange(0, k));
			var resolvedType = TryResolveTypeName(prefix, assemblies);
			if (resolvedType is null)
				continue;
			if (k == segments.Count) {
				var node = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type) ?? contextNode;
				return new SymbolNavigationTarget(resolvedType.Value.Assembly, node, false, 0, 0,
					node?.DisplayName ?? StripArity(resolvedType.Value.Type.Name?.String));
			}
			var remaining = segments.GetRange(k, segments.Count - k);
			var memberTarget = ResolveMemberChain(resolvedType.Value, remaining, assemblies, rawLines[lineIndex]);
			if (memberTarget is not null)
				return memberTarget;
			return null;
		}

		// 2. First segment may be a variable/parameter/field/property whose type is known.
		if (segments.Count >= 2) {
			var qualifierType = ResolveQualifierType(segments[0], contextAssembly, contextType, rawLines, infos,
				lineIndex, col, scope, assemblies);
			if (qualifierType is not null) {
				var remaining = segments.GetRange(1, segments.Count - 1);
				var memberTarget = ResolveMemberChain(qualifierType.Value, remaining, assemblies, rawLines[lineIndex]);
				if (memberTarget is not null)
					return memberTarget;
			}
		}

		// 3. Unresolved qualifier: only accept a unique member across the current assembly.
		return FindUniqueMember(last, documentAssembly, assemblies);
	}

	private SymbolNavigationTarget? ResolveMemberChain(
		ResolvedType current,
		List<string> remaining,
		IReadOnlyList<LoadedAssembly> assemblies,
		string? callLine = null)
	{
		for (int i = 0; i < remaining.Count; i++) {
			string name = remaining[i];
			var member = FindMemberInHierarchy(current, name, assemblies, baseFirst: false, callLine);
			if (member is null)
				return null;
			if (i == remaining.Count - 1)
				return ToTarget(member.Value);
			var nextType = ResolveMemberType(member.Value.Metadata, assemblies);
			if (nextType is null)
				return null;
			current = nextType.Value;
		}
		return null;
	}

	private ResolvedType? ResolveQualifierType(
		string qualifier,
		LoadedAssembly contextAssembly,
		TypeDef? contextType,
		string[] rawLines,
		LineInfo[] infos,
		int lineIndex,
		int col,
		(int Start, int End)? scope,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		// Local variable / parameter declaration with an explicit type.
		if (scope is not null) {
			var decls = CollectDeclarations(qualifier, infos, rawLines, scope.Value.Start, scope.Value.End);
			var best = PickDeclaration(decls, lineIndex, col);
			if (best is not null && !string.IsNullOrWhiteSpace(best.Value.TypeText)) {
				var resolved = TryResolveTypeName(best.Value.TypeText, assemblies);
				if (resolved is not null)
					return resolved;
			}
		}

		// Field / property / event / nested type on the context type.
		if (contextType is not null) {
			var member = FindMemberInHierarchy(new ResolvedType(contextAssembly, contextType), qualifier, assemblies,
				baseFirst: false);
			if (member is not null) {
				var resolved = ResolveMemberType(member.Value.Metadata, assemblies);
				if (resolved is not null)
					return resolved;
			}
		}

		return null;
	}

	// ---------------------------------------------------------------------
	// Local / parameter declarations
	// ---------------------------------------------------------------------

	private static SymbolNavigationTarget? TryResolveLocal(
		string name,
		LineInfo[] infos,
		string[] rawLines,
		int lineIndex,
		int col,
		(int Start, int End)? scope,
		LoadedAssembly assembly)
	{
		if (scope is null)
			return null;
		var decls = CollectDeclarations(name, infos, rawLines, scope.Value.Start, scope.Value.End);
		var best = PickDeclaration(decls, lineIndex, col);
		if (best is null)
			return null;
		return new SymbolNavigationTarget(assembly, null, SameDocument: true,
			CaretLine: best.Value.Line + 1,
			CaretColumn: best.Value.Column + 1,
			DisplayName: name);
	}

	private static LocalDecl? PickDeclaration(List<LocalDecl> decls, int clickLine, int clickCol)
	{
		if (decls.Count == 0)
			return null;
		LocalDecl? bestBefore = null;
		LocalDecl? bestAfter = null;
		foreach (var d in decls) {
			if (d.Line < clickLine || (d.Line == clickLine && d.Column <= clickCol)) {
				if (bestBefore is null || d.Line > bestBefore.Value.Line ||
					(d.Line == bestBefore.Value.Line && d.Column > bestBefore.Value.Column))
					bestBefore = d;
			}
			else {
				if (bestAfter is null || d.Line < bestAfter.Value.Line ||
					(d.Line == bestAfter.Value.Line && d.Column < bestAfter.Value.Column))
					bestAfter = d;
			}
		}
		return bestBefore ?? bestAfter;
	}

	private static List<LocalDecl> CollectDeclarations(string name, LineInfo[] infos, string[] rawLines, int startLine, int endLine)
	{
		var results = new List<LocalDecl>();
		startLine = Math.Max(0, startLine);
		endLine = Math.Min(infos.Length - 1, endLine);
		for (int i = startLine; i <= endLine; i++) {
			string masked = infos[i].Code;
			if (masked.Length == 0)
				continue;
			if (masked.IndexOf(name, StringComparison.Ordinal) < 0)
				continue;
			foreach (var (column, typeText) in FindDeclaratorsInLine(masked, name))
				results.Add(new LocalDecl(i, column, typeText));
		}
		return results;
	}

	private static List<(int Column, string? TypeText)> FindDeclaratorsInLine(string maskedLine, string name)
	{
		var results = new List<(int, string?)>();
		var tokens = Tokenize(maskedLine);
		if (tokens.Count == 0)
			return results;

		for (int i = 0; i < tokens.Count; i++) {
			var tok = tokens[i];
			if (!tok.IsIdentifier || !string.Equals(tok.Text, name, StringComparison.Ordinal))
				continue;
			if (i + 1 < tokens.Count && tokens[i + 1].Text == "(")
				continue;
			if (IsDeclaratorContext(tokens, i, out string? typeText))
				results.Add((tok.Start, typeText));
		}

		AddLambdaParams(tokens, name, results);
		AddVarDeconstruction(tokens, name, results);
		AddQueryDeclarators(tokens, name, results);
		return results;
	}

	private static bool IsDeclaratorContext(List<Token> tokens, int index, out string? typeText)
	{
		typeText = null;
		if (index <= 0)
			return false;
		var prev = tokens[index - 1];
		if (prev.Text is "." or "?." or "::" or "->")
			return false;

		if (prev.IsIdentifier) {
			if (ReservedKeywords.Contains(prev.Text) && !BuiltInTypeKeywords.Contains(prev.Text))
				return false;
			if (RejectedContextualKeywords.Contains(prev.Text) && prev.Text != "var")
				return false;
			if (prev.Text is "get" or "set" or "add" or "remove" or "value" or "from" or "select" or "where"
				or "group" or "into" or "let" or "orderby" or "join" or "on" or "equals" or "by")
				return false;
			typeText = prev.Text;
			return true;
		}

		switch (prev.Text) {
			case ">": {
				int lt = FindMatchingOpen(tokens, index - 1, "<", ">");
				if (lt > 0 && tokens[lt - 1].IsIdentifier && tokens[lt].Start == tokens[lt - 1].End) {
					// Require the closing '>' tokens to be adjacent (generic syntax, not a comparison).
					if (index - 2 >= 0 && tokens[index - 1].Start == tokens[index - 2].End) {
						typeText = tokens[lt - 1].Text;
						return true;
					}
				}
				return false;
			}
			case "]": {
				if (index >= 3 && tokens[index - 2].Text == "[" && tokens[index - 3].IsIdentifier &&
					tokens[index - 2].Start == tokens[index - 3].End &&
					prev.Start == tokens[index - 2].End) {
					typeText = tokens[index - 3].Text;
					return true;
				}
				return false;
			}
			case "?": {
				if (index >= 2 && prev.Start == tokens[index - 2].End) {
					var pp = tokens[index - 2];
					if (pp.IsIdentifier) {
						typeText = pp.Text;
						return true;
					}
					if (pp.Text is ">" or "]") {
						typeText = DeriveTypeName(tokens, index - 2);
						return true;
					}
				}
				return false;
			}
			case "}": {
				if (HasKeywordBefore(tokens, index, "is")) {
					typeText = FindTypeAfterIs(tokens, index);
					return true;
				}
				return false;
			}
			case ")": {
				if (HasKeywordBefore(tokens, index, "is")) {
					typeText = FindTypeAfterIs(tokens, index);
					return true;
				}
				return false;
			}
			default:
				return false;
		}
	}

	private static string? DeriveTypeName(List<Token> tokens, int typeEndIndex)
	{
		if (typeEndIndex < 0 || typeEndIndex >= tokens.Count)
			return null;
		var tok = tokens[typeEndIndex];
		if (tok.IsIdentifier)
			return tok.Text;
		if (tok.Text == ">") {
			int lt = FindMatchingOpen(tokens, typeEndIndex, "<", ">");
			if (lt > 0 && tokens[lt - 1].IsIdentifier)
				return tokens[lt - 1].Text;
		}
		if (tok.Text == "]") {
			if (typeEndIndex >= 2 && tokens[typeEndIndex - 1].Text == "[" && tokens[typeEndIndex - 2].IsIdentifier)
				return tokens[typeEndIndex - 2].Text;
		}
		if (tok.Text == "?" && typeEndIndex > 0)
			return DeriveTypeName(tokens, typeEndIndex - 1);
		return null;
	}

	private static void AddLambdaParams(List<Token> tokens, string name, List<(int, string?)> results)
	{
		for (int i = 0; i < tokens.Count; i++) {
			if (tokens[i].Text != "=>")
				continue;
			if (i == 0)
				continue;
			var prev = tokens[i - 1];
			if (prev.IsIdentifier && string.Equals(prev.Text, name, StringComparison.Ordinal)) {
				bool prevOk = i - 2 < 0 || tokens[i - 2].Text is "(" or "," or "=" or "return" or "?";
				if (prevOk)
					results.Add((prev.Start, null));
				continue;
			}
			if (prev.Text != ")")
				continue;
			int open = FindMatchingOpen(tokens, i - 1, "(", ")");
			if (open < 0)
				continue;
			// Split parameter group by top-level commas; single bare identifier segments are
			// untyped lambda parameters.
			int segStart = open + 1;
			int depth = 0;
			for (int j = open + 1; j <= i - 1; j++) {
				bool atEnd = j == i - 1;
				string t = tokens[j].Text;
				if (!atEnd) {
					if (t is "(" or "[" or "<")
						depth++;
					else if (t is ")" or "]" or ">")
						depth--;
				}
				if (atEnd || (t == "," && depth == 0)) {
					if (j - segStart == 1) {
						var p = tokens[segStart];
						if (p.IsIdentifier && string.Equals(p.Text, name, StringComparison.Ordinal))
							results.Add((p.Start, null));
					}
					segStart = j + 1;
				}
			}
		}
	}

	private static void AddVarDeconstruction(List<Token> tokens, string name, List<(int, string?)> results)
	{
		for (int i = 0; i < tokens.Count - 1; i++) {
			if (!tokens[i].IsIdentifier || tokens[i].Text != "var" || tokens[i + 1].Text != "(")
				continue;
			int close = FindMatchingOpen(tokens, i + 1, "(", ")");
			if (close < 0)
				continue;
			for (int j = i + 2; j < close; j++) {
				if (tokens[j].IsIdentifier && string.Equals(tokens[j].Text, name, StringComparison.Ordinal))
					results.Add((tokens[j].Start, null));
			}
		}
	}

	private static void AddQueryDeclarators(List<Token> tokens, string name, List<(int, string?)> results)
	{
		for (int i = 0; i < tokens.Count - 1; i++) {
			if (!tokens[i].IsIdentifier)
				continue;
			string kw = tokens[i].Text;
			if (kw is "from" or "join" or "let" or "into") {
				if (tokens[i + 1].IsIdentifier && string.Equals(tokens[i + 1].Text, name, StringComparison.Ordinal)) {
					if (kw == "from" || kw == "join") {
						if (i + 2 < tokens.Count && tokens[i + 2].Text == "in")
							results.Add((tokens[i + 1].Start, null));
					}
					else {
						results.Add((tokens[i + 1].Start, null));
					}
				}
			}
		}
	}

	private static bool HasKeywordBefore(List<Token> tokens, int beforeIndex, string keyword)
	{
		for (int i = beforeIndex - 1; i >= 0; i--) {
			if (tokens[i].IsIdentifier && tokens[i].Text == keyword)
				return true;
			if (tokens[i].Text is ";" or "{" or "}")
				break;
		}
		return false;
	}

	private static string? FindTypeAfterIs(List<Token> tokens, int beforeIndex)
	{
		for (int i = beforeIndex - 1; i >= 0; i--) {
			if (tokens[i].IsIdentifier && tokens[i].Text == "is") {
				if (i + 1 < beforeIndex) {
					int t = i + 1;
					if (tokens[t].Text == "not" && t + 1 < beforeIndex)
						t++;
					if (tokens[t].IsIdentifier)
						return tokens[t].Text;
				}
				return null;
			}
			if (tokens[i].Text is ";" or "{" or "}")
				break;
		}
		return null;
	}

	// ---------------------------------------------------------------------
	// Document structure (brace depths, enclosing member scope)
	// ---------------------------------------------------------------------

	private static LineInfo[] BuildLineInfos(string[] rawLines)
	{
		var masked = MaskCode(rawLines);
		var infos = new LineInfo[rawLines.Length];
		int depth = 0;
		for (int i = 0; i < rawLines.Length; i++) {
			string code = masked[i];
			int before = depth;
			for (int j = 0; j < code.Length; j++) {
				if (code[j] == '{')
					depth++;
				else if (code[j] == '}' && depth > 0)
					depth--;
			}
			infos[i] = new LineInfo(before, depth, code);
		}
		return infos;
	}

	private static string[] MaskCode(string[] lines)
	{
		var result = new string[lines.Length];
		bool inBlockComment = false;
		bool inVerbatimString = false;
		for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++) {
			string line = lines[lineIndex] ?? string.Empty;
			var chars = line.ToCharArray();
			bool inString = false;
			bool inChar = false;
			bool inVerbatim = inVerbatimString;
			for (int i = 0; i < chars.Length; i++) {
				char c = chars[i];
				char next = i + 1 < chars.Length ? chars[i + 1] : '\0';
				if (inBlockComment) {
					chars[i] = ' ';
					if (c == '*' && next == '/') {
						chars[i + 1] = ' ';
						i++;
						inBlockComment = false;
					}
					continue;
				}
				if (inVerbatim) {
					if (c == '"') {
						chars[i] = ' ';
						if (next == '"') {
							chars[i + 1] = ' ';
							i++;
						}
						else {
							inVerbatim = false;
							inVerbatimString = false;
						}
					}
					else {
						chars[i] = ' ';
					}
					continue;
				}
				if (inString) {
					chars[i] = ' ';
					if (c == '\\' && i + 1 < chars.Length) {
						chars[i + 1] = ' ';
						i++;
					}
					else if (c == '"') {
						inString = false;
					}
					continue;
				}
				if (inChar) {
					chars[i] = ' ';
					if (c == '\\' && i + 1 < chars.Length) {
						chars[i + 1] = ' ';
						i++;
					}
					else if (c == '\'') {
						inChar = false;
					}
					continue;
				}
				if (c == '/' && next == '/') {
					for (int j = i; j < chars.Length; j++)
						chars[j] = ' ';
					break;
				}
				if (c == '/' && next == '*') {
					chars[i] = ' ';
					chars[i + 1] = ' ';
					i++;
					inBlockComment = true;
					continue;
				}
				if (c == '@' && next == '"') {
					chars[i] = ' ';
					chars[i + 1] = ' ';
					i++;
					inVerbatim = true;
					inVerbatimString = true;
					continue;
				}
				if (c == '$' && next == '@' && i + 2 < chars.Length && chars[i + 2] == '"') {
					chars[i] = ' ';
					chars[i + 1] = ' ';
					chars[i + 2] = ' ';
					i += 2;
					inVerbatim = true;
					inVerbatimString = true;
					continue;
				}
				if ((c == '$' || c == '@') && next == '"') {
					chars[i] = ' ';
					chars[i + 1] = ' ';
					i++;
					if (c == '@') {
						inVerbatim = true;
						inVerbatimString = true;
					}
					else {
						inString = true;
					}
					continue;
				}
				if (c == '"') {
					chars[i] = ' ';
					inString = true;
					continue;
				}
				if (c == '\'') {
					chars[i] = ' ';
					inChar = true;
					continue;
				}
			}
			result[lineIndex] = new string(chars);
		}
		return result;
	}

	private static (int Start, int End)? FindMemberScope(LineInfo[] infos, int clickLine)
	{
		int n = infos.Length;
		if (n == 0 || clickLine < 0 || clickLine >= n)
			return null;

		int typeOpen = -1;
		for (int i = Math.Min(clickLine, n - 1); i >= 0; i--) {
			if (IsTypeBlockOpen(infos, i)) {
				typeOpen = i;
				break;
			}
		}
		if (typeOpen < 0) {
			// Method-only document without a type wrapper: treat the whole document as one scope.
			return (0, n - 1);
		}
		if (clickLine <= typeOpen)
			return null;
		int typeBodyDepth = infos[typeOpen].DepthBefore + 1;
		if (infos[clickLine].DepthBefore < typeBodyDepth)
			return null;

		int bodyOpen = -1;
		if (infos[clickLine].DepthBefore > typeBodyDepth) {
			for (int i = clickLine; i > typeOpen; i--) {
				if (infos[i].DepthBefore == typeBodyDepth && infos[i].DepthAfter > typeBodyDepth) {
					bodyOpen = i;
					break;
				}
			}
		}
		else if (infos[clickLine].DepthAfter > infos[clickLine].DepthBefore && clickLine > typeOpen) {
			bodyOpen = clickLine;
		}
		else {
			for (int i = clickLine + 1; i < n; i++) {
				if (infos[i].DepthBefore < typeBodyDepth)
					break;
				string t = infos[i].Code.Trim();
				if (t.Length == 0 || t.EndsWith(";") || t == "}" || t.StartsWith("}"))
					break;
				if (infos[i].DepthBefore == typeBodyDepth && infos[i].DepthAfter > typeBodyDepth) {
					bodyOpen = i;
					break;
				}
			}
		}
		if (bodyOpen < 0)
			return null;

		int headerStart = bodyOpen;
		for (int i = bodyOpen - 1; i > typeOpen; i--) {
			if (infos[i].DepthBefore != typeBodyDepth)
				break;
			string t = infos[i].Code.Trim();
			if (t.Length == 0)
				break;
			if (t == "}" || t == "{" || t.EndsWith(";") || t.EndsWith("{") || t.EndsWith("}"))
				break;
			if (IsTypeBlockOpen(infos, i))
				break;
			headerStart = i;
		}
		if (clickLine < bodyOpen && clickLine < headerStart)
			headerStart = clickLine;

		int bodyEnd = n - 1;
		for (int i = bodyOpen; i < n; i++) {
			if (i == bodyOpen) {
				if (infos[i].DepthAfter <= typeBodyDepth && infos[i].DepthAfter == infos[i].DepthBefore) {
					bodyEnd = i;
					break;
				}
				continue;
			}
			if (infos[i].DepthAfter <= typeBodyDepth) {
				bodyEnd = i;
				break;
			}
		}
		return (headerStart, bodyEnd);
	}

	private static bool IsTypeBlockOpen(LineInfo[] infos, int index)
	{
		if (index < 0 || index >= infos.Length)
			return false;
		if (infos[index].DepthAfter <= infos[index].DepthBefore)
			return false;
		string code = infos[index].Code;
		int brace = code.IndexOf('{');
		string beforeBrace = brace >= 0 ? code.Substring(0, brace) : code;
		if (ContainsTypeDeclarationKeyword(beforeBrace))
			return true;
		for (int j = index - 1; j >= Math.Max(0, index - 6); j--) {
			if (infos[j].DepthBefore != infos[index].DepthBefore)
				break;
			string t = infos[j].Code.Trim();
			if (t.Length == 0)
				break;
			if (t.StartsWith("["))
				continue;
			if (ContainsTypeDeclarationKeyword(t))
				return true;
			if (t.EndsWith(";") || t.EndsWith("}") || t.StartsWith("}") || t.EndsWith("{"))
				break;
		}
		return false;
	}

	private static bool ContainsTypeDeclarationKeyword(string text)
	{
		if (string.IsNullOrEmpty(text))
			return false;
		foreach (var tok in Tokenize(text)) {
			if (tok.IsIdentifier && TypeDeclarationKeywords.Contains(tok.Text))
				return true;
		}
		return false;
	}

	// ---------------------------------------------------------------------
	// Chain extraction
	// ---------------------------------------------------------------------

	private static bool TryExtractChain(string line, int column, out List<string> segments, out bool isThis, out bool isBase)
	{
		segments = new List<string>();
		isThis = false;
		isBase = false;
		if (string.IsNullOrEmpty(line))
			return false;

		int pos = Math.Clamp(column, 0, line.Length);
		if (pos >= line.Length || !IsChainChar(line[pos])) {
			if (pos > 0 && IsChainChar(line[pos - 1]))
				pos--;
			else
				return false;
		}

		// Find the clicked identifier start/end.
		int start = pos;
		while (start > 0 && IsChainChar(line[start - 1]))
			start--;
		int end = pos;
		while (end < line.Length && IsChainChar(line[end]))
			end++;

		// '@verbatim' identifier prefix.
		if (start > 0 && line[start - 1] == '@') {
			start--;
			if (start > 0 && IsChainChar(line[start - 1]))
				return false;
			if (start + 1 >= line.Length || !IsIdentStart(line[start + 1]))
				return false;
		}
		else if (!IsIdentStart(line[start])) {
			return false;
		}

		string clicked = line.Substring(start, end - start).TrimStart('@');
		if (clicked.Length == 0)
			return false;

		var left = new List<string>();
		int curStart = start;
		// Expand left across '.' / '?.' / '::' qualified chains.
		while (curStart > 0) {
			int p = curStart - 1;
			if (p <= 0 || line[p] != '.')
				break;
			if (line[p - 1] == '.')
				break;
			int prevEnd = p - 1;
			if (line[prevEnd] == '?') {
				prevEnd--;
				if (prevEnd < 0)
					break;
			}
			// Parse optional generic arguments ending at prevEnd.
			if (line[prevEnd] == '>') {
				int angle = FindMatchingGenericOpenBackwards(line, prevEnd);
				if (angle <= 0)
					break;
				prevEnd = angle - 1;
			}
			if (prevEnd < 0 || !IsChainChar(line[prevEnd]))
				break;
			int prevStart = prevEnd;
			while (prevStart > 0 && IsChainChar(line[prevStart - 1]))
				prevStart--;
			if (prevStart > 0 && line[prevStart - 1] == '@')
				prevStart--;
			if (!IsIdentStart(line[prevStart] == '@' && prevStart + 1 < line.Length ? line[prevStart + 1] : line[prevStart]))
				break;
			string seg = line.Substring(prevStart, prevEnd - prevStart + 1).TrimStart('@');
			if (seg.Length == 0)
				break;
			left.Insert(0, seg);
			curStart = prevStart;

			// global:: prefix is not part of the qualified name.
			if (curStart >= 2 && line[curStart - 1] == ':' && line[curStart - 2] == ':') {
				if (left.Count > 0 && left[0] == "global")
					left.RemoveAt(0);
				break;
			}
		}

		// Handle global:: directly preceding the clicked identifier.
		if (curStart >= 2 && line[curStart - 1] == ':' && line[curStart - 2] == ':' && left.Count == 0) {
			// Nothing before global::; leave clicked as-is.
		}

		segments.AddRange(left);
		segments.Add(clicked);

		// Leading this/base qualifiers are flags, not part of the member name.
		int index = 0;
		while (index < segments.Count - 1) {
			if (segments[index] == "this") {
				isThis = true;
				index++;
			}
			else if (segments[index] == "base") {
				isBase = true;
				index++;
			}
			else if (segments[index] == "global") {
				index++;
			}
			else {
				break;
			}
		}
		if (index > 0)
			segments.RemoveRange(0, index);

		return segments.Count > 0;
	}

	private static bool IsChainChar(char c) => char.IsLetterOrDigit(c) || c == '_';
	private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';

	private static int FindMatchingGenericOpenBackwards(string line, int closeIndex)
	{
		int depth = 0;
		for (int i = closeIndex; i >= 0; i--) {
			char c = line[i];
			if (c == '>')
				depth++;
			else if (c == '<') {
				depth--;
				if (depth == 0)
					return i;
			}
			else if (c == ';' || c == '{' || c == '}')
				return -1;
		}
		return -1;
	}

	private static bool IsKeywordName(string name) =>
		ReservedKeywords.Contains(name) || RejectedContextualKeywords.Contains(name) ||
		name is "get" or "set" or "add" or "remove" or "when" or "where" or "select" or "group" or
			"into" or "let" or "orderby" or "join" or "on" or "equals" or "by" or "ascending" or
			"descending" or "from";

	// ---------------------------------------------------------------------
	// Context / member lookup
	// ---------------------------------------------------------------------

	private static TypeDef? GetContextType(AssemblyTreeNode? contextNode, LoadedAssembly assembly)
	{
		if (contextNode is null)
			return null;
		try {
			for (var node = contextNode; node is not null; node = node.Parent) {
				if (node.MetadataObject is TypeDef td)
					return td;
				if (node.MetadataObject is MethodDef md)
					return md.DeclaringType;
				if (node.MetadataObject is FieldDef fd)
					return fd.DeclaringType;
				if (node.MetadataObject is PropertyDef pd)
					return pd.DeclaringType;
				if (node.MetadataObject is EventDef ed)
					return ed.DeclaringType;
				if (node.Kind == AssemblyNodeKind.Type && node.Token != 0) {
					var byToken = assembly.FindNodeByToken(node.Token)?.MetadataObject as TypeDef;
					if (byToken is not null)
						return byToken;
				}
			}
		}
		catch {
			// fall through
		}
		return null;
	}

	private static MemberMatch? FindMemberInHierarchy(
		ResolvedType root,
		string name,
		IReadOnlyList<LoadedAssembly> assemblies,
		bool baseFirst,
		string? callLine = null)
	{
		var hierarchy = BuildHierarchy(root, assemblies, baseFirst);
		foreach (var rt in hierarchy) {
			var match = FindMemberInSingleType(rt, name, callLine);
			if (match is not null)
				return match;
		}
		return null;
	}

	private static List<ResolvedType> BuildHierarchy(ResolvedType root, IReadOnlyList<LoadedAssembly> assemblies, bool baseFirst)
	{
		var result = new List<ResolvedType>();
		var visited = new HashSet<string>(StringComparer.Ordinal);

		void Visit(ResolvedType rt)
		{
			string key = (rt.Assembly.Path ?? "") + "|" + NormalizeTypeFullName(rt.Type);
			if (!visited.Add(key))
				return;
			result.Add(rt);
			try {
				if (rt.Type.BaseType is { } baseRef) {
					var resolvedBase = ResolveTypeRef(baseRef, rt.Assembly, assemblies);
					if (resolvedBase is not null)
						Visit(resolvedBase.Value);
				}
			}
			catch {
				// ignore unresolved base type
			}
			try {
				foreach (var iface in rt.Type.Interfaces) {
					var resolvedIface = ResolveTypeRef(iface.Interface, rt.Assembly, assemblies);
					if (resolvedIface is not null)
						Visit(resolvedIface.Value);
				}
			}
			catch {
				// ignore unresolved interface
			}
		}

		Visit(root);
		if (baseFirst && result.Count > 1) {
			var self = result[0];
			result.RemoveAt(0);
			result.Add(self);
		}
		return result;
	}

	private static ResolvedType? ResolveTypeRef(ITypeDefOrRef? typeRef, LoadedAssembly hint, IReadOnlyList<LoadedAssembly> assemblies)
	{
		if (typeRef is null)
			return null;
		if (typeRef is TypeDef td) {
			var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, td.Module)) ?? hint;
			return new ResolvedType(owner, td);
		}
		string? fullName = null;
		try {
			fullName = typeRef.FullName;
		}
		catch {
			// ignore
		}
		if (string.IsNullOrEmpty(fullName))
			return null;
		string normalized = NormalizeTypeNameString(fullName);
		foreach (var asm in assemblies) {
			if (asm.FindTypeDefByNormalizedName(normalized) is { } indexed)
				return new ResolvedType(asm, indexed);
		}
		foreach (var asm in assemblies) {
			foreach (var t in SafeTypes(asm)) {
				if (string.Equals(NormalizeTypeFullName(t), normalized, StringComparison.Ordinal))
					return new ResolvedType(asm, t);
			}
		}
		return null;
	}

	private static MemberMatch? FindMemberInSingleType(ResolvedType rt, string name, string? callLine = null)
	{
		try {
			string declaringKey = (rt.Assembly.Path ?? "") + "|" + NormalizeTypeFullName(rt.Type);
			foreach (var nested in rt.Type.NestedTypes) {
				if (string.Equals(StripArity(nested.Name?.String), name, StringComparison.Ordinal)) {
					var node = FindTypeNode(rt.Assembly, nested);
					return new MemberMatch(rt.Assembly, node, nested, name, declaringKey);
				}
			}
			foreach (var field in rt.Type.Fields) {
				if (string.Equals(field.Name?.String, name, StringComparison.Ordinal)) {
					var node = FindNodeByToken(rt.Assembly, (int)field.MDToken.Raw);
					return new MemberMatch(rt.Assembly, node, field, name, declaringKey);
				}
			}
			foreach (var property in rt.Type.Properties) {
				if (string.Equals(property.Name?.String, name, StringComparison.Ordinal)) {
					var node = FindNodeByToken(rt.Assembly, (int)property.MDToken.Raw);
					return new MemberMatch(rt.Assembly, node, property, name, declaringKey);
				}
			}
			foreach (var evt in rt.Type.Events) {
				if (string.Equals(evt.Name?.String, name, StringComparison.Ordinal)) {
					var node = FindNodeByToken(rt.Assembly, (int)evt.MDToken.Raw);
					return new MemberMatch(rt.Assembly, node, evt, name, declaringKey);
				}
			}
			MethodDef? bestMethod = null;
			int bestScore = int.MinValue;
			foreach (var method in rt.Type.Methods) {
				if (!string.Equals(method.Name?.String, name, StringComparison.Ordinal))
					continue;
				int score = callLine is null ? 0 : ScoreMethodOverloadFromCall(method, callLine, name);
				if (bestMethod is null || score > bestScore) {
					bestMethod = method;
					bestScore = score;
				}
			}
			if (bestMethod is not null) {
				var node = FindNodeByToken(rt.Assembly, (int)bestMethod.MDToken.Raw);
				return new MemberMatch(rt.Assembly, node, bestMethod, name, declaringKey);
			}
		}
		catch {
			// ignore malformed metadata
		}
		return null;
	}

	/// <summary>
	/// Lexical fallback overload scoring (used when Roslyn semantic resolution is unavailable,
	/// e.g. VB heuristics or malformed C#): matches argument count, params/optional parameters and
	/// simple literal/constructor argument types against the overload's parameter types.
	/// </summary>
	private static int ScoreMethodOverloadFromCall(MethodDef method, string callLine, string name)
	{
		var args = ExtractCallArgumentTexts(callLine, name);
		if (args is null)
			return 0;
		var parameters = method.Parameters.Where(p => !p.IsHiddenThisParameter).ToList();
		bool hasParams = parameters.Count > 0 && IsParamsParameter(parameters[^1]);
		int required = 0;
		foreach (var p in parameters) {
			if (IsOptionalParameter(p) || IsParamsParameter(p))
				continue;
			required++;
		}
		if (args.Count < required)
			return -1000;
		if (!hasParams && args.Count > parameters.Count)
			return -1000;
		int score = 100;
		score -= Math.Abs(Math.Max(args.Count, required) - parameters.Count) * 2;
		for (int i = 0; i < args.Count; i++)
		{
			Parameter? p = i < parameters.Count ? parameters[i] : (hasParams ? parameters[^1] : null);
			if (p is null)
				return -1000;
			var paramType = p.Type;
			if (IsParamsParameter(p) && paramType is SZArraySig array && array.Next is not null)
				paramType = array.Next;
			var inferred = InferArgumentTypeName(args[i]);
			if (inferred is null)
				continue;
			if (inferred == "null")
			{
				if (paramType.IsValueType)
					score -= 15;
				continue;
			}
			if (TypeNameMatches(paramType, inferred))
				score += 4;
			else if (IsNumericType(paramType) && IsNumericTypeName(inferred))
				score += 1;
			else
				score -= 6;
		}
		if (hasParams)
			score += 1;
		return score;
	}

	private static bool IsParamsParameter(Parameter parameter)
	{
		try
		{
			if (parameter.ParamDef?.CustomAttributes is { } attrs)
				foreach (var ca in attrs)
					if (string.Equals(ca.TypeFullName, "System.ParamArrayAttribute", StringComparison.Ordinal))
						return true;
		}
		catch { }
		return false;
	}

	private static bool IsOptionalParameter(Parameter parameter) =>
		parameter.ParamDef is { } pd && (pd.IsOptional || pd.HasConstant);

	private static bool IsGenericParamType(TypeSig? type) =>
		type is not null && type.ElementType is ElementType.MVar or ElementType.Var;

	private static List<string>? ExtractCallArgumentTexts(string callLine, string name)
	{
		int search = 0;
		int nameIndex = -1;
		while (search < callLine.Length)
		{
			int idx = callLine.IndexOf(name, search, StringComparison.Ordinal);
			if (idx < 0)
				return null;
			bool boundaryBefore = idx == 0 || !IsChainChar(callLine[idx - 1]);
			int after = idx + name.Length;
			bool boundaryAfter = after >= callLine.Length || !IsChainChar(callLine[after]);
			if (boundaryBefore && boundaryAfter)
			{
				nameIndex = idx;
				break;
			}
			search = idx + 1;
		}
		if (nameIndex < 0)
			return null;
		int open = callLine.IndexOf('(', nameIndex + name.Length);
		if (open < 0)
			return null;
		int depth = 0;
		var args = new List<string>();
		int argStart = open + 1;
		for (int i = open; i < callLine.Length; i++)
		{
			char c = callLine[i];
			if (c == '"' || c == '\'')
			{
				char quote = c;
				i++;
				while (i < callLine.Length)
				{
					if (callLine[i] == '\\') { i += 2; continue; }
					if (callLine[i] == quote) break;
					i++;
				}
				continue;
			}
			if (c == '(' || c == '[' || c == '{')
				depth++;
			else if (c == ')' || c == ']' || c == '}')
			{
				depth--;
				if (depth == 0)
				{
					var last = callLine[argStart..i].Trim();
					if (last.Length > 0 || args.Count > 0)
						args.Add(last);
					return args;
				}
			}
			else if (c == ',' && depth == 1)
			{
				args.Add(callLine[argStart..i].Trim());
				argStart = i + 1;
			}
		}
		return args;
	}

	private static string? InferArgumentTypeName(string arg)
	{
		var text = arg.Trim();
		int colon = text.IndexOf(':');
		if (colon > 0 && text[..colon].Trim().All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
			text = text[(colon + 1)..].Trim();
		if (text.Length == 0)
			return null;
		if (text.StartsWith("$\"") || text.StartsWith("@\"") || text.StartsWith("\""))
			return "String";
		if (text.StartsWith("'")) return "Char";
		if (text is "true" or "false") return "Boolean";
		if (text == "null") return "null";
		if (text.StartsWith("new ", StringComparison.Ordinal))
		{
			var rest = text[4..].TrimStart();
			int end = 0;
			while (end < rest.Length && (char.IsLetterOrDigit(rest[end]) || rest[end] is '_' or '.' or '<' or '>'))
				end++;
			var typeName = rest[..end];
			int lt = typeName.IndexOf('<');
			if (lt > 0) typeName = typeName[..lt];
			int dot = typeName.LastIndexOf('.');
			return dot >= 0 ? typeName[(dot + 1)..] : typeName;
		}
		if (char.IsDigit(text[0]) || text[0] == '-' && text.Length > 1 && char.IsDigit(text[1]))
		{
			if (text.EndsWith("f", StringComparison.OrdinalIgnoreCase)) return "Single";
			if (text.EndsWith("m", StringComparison.OrdinalIgnoreCase)) return "Decimal";
			if (text.EndsWith("d", StringComparison.OrdinalIgnoreCase)) return "Double";
			if (text.EndsWith("L", StringComparison.OrdinalIgnoreCase)) return "Int64";
			if (text.Contains('.') || text.Contains('e') || text.Contains('E')) return "Double";
			return "Int32";
		}
		// Identifier/chain: try the last segment as a type name; unknown types are left unmatched
		// (ScoreMethodOverloadFromCall treats unknown as neutral only when short name matches).
		int lastDot = text.LastIndexOf('.');
		if (lastDot >= 0 && lastDot + 1 < text.Length)
		{
			var tail = text[(lastDot + 1)..];
			int end = 0;
			while (end < tail.Length && (char.IsLetterOrDigit(tail[end]) || tail[end] == '_'))
				end++;
			if (end > 0) return tail[..end];
		}
		return null;
	}

	private static bool TypeNameMatches(TypeSig? paramType, string inferredName)
	{
		if (paramType is null)
			return false;
		var full = paramType.FullName ?? "";
		var simple = full;
		int dot = simple.LastIndexOf('.');
		if (dot >= 0) simple = simple[(dot + 1)..];
		int slash = simple.LastIndexOf('/');
		if (slash >= 0) simple = simple[(slash + 1)..];
		int bangs = simple.IndexOf('!');
		if (bangs > 0) simple = simple[..bangs];
		var target = inferredName;
		return string.Equals(simple, target, StringComparison.Ordinal) ||
			full == target ||
			(target == "Int32" && simple is "Int32" or "Int64" or "Double" or "Single" or "Decimal") ||
			(target == "String" && simple == "String") ||
			(target == "Boolean" && simple == "Boolean");
	}

	private static bool IsNumericTypeName(string name) => name is "Int32" or "Int64" or "Int16" or "Byte" or "SByte" or "UInt32" or "UInt64" or "Single" or "Double" or "Decimal";

	private static bool IsNumericType(TypeSig? type)
	{
		if (type is null)
			return false;
		return type.ElementType is ElementType.I4 or ElementType.U4 or ElementType.I8 or ElementType.U8 or
			ElementType.I2 or ElementType.U2 or ElementType.I1 or ElementType.U1 or ElementType.R4 or ElementType.R8 or ElementType.R;
	}

	private ResolvedType? ResolveMemberType(object? metadata, IReadOnlyList<LoadedAssembly> assemblies)
	{
		try {
			switch (metadata) {
				case TypeDef td: {
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, td.Module));
					if (owner is not null)
						return new ResolvedType(owner, td);
					return null;
				}
				case FieldDef fd:
					return TryResolveTypeName(fd.FieldType?.FullName, assemblies);
				case PropertyDef pd:
					return TryResolveTypeName(pd.PropertySig?.RetType?.FullName, assemblies);
				case MethodDef md:
					return TryResolveTypeName(md.ReturnType?.FullName, assemblies);
				case EventDef ed:
					return TryResolveTypeName(ed.EventType?.FullName, assemblies);
			}
		}
		catch {
			// ignore
		}
		return null;
	}

	private SymbolNavigationTarget? FindUniqueMember(string name, LoadedAssembly documentAssembly, IReadOnlyList<LoadedAssembly> assemblies)
	{
		var same = CollectMembersInAssembly(documentAssembly, name);
		if (same.Count > 0) {
			var picked = PickUniqueMember(same);
			return picked is not null ? ToTarget(picked.Value) : null;
		}
		var others = new List<MemberMatch>();
		foreach (var asm in assemblies) {
			if (ReferenceEquals(asm, documentAssembly) ||
				string.Equals(asm.Path, documentAssembly.Path, StringComparison.OrdinalIgnoreCase))
				continue;
			others.AddRange(CollectMembersInAssembly(asm, name));
		}
		if (others.Count == 0)
			return null;
		var pickedOther = PickUniqueMember(others);
		return pickedOther is not null ? ToTarget(pickedOther.Value) : null;
	}

	private static List<MemberMatch> CollectMembersInAssembly(LoadedAssembly assembly, string name)
	{
		var matches = new List<MemberMatch>();
		try {
			foreach (var type in SafeTypes(assembly)) {
				string declaringKey = (assembly.Path ?? "") + "|" + NormalizeTypeFullName(type);
				foreach (var nested in type.NestedTypes) {
					if (string.Equals(StripArity(nested.Name?.String), name, StringComparison.Ordinal)) {
						matches.Add(new MemberMatch(assembly, FindTypeNode(assembly, nested), nested, name, declaringKey));
					}
				}
				foreach (var field in type.Fields) {
					if (string.Equals(field.Name?.String, name, StringComparison.Ordinal)) {
						matches.Add(new MemberMatch(assembly, FindNodeByToken(assembly, (int)field.MDToken.Raw), field, name, declaringKey));
					}
				}
				foreach (var property in type.Properties) {
					if (string.Equals(property.Name?.String, name, StringComparison.Ordinal)) {
						matches.Add(new MemberMatch(assembly, FindNodeByToken(assembly, (int)property.MDToken.Raw), property, name, declaringKey));
					}
				}
				foreach (var evt in type.Events) {
					if (string.Equals(evt.Name?.String, name, StringComparison.Ordinal)) {
						matches.Add(new MemberMatch(assembly, FindNodeByToken(assembly, (int)evt.MDToken.Raw), evt, name, declaringKey));
					}
				}
				foreach (var method in type.Methods) {
					if (string.Equals(method.Name?.String, name, StringComparison.Ordinal)) {
						matches.Add(new MemberMatch(assembly, FindNodeByToken(assembly, (int)method.MDToken.Raw), method, name, declaringKey));
					}
				}
			}
		}
		catch {
			// ignore malformed metadata
		}
		return matches;
	}

	private static MemberMatch? PickUniqueMember(List<MemberMatch> matches)
	{
		if (matches.Count == 0)
			return null;
		var declaringKeys = matches.Select(m => m.DeclaringKey).Distinct(StringComparer.Ordinal).ToList();
		if (declaringKeys.Count == 1) {
			var firstPublic = matches.FirstOrDefault(m => IsPublicMember(m.Metadata));
			return firstPublic.Metadata is not null ? firstPublic : matches[0];
		}
		var publicMatches = matches.Where(m => IsPublicMember(m.Metadata)).ToList();
		if (publicMatches.Count > 0) {
			var publicKeys = publicMatches.Select(m => m.DeclaringKey).Distinct(StringComparer.Ordinal).ToList();
			if (publicKeys.Count == 1)
				return publicMatches[0];
		}
		return null;
	}

	private static bool IsPublicMember(object? metadata) => metadata switch
	{
		FieldDef f => f.IsPublic,
		MethodDef m => m.IsPublic,
		PropertyDef p => (p.GetMethod?.IsPublic ?? false) || (p.SetMethod?.IsPublic ?? false),
		EventDef e => (e.AddMethod?.IsPublic ?? false) || (e.RemoveMethod?.IsPublic ?? false),
		TypeDef t => t.IsNestedPublic || t.IsPublic,
		_ => false,
	};

	private static SymbolNavigationTarget ToTarget(MemberMatch match)
	{
		string? display = match.Node?.DisplayName ?? match.Name;
		int token = match.Node?.Token ?? 0;
		if (token == 0 && match.Metadata is dnlib.DotNet.IMDTokenProvider provider)
			token = unchecked((int)provider.MDToken.Raw);
		return new SymbolNavigationTarget(match.Assembly, match.Node, false, 0, 0, display, TargetToken: token);
	}

	private static readonly object NodeLookupLock = new();

	private static AssemblyTreeNode? FindNodeByToken(LoadedAssembly assembly, int token)
	{
		try {
			lock (NodeLookupLock)
				return assembly.FindNodeByTokenIncludingHidden(token);
		}
		catch {
			// ignore
		}
		return null;
	}

	private static AssemblyTreeNode? FindTypeNode(LoadedAssembly assembly, TypeDef type)
	{
		try {
			return FindNodeByToken(assembly, unchecked((int)type.MDToken.Raw));
		}
		catch {
			// ignore
		}
		return null;
	}

	// ---------------------------------------------------------------------
	// Type name resolution
	// ---------------------------------------------------------------------

	private static ResolvedType? TryResolveTypeName(string? rawName, IReadOnlyList<LoadedAssembly> assemblies)
	{
		string cleaned = CleanTypeQuery(rawName);
		if (cleaned.Length == 0)
			return null;
		if (IsKeywordName(cleaned))
			return null;
		bool qualified = cleaned.Contains('.');

		// 1. Exact full name (indexed lookup).
		foreach (var asm in assemblies) {
			if (asm.FindTypeDefByNormalizedName(cleaned) is { } exact)
				return new ResolvedType(asm, exact);
		}

		// 1b. Full-name suffix for qualified references such as Outer.Inner or Namespace.Type.
		if (qualified) {
			foreach (var asm in assemblies) {
				var matches = new List<TypeDef>();
				foreach (var type in SafeTypes(asm)) {
					if (NormalizeTypeFullName(type).EndsWith("." + cleaned, StringComparison.Ordinal))
						matches.Add(type);
				}
				if (matches.Count == 1)
					return new ResolvedType(asm, matches[0]);
				if (matches.Count > 1) {
					var publicMatches = matches.Where(IsPublicType).ToList();
					if (publicMatches.Count == 1)
						return new ResolvedType(asm, publicMatches[0]);
					return null;
				}
			}
			return null;
		}

		// 2. Exact short name (case-sensitive, indexed).
		foreach (var asm in assemblies) {
			var matches = asm.FindTypeDefsBySimpleNameWithoutArity(cleaned);
			if (matches.Count == 1)
				return new ResolvedType(asm, matches[0]);
			if (matches.Count > 1) {
				var publicMatches = matches.Where(IsPublicType).ToList();
				if (publicMatches.Count == 1)
					return new ResolvedType(asm, publicMatches[0]);
				return null;
			}
		}

		// 3. Short name (case-insensitive); only the matching types are examined.
		foreach (var asm in assemblies) {
			var matches = new List<TypeDef>();
			foreach (var type in SafeTypes(asm)) {
				if (string.Equals(StripArity(type.Name?.String), cleaned, StringComparison.OrdinalIgnoreCase))
					matches.Add(type);
			}
			if (matches.Count == 1)
				return new ResolvedType(asm, matches[0]);
			if (matches.Count > 1) {
				var publicMatches = matches.Where(IsPublicType).ToList();
				if (publicMatches.Count == 1)
					return new ResolvedType(asm, publicMatches[0]);
				return null;
			}
		}

		return null;
	}

	private static string CleanTypeQuery(string? rawName)
	{
		if (string.IsNullOrWhiteSpace(rawName))
			return string.Empty;
		string s = rawName.Trim();
		if (s.StartsWith("global::", StringComparison.Ordinal))
			s = s.Substring("global::".Length);
		// Strip generic argument lists (balanced) and array/nullable suffixes.
		while (true) {
			int lt = s.IndexOf('<');
			if (lt < 0)
				break;
			int depth = 0;
			int end = -1;
			for (int i = lt; i < s.Length; i++) {
				if (s[i] == '<')
					depth++;
				else if (s[i] == '>') {
					depth--;
					if (depth == 0) {
						end = i;
						break;
					}
				}
			}
			if (end < 0)
				return string.Empty;
			s = s.Substring(0, lt) + s.Substring(end + 1);
		}
		s = s.Trim();
		s = s.TrimEnd('?');
		while (s.EndsWith("[]", StringComparison.Ordinal))
			s = s.Substring(0, s.Length - 2);
		s = s.Replace('+', '.').Replace('/', '.');
		// Strip metadata generic arity markers (`1) if present.
		var parts = s.Split('.');
		for (int i = 0; i < parts.Length; i++) {
			int tick = parts[i].IndexOf('`');
			if (tick >= 0)
				parts[i] = parts[i].Substring(0, tick);
		}
		return string.Join(".", parts);
	}

	private static string NormalizeTypeNameString(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return string.Empty;
		string s = name.Replace('+', '.').Replace('/', '.').Trim();
		var parts = s.Split('.');
		for (int i = 0; i < parts.Length; i++) {
			int tick = parts[i].IndexOf('`');
			if (tick >= 0)
				parts[i] = parts[i].Substring(0, tick);
		}
		return string.Join(".", parts);
	}

	private static string NormalizeTypeFullName(TypeDef type)
	{
		string full;
		try {
			full = type.FullName ?? type.Name?.String ?? string.Empty;
		}
		catch {
			full = type.Name?.String ?? string.Empty;
		}
		return NormalizeTypeNameString(full);
	}

	private static string StripArity(string? name)
	{
		if (string.IsNullOrEmpty(name))
			return string.Empty;
		int tick = name.IndexOf('`');
		if (tick >= 0)
			name = name.Substring(0, tick);
		int lt = name.IndexOf('<');
		if (lt >= 0)
			name = name.Substring(0, lt);
		return name.Trim();
	}

	private static bool MatchesTypeSimpleName(TypeDef type, string name)
	{
		if (string.Equals(StripArity(type.Name?.String), name, StringComparison.Ordinal))
			return true;
		if (string.Equals(NormalizeTypeFullName(type), NormalizeTypeNameString(name), StringComparison.Ordinal))
			return true;
		return false;
	}

	private static bool TypeMatchesSimpleOrFullName(TypeDef type, string name) => MatchesTypeSimpleName(type, name);

	private static bool IsPublicType(TypeDef type)
	{
		try {
			return type.IsPublic || type.IsNestedPublic;
		}
		catch {
			return false;
		}
	}

	private static IEnumerable<TypeDef> SafeTypes(LoadedAssembly assembly)
	{
		try {
			return assembly.AllTypeDefs;
		}
		catch {
			return Array.Empty<TypeDef>();
		}
	}

	private static List<LoadedAssembly> BuildAssemblyList(LoadedAssembly current, IEnumerable<LoadedAssembly>? others)
	{
		var list = new List<LoadedAssembly> { current };
		if (others is not null) {
			foreach (var asm in others) {
				if (asm is null)
					continue;
				if (list.Any(existing => ReferenceEquals(existing, asm) ||
					(!string.IsNullOrEmpty(existing.Path) &&
					 string.Equals(existing.Path, asm.Path, StringComparison.OrdinalIgnoreCase))))
					continue;
				list.Add(asm);
			}
		}
		return list;
	}

	// ---------------------------------------------------------------------
	// Text helpers
	// ---------------------------------------------------------------------

	private static string[] SplitLines(string text) =>
		text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

	private static List<Token> Tokenize(string text)
	{
		var tokens = new List<Token>();
		int i = 0;
		while (i < text.Length) {
			char c = text[i];
			if (char.IsWhiteSpace(c)) {
				i++;
				continue;
			}
			if (char.IsLetter(c) || c == '_' || (c == '@' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '_'))) {
				int start = i;
				if (c == '@')
					i++;
				while (i < text.Length && IsChainChar(text[i]))
					i++;
				string ident = text.Substring(start, i - start).TrimStart('@');
				tokens.Add(new Token(ident, start, i, true));
				continue;
			}
			if (char.IsDigit(c)) {
				int start = i;
				while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
					i++;
				tokens.Add(new Token(text.Substring(start, i - start), start, i, false));
				continue;
			}
			if (i + 1 < text.Length) {
				string two = text.Substring(i, 2);
				if (two is "=>" or "?." or "::" or "==" or "!=" or "<=" or ">=" or "&&" or "||" or "??"
					or "++" or "--" or "+=" or "-=" or "*=" or "/=" or "->") {
					tokens.Add(new Token(two, i, i + 2, false));
					i += 2;
					continue;
				}
			}
			tokens.Add(new Token(c.ToString(), i, i + 1, false));
			i++;
		}
		return tokens;
	}

	private static int FindMatchingOpen(List<Token> tokens, int closeIndex, string open, string close)
	{
		if (closeIndex < 0 || closeIndex >= tokens.Count || tokens[closeIndex].Text != close)
			return -1;
		int depth = 0;
		for (int i = closeIndex; i >= 0; i--) {
			if (tokens[i].Text == close)
				depth++;
			else if (tokens[i].Text == open) {
				depth--;
				if (depth == 0)
					return i;
			}
		}
		return -1;
	}
}
