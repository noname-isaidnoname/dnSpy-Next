namespace DnSpy.Core.Text;

/// <summary>Opaque lexer state carried from one line to the next for incremental highlighting.</summary>
public struct SyntaxHighlightState
{
	internal SyntaxHighlighter.HighlighterState State;

	public override bool Equals(object? obj) =>
		obj is SyntaxHighlightState other &&
		State.Mode == other.State.Mode &&
		State.RawQuoteCount == other.State.RawQuoteCount;

	public override int GetHashCode() => HashCode.Combine((int)State.Mode, State.RawQuoteCount);

	public static bool operator ==(SyntaxHighlightState left, SyntaxHighlightState right) => left.Equals(right);

	public static bool operator !=(SyntaxHighlightState left, SyntaxHighlightState right) => !left.Equals(right);
}

public static class SyntaxHighlighter
{
	internal enum CSharpMode
	{
		Normal,
		BlockComment,
		VerbatimString,
		RawString,
	}

	internal struct HighlighterState
	{
		public CSharpMode Mode;
		public int RawQuoteCount;
	}

	private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal) {
		// Reserved keywords.
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class",
		"const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
		"explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
		"implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
		"object", "operator", "out", "override", "params", "private", "protected", "public", "readonly",
		"ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct",
		"switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
		"ushort", "using", "virtual", "void", "volatile", "while",
		// Contextual keywords that are commonly highlighted.
		"add", "alias", "and", "ascending", "async", "await", "by", "descending", "dynamic", "equals",
		"file", "from", "get", "global", "group", "init", "into", "join", "let", "managed", "nameof",
		"nint", "not", "notnull", "nuint", "on", "or", "orderby", "partial", "record", "remove",
		"required", "scoped", "select", "set", "unmanaged", "value", "var", "when", "where", "with",
		"yield",
	};

	private static readonly HashSet<string> CSharpTypeContextKeywords = new(StringComparer.Ordinal) {
		"as", "base", "catch", "class", "delegate", "enum", "event", "foreach", "in", "interface", "is",
		"namespace", "new", "out", "params", "record", "ref", "returns", "sizeof", "struct", "typeof",
		"using", "where",
	};

	private static readonly HashSet<string> VisualBasicKeywords = new(StringComparer.OrdinalIgnoreCase) {
		// Reserved keywords.
		"AddHandler", "AddressOf", "Alias", "And", "AndAlso", "As", "Boolean", "ByRef", "Byte",
		"ByVal", "Call", "Case", "Catch", "CBool", "CByte", "CChar", "CDate", "CDbl", "CDec",
		"CInt", "Class", "CLng", "CObj", "Const", "Continue", "CSByte", "CShort", "CSng", "CStr",
		"CType", "CUInt", "CULng", "CUShort", "Custom", "Date", "Decimal", "Declare", "Default",
		"Delegate", "Dim", "DirectCast", "Do", "Double", "Each", "Else", "ElseIf", "End", "EndIf",
		"Enum", "Erase", "Error", "Event", "Exit", "False", "Finally", "For", "Friend", "Function",
		"Get", "GetType", "GetXMLNamespace", "Global", "GoSub", "GoTo", "Handles", "If",
		"Implements", "Imports", "In", "Inherits", "Integer", "Interface", "Is", "IsNot", "Let",
		"Lib", "Like", "Long", "Loop", "Me", "Mod", "Module", "MustInherit", "MustOverride",
		"MyBase", "MyClass", "NameOf", "Namespace", "Narrowing", "New", "Next", "Not", "Nothing",
		"NotInheritable", "NotOverridable", "Object", "Of", "On", "Operator", "Option", "Optional",
		"Or", "OrderOf", "OrElse", "Out", "Overloads", "Overridable", "Overrides", "ParamArray",
		"Partial", "Private", "Protected", "Public", "RaiseEvent", "ReadOnly", "ReDim", "REM",
		"RemoveHandler", "Resume", "Return", "SByte", "Select", "Set", "Shadows", "Shared", "Short",
		"Single", "Static", "Step", "Stop", "String", "Structure", "Sub", "SyncLock", "Then",
		"Throw", "To", "True", "Try", "TryCast", "TypeOf", "UInteger", "ULong", "UShort", "Using",
		"Variant", "Wend", "When", "While", "Widening", "With", "WithEvents", "WriteOnly", "Xor",
		// Contextual keywords.
		"Aggregate", "Ansi", "Assembly", "Async", "Auto", "Await", "Distinct", "Equals", "From",
		"Group", "Into", "Iterator", "Join", "Key", "Mid", "Order", "Preserve", "Skip", "Strict",
		"Take", "Unicode", "Until", "Where", "Yield",
	};

	private static readonly HashSet<string> VisualBasicTypeContextKeywords = new(StringComparer.OrdinalIgnoreCase) {
		"As", "Inherits", "Implements", "New", "Of", "TypeOf", "DirectCast", "TryCast", "CType",
		"GetType", "Delegate", "Event", "Handles", "Imports", "Namespace", "Using", "Is", "IsNot",
		"Like", "Cast",
	};

	private static readonly HashSet<string> ILPrefixOpcodes = new(StringComparer.Ordinal) {
		"constrained.", "no.", "readonly.", "tail.", "unaligned.", "unmanaged.", "volatile.",
	};

	private static readonly HashSet<string> ILOpcodes = new(StringComparer.Ordinal) {
		// Prefixes.
		"constrained.", "no.", "readonly.", "tail.", "unaligned.", "unmanaged.", "volatile.",
		// Loads and stores.
		"ldarg.0", "ldarg.1", "ldarg.2", "ldarg.3", "ldarg.s", "ldarg", "ldarga.s", "ldarga",
		"starg.s", "starg", "ldloc.0", "ldloc.1", "ldloc.2", "ldloc.3", "ldloc.s", "ldloc",
		"ldloca.s", "ldloca", "stloc.0", "stloc.1", "stloc.2", "stloc.3", "stloc.s", "stloc",
		"ldnull", "ldc.i4.m1", "ldc.i4.0", "ldc.i4.1", "ldc.i4.2", "ldc.i4.3", "ldc.i4.4",
		"ldc.i4.5", "ldc.i4.6", "ldc.i4.7", "ldc.i4.8", "ldc.i4.s", "ldc.i4", "ldc.i8", "ldc.r4",
		"ldc.r8", "ldc.i", "dup", "pop",
		// Control flow.
		"nop", "break", "jmp", "call", "calli", "callvirt", "ret", "throw", "rethrow", "leave.s",
		"leave", "endfinally", "endfilter", "endfault", "switch",
		"br.s", "brfalse.s", "brtrue.s", "beq.s", "bge.s", "bgt.s", "ble.s", "blt.s", "bne.un.s",
		"bge.un.s", "bgt.un.s", "ble.un.s", "blt.un.s", "brnull.s", "brzero.s", "brinst.s",
		"br", "brfalse", "brtrue", "beq", "bge", "bgt", "ble", "blt", "bne.un", "bge.un", "bgt.un",
		"ble.un", "blt.un", "brnull", "brzero", "brinst",
		// Indirect loads and stores.
		"ldind.i1", "ldind.u1", "ldind.i2", "ldind.u2", "ldind.i4", "ldind.u4", "ldind.i8",
		"ldind.i", "ldind.r4", "ldind.r8", "ldind.ref", "stind.ref", "stind.i1", "stind.i2",
		"stind.i4", "stind.i8", "stind.r4", "stind.r8",
		// Arithmetic and bitwise.
		"add", "sub", "mul", "div", "div.un", "rem", "rem.un", "and", "or", "xor", "shl", "shr",
		"shr.un", "neg", "not",
		// Conversions.
		"conv.i1", "conv.i2", "conv.i4", "conv.i8", "conv.i", "conv.u1", "conv.u2", "conv.u4",
		"conv.u8", "conv.u", "conv.r4", "conv.r8", "conv.r.un",
		"conv.ovf.i1", "conv.ovf.u1", "conv.ovf.i2", "conv.ovf.u2", "conv.ovf.i4", "conv.ovf.u4",
		"conv.ovf.i8", "conv.ovf.u8", "conv.ovf.i", "conv.ovf.u",
		"conv.ovf.i1.un", "conv.ovf.u1.un", "conv.ovf.i2.un", "conv.ovf.u2.un", "conv.ovf.i4.un",
		"conv.ovf.u4.un", "conv.ovf.i8.un", "conv.ovf.u8.un", "conv.ovf.i.un", "conv.ovf.u.un",
		// Objects, arrays, fields and boxing.
		"cpobj", "ldobj", "stobj", "ldstr", "newobj", "castclass", "isinst", "unbox", "unbox.any",
		"ldfld", "ldflda", "stfld", "ldsfld", "ldsflda", "stsfld", "ldelema", "ldelem.i1",
		"ldelem.u1", "ldelem.i2", "ldelem.u2", "ldelem.i4", "ldelem.u4", "ldelem.i8", "ldelem.i",
		"ldelem.r4", "ldelem.r8", "ldelem.ref", "ldelem", "stelem.i", "stelem.i1", "stelem.i2",
		"stelem.i4", "stelem.i8", "stelem.r4", "stelem.r8", "stelem.ref", "stelem", "ldlen",
		"newarr", "ldftn", "ldvirtftn", "initobj", "sizeof", "box", "refanyval", "mkrefany",
		"ldtoken", "arglist", "localloc", "cpblk", "initblk", "ckfinite", "refanytype",
	};

	private static readonly HashSet<string> ILKeywords = new(StringComparer.Ordinal) {
		"abstract", "ansi", "assembly", "assemblyref", "at", "auto", "beforefieldinit", "catch",
		"cdecl", "cil", "class", "clsid", "corflags", "custom", "data", "default", "enum", "event",
		"explicit", "export", "extends", "extern", "famandassem", "family", "famorassem", "fastcall",
		"field", "file", "filter", "final", "finally", "fault", "handler", "hash", "hidebysig",
		"implements", "import", "init", "initonly", "instance", "interface", "interfaceimpl",
		"lasterr", "literal", "locals", "managed", "manifestres", "marshall", "maxstack", "method",
		"methodimpl", "modopt", "modreq", "module", "moduleref", "mresource", "native", "nested",
		"newslot", "or", "override", "pack", "param", "permission", "pinvokeimpl", "preserveall",
		"private", "privatescope", "property", "public", "publickey", "rtspecialname", "sealed",
		"security", "sequential", "serializable", "size", "specialname", "static", "stdcall", "strict",
		"struct", "subsystem", "thiscall", "to", "try", "typeref", "unicode", "unmanaged", "value",
		"valuetype", "vararg", "ver", "virtual", "void", "winapi", "with", "zeroinit",
	};

	private static readonly HashSet<string> ILPrimitiveTypes = new(StringComparer.Ordinal) {
		"bool", "char", "float32", "float64", "int8", "int16", "int32", "int64", "native",
		"object", "sbyte", "string", "typedref", "uint8", "uint16", "uint32", "uint64", "uintptr",
	};

	internal static HighlighterState CreateHighlighterState(CodeLanguage language) => new();

	/// <summary>Creates the initial lexer state for incremental line-by-line highlighting.</summary>
	public static SyntaxHighlightState CreateState(CodeLanguage language) => new() { State = CreateHighlighterState(language) };

	/// <summary>Highlights one line and advances <paramref name="state"/> for the next line.</summary>
	public static IReadOnlyList<HighlightedSpan> HighlightLine(string line, CodeLanguage language, ref SyntaxHighlightState state)
	{
		return HighlightLineCore(line, language, ref state.State);
	}

	internal static IReadOnlyList<HighlightedSpan> HighlightLineCore(string line, CodeLanguage language, ref HighlighterState state)
	{
		line ??= string.Empty;
		if (line.Length == 0)
			return Array.Empty<HighlightedSpan>();

		var spans = new List<HighlightedSpan>();
		switch (language) {
			case CodeLanguage.CSharp:
				HighlightCSharpLine(line, spans, ref state);
				break;
			case CodeLanguage.VisualBasic:
				HighlightVisualBasicLine(line, spans, ref state);
				break;
			case CodeLanguage.IL:
				HighlightILLine(line, spans);
				break;
			case CodeLanguage.Xml:
				HighlightXmlLine(line, spans);
				break;
			case CodeLanguage.Text:
			default:
				Add(spans, CodeTokenKind.Plain, 0, line.Length);
				break;
		}

		if (spans.Count == 0)
			Add(spans, CodeTokenKind.Plain, 0, line.Length);

		return spans;
	}

	/// <summary>Highlights a single line without any context from previous lines.</summary>
	public static IReadOnlyList<HighlightedSpan> HighlightLine(string line, CodeLanguage language)
	{
		var state = CreateHighlighterState(language);
		return HighlightLineCore(line, language, ref state);
	}

	/// <summary>Highlights all lines and returns the spans with document-wide offsets.</summary>
	public static IReadOnlyList<HighlightedSpan> Highlight(string text, CodeLanguage language)
	{
		var document = HighlightedDocument.Create(text, language);
		var result = new List<HighlightedSpan>();
		foreach (var line in document.HighlightedLines) {
			foreach (var span in line.Spans)
				result.Add(new HighlightedSpan(span.Kind, line.Start + span.Start, span.Length));
		}
		return result;
	}

	private static void Add(List<HighlightedSpan> spans, CodeTokenKind kind, int start, int length)
	{
		if (length > 0)
			spans.Add(new HighlightedSpan(kind, start, length));
	}

	private static bool IsIdentStart(char c) =>
		(c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';

	private static bool IsIdentPart(char c) =>
		IsIdentStart(c) || (c >= '0' && c <= '9');

	private static readonly HashSet<string> CSharpModifierKeywords = new(StringComparer.Ordinal)
	{
		"public", "private", "protected", "internal", "static", "extern", "unsafe",
		"sealed", "abstract", "virtual", "override", "new", "partial", "readonly", "volatile",
	};

	/// <summary>True for `public Type(...)` style constructor declarations (modifiers only before the name).</summary>
	private static bool IsConstructorDeclarationName(string line, int nameStart, string name)
	{
		if (name.Length == 0 || !char.IsUpper(name[0]))
			return false;
		int pos = nameStart;
		int modifiers = 0;
		while (true)
		{
			while (pos > 0 && char.IsWhiteSpace(line[pos - 1]))
				pos--;
			if (pos <= 0)
				break;
			char prev = line[pos - 1];
			if (prev is '{' or '}' or ';')
				break;
			int wordEnd = pos;
			int wordStart = wordEnd;
			while (wordStart > 0 && IsIdentPart(line[wordStart - 1]))
				wordStart--;
			if (wordStart == wordEnd)
				return false;
			string word = line.Substring(wordStart, wordEnd - wordStart);
			if (!CSharpModifierKeywords.Contains(word))
				return false;
			modifiers++;
			pos = wordStart;
		}
		return modifiers > 0;
	}

	/// <summary>True for property declarations: `Type Name => ...`, `Type Name { get; ... }`.</summary>
	private static bool IsPropertyDeclarationName(string line, int nameEnd)
	{
		int k = nameEnd;
		while (k < line.Length && char.IsWhiteSpace(line[k]))
			k++;
		if (k + 1 < line.Length && line[k] == '=' && line[k + 1] == '>')
			return true;
		if (k >= line.Length || line[k] != '{')
			return false;
		// Previous significant token must look like a type (identifier, `>`, `]`, `?`).
		int pos = nameEnd;
		while (pos > 0 && char.IsWhiteSpace(line[pos - 1]))
			pos--;
		if (pos <= 0)
			return false;
		char prev = line[pos - 1];
		return prev is '>' or ']' or '?' || IsIdentPart(prev);
	}

	private static bool IsHexDigit(char c) =>
		(c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

	// ---------------------------------------------------------------------
	// C# lexer
	// ---------------------------------------------------------------------

	private static void HighlightCSharpLine(string line, List<HighlightedSpan> spans, ref HighlighterState state)
	{
		int n = line.Length;
		int i = 0;
		bool seenNonWhitespace = false;
		bool typeContext = false;
		CodeTokenKind? pendingDeclaredTypeKind = null;

		while (i < n) {
			if (state.Mode == CSharpMode.BlockComment) {
				int close = line.IndexOf("*/", i, StringComparison.Ordinal);
				if (close < 0) {
					Add(spans, CodeTokenKind.Comment, i, n - i);
					break;
				}
				Add(spans, CodeTokenKind.Comment, i, close + 2 - i);
				i = close + 2;
				state.Mode = CSharpMode.Normal;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (state.Mode == CSharpMode.VerbatimString) {
				int end = FindVerbatimStringEnd(line, i, out bool closed);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				if (closed)
					state.Mode = CSharpMode.Normal;
				if (!closed)
					break;
				continue;
			}

			if (state.Mode == CSharpMode.RawString) {
				int end = FindRawStringEnd(line, i, state.RawQuoteCount, out bool closed);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				if (closed)
					state.Mode = CSharpMode.Normal;
				if (!closed)
					break;
				continue;
			}

			char c = line[i];

			if (char.IsWhiteSpace(c)) {
				int j = i + 1;
				while (j < n && char.IsWhiteSpace(line[j]))
					j++;
				Add(spans, CodeTokenKind.Whitespace, i, j - i);
				i = j;
				continue;
			}

			if (c == '/' && i + 1 < n && line[i + 1] == '/') {
				Add(spans, CodeTokenKind.Comment, i, n - i);
				break;
			}

			if (c == '/' && i + 1 < n && line[i + 1] == '*') {
				int close = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
				if (close < 0) {
					Add(spans, CodeTokenKind.Comment, i, n - i);
					state.Mode = CSharpMode.BlockComment;
					break;
				}
				Add(spans, CodeTokenKind.Comment, i, close + 2 - i);
				i = close + 2;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (!seenNonWhitespace && c == '#') {
				Add(spans, CodeTokenKind.Preprocessor, i, n - i);
				break;
			}

			if (TryRawStringStart(line, i, out int rawPrefixLength, out int rawQuoteCount)) {
				int contentStart = i + rawPrefixLength;
				int end = FindRawStringEnd(line, contentStart, rawQuoteCount, out bool closed);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				if (!closed) {
					state.Mode = CSharpMode.RawString;
					state.RawQuoteCount = rawQuoteCount;
					break;
				}
				continue;
			}

			if (TryVerbatimStringStart(line, i, out int verbatimPrefixLength)) {
				int contentStart = i + verbatimPrefixLength;
				int end = FindVerbatimStringEnd(line, contentStart, out bool closed);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				if (!closed) {
					state.Mode = CSharpMode.VerbatimString;
					break;
				}
				continue;
			}

			if (c == '"' || (c == '$' && i + 1 < n && line[i + 1] == '"')) {
				int quoteIndex = c == '$' ? i + 1 : i;
				int end = FindRegularStringEnd(line, quoteIndex + 1);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (c == '\'') {
				int end = FindCharLiteralEnd(line, i);
				Add(spans, CodeTokenKind.Character, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (IsIdentStart(c) || (c == '@' && i + 1 < n && IsIdentStart(line[i + 1]))) {
				bool verbatim = c == '@';
				int start = i;
				int nameStart = verbatim ? i + 1 : i;
				int j = nameStart + 1;
				while (j < n && IsIdentPart(line[j]))
					j++;
				string name = line.Substring(nameStart, j - nameStart);
				bool isKeyword = !verbatim && CSharpKeywords.Contains(name);

				CodeTokenKind kind;
				if (isKeyword) {
					kind = CodeTokenKind.Keyword;
				}
				else if (pendingDeclaredTypeKind is { } declaredKind) {
					kind = declaredKind;
					pendingDeclaredTypeKind = null;
				}
				else {
					int k = j;
					while (k < n && (line[k] == ' ' || line[k] == '\t'))
						k++;
					bool followedByParen = k < n && line[k] == '(';
					if (typeContext)
						kind = CodeTokenKind.TypeName;
					else if (followedByParen)
						kind = IsConstructorDeclarationName(line, start, name)
							? CodeTokenKind.TypeName
							: CodeTokenKind.MethodName;
					else if (IsPropertyDeclarationName(line, j))
						kind = CodeTokenKind.PropertyName;
					else if (name.Length > 0 && char.IsUpper(name[0]))
						kind = CodeTokenKind.TypeName;
					else
						kind = CodeTokenKind.Plain;
				}

				Add(spans, kind, start, j - start);
				i = j;
				seenNonWhitespace = true;
				typeContext = isKeyword && CSharpTypeContextKeywords.Contains(name);
				if (isKeyword) {
					pendingDeclaredTypeKind = name switch
					{
						"interface" => CodeTokenKind.InterfaceName,
						"struct" => CodeTokenKind.TypeName,
						"enum" => CodeTokenKind.TypeName,
						"delegate" => CodeTokenKind.TypeName,
						_ => null,
					};
				}
				continue;
			}

			if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1]))) {
				int end = ScanCSharpNumber(line, i);
				if (end <= i)
					end = i + 1;
				Add(spans, CodeTokenKind.Number, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (TryMatchOperator(line, i, out int opLength)) {
				Add(spans, CodeTokenKind.Operator, i, opLength);
				i += opLength;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (IsCSharpPunctuation(c)) {
				Add(spans, CodeTokenKind.Punctuation, i, 1);
				i++;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			Add(spans, CodeTokenKind.Plain, i, 1);
			i++;
			seenNonWhitespace = true;
			typeContext = false;
		}
	}

	private static bool IsCSharpPunctuation(char c) =>
		c is '(' or ')' or '{' or '}' or '[' or ']' or ';' or ',' or '.' or ':';

	private static bool TryMatchOperator(string line, int index, out int length)
	{
		ReadOnlySpan<string> operators = [
			">>>=", "<<=", ">>=", "??=", ">>>",
			"=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "::", "++", "--",
			"+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>", "->", "..", "!!",
		];
		foreach (string op in operators) {
			if (index + op.Length <= line.Length && string.CompareOrdinal(line, index, op, 0, op.Length) == 0) {
				length = op.Length;
				return true;
			}
		}

		char c = line[index];
		if (c is '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^' or '~' or '!' or '=' or '<' or '>' or '?') {
			length = 1;
			return true;
		}

		length = 0;
		return false;
	}

	private static int ScanCSharpNumber(string line, int start)
	{
		int i = start;
		int n = line.Length;

		if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'x' || line[i + 1] == 'X')) {
			i += 2;
			while (i < n && (IsHexDigit(line[i]) || line[i] == '_'))
				i++;
			while (i < n && line[i] is 'u' or 'U' or 'l' or 'L')
				i++;
			return i;
		}

		if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'b' || line[i + 1] == 'B')) {
			i += 2;
			while (i < n && (line[i] == '0' || line[i] == '1' || line[i] == '_'))
				i++;
			while (i < n && line[i] is 'u' or 'U' or 'l' or 'L')
				i++;
			return i;
		}

		while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
			i++;

		if (i < n && line[i] == '.' && i + 1 < n && char.IsDigit(line[i + 1])) {
			i++;
			while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
				i++;
		}

		if (i < n && (line[i] == 'e' || line[i] == 'E')) {
			int save = i;
			i++;
			if (i < n && (line[i] == '+' || line[i] == '-'))
				i++;
			if (i < n && char.IsDigit(line[i])) {
				while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
					i++;
			}
			else {
				i = save;
			}
		}

		while (i < n && line[i] is 'f' or 'F' or 'd' or 'D' or 'm' or 'M' or 'u' or 'U' or 'l' or 'L')
			i++;

		return i;
	}

	private static bool TryRawStringStart(string line, int index, out int prefixLength, out int quoteCount)
	{
		prefixLength = 0;
		quoteCount = 0;
		int n = line.Length;
		int p = index;
		while (p < n && line[p] == '$')
			p++;
		int q = p;
		while (q < n && line[q] == '"')
			q++;
		int count = q - p;
		if (count < 3)
			return false;

		int openingQuotes = count;
		// An empty raw string is written as 2N consecutive quotes (e.g. six quotes for a 3-quote delimiter).
		if (count >= 6 && count % 2 == 0)
			openingQuotes = count / 2;

		prefixLength = (p - index) + openingQuotes;
		quoteCount = openingQuotes;
		return true;
	}

	private static int FindRawStringEnd(string line, int start, int quoteCount, out bool closed)
	{
		int n = line.Length;
		int i = start;
		while (i < n) {
			if (line[i] != '"') {
				i++;
				continue;
			}
			int j = i;
			while (j < n && line[j] == '"')
				j++;
			int run = j - i;
			if (run >= quoteCount) {
				closed = true;
				return i + quoteCount;
			}
			i = j;
		}
		closed = false;
		return n;
	}

	private static bool TryVerbatimStringStart(string line, int index, out int prefixLength)
	{
		prefixLength = 0;
		int n = line.Length;
		if (index + 1 < n && line[index] == '@' && line[index + 1] == '"') {
			prefixLength = 2;
			return true;
		}
		if (index + 2 < n && line[index] == '@' && line[index + 1] == '$' && line[index + 2] == '"') {
			prefixLength = 3;
			return true;
		}
		if (index + 2 < n && line[index] == '$' && line[index + 1] == '@' && line[index + 2] == '"') {
			prefixLength = 3;
			return true;
		}
		return false;
	}

	private static int FindVerbatimStringEnd(string line, int start, out bool closed)
	{
		int n = line.Length;
		int i = start;
		while (i < n) {
			if (line[i] != '"') {
				i++;
				continue;
			}
			if (i + 1 < n && line[i + 1] == '"') {
				i += 2;
				continue;
			}
			closed = true;
			return i + 1;
		}
		closed = false;
		return n;
	}

	private static int FindRegularStringEnd(string line, int start)
	{
		int n = line.Length;
		int i = start;
		while (i < n) {
			char c = line[i];
			if (c == '\\') {
				i += 2;
				continue;
			}
			if (c == '"')
				return i + 1;
			i++;
		}
		return n;
	}

	private static int FindCharLiteralEnd(string line, int start)
	{
		int n = line.Length;
		int i = start + 1;
		while (i < n) {
			char c = line[i];
			if (c == '\\') {
				i += 2;
				continue;
			}
			if (c == '\'')
				return i + 1;
			i++;
		}
		return n;
	}

	// ---------------------------------------------------------------------
	// Visual Basic lexer
	// ---------------------------------------------------------------------

	private static void HighlightVisualBasicLine(string line, List<HighlightedSpan> spans, ref HighlighterState state)
	{
		int n = line.Length;
		int i = 0;
		bool seenNonWhitespace = false;
		bool typeContext = false;
		// VB has no multi-line comments or strings, but keep state reset in case a previous
		// document reused the state struct.
		state.Mode = CSharpMode.Normal;

		while (i < n) {
			char c = line[i];

			if (char.IsWhiteSpace(c)) {
				int j = i + 1;
				while (j < n && char.IsWhiteSpace(line[j]))
					j++;
				Add(spans, CodeTokenKind.Whitespace, i, j - i);
				i = j;
				continue;
			}

			if (c == '\'') {
				Add(spans, CodeTokenKind.Comment, i, n - i);
				break;
			}

			if (!seenNonWhitespace && c == '#') {
				Add(spans, CodeTokenKind.Preprocessor, i, n - i);
				break;
			}

			if (c == '"' || (c == '$' && i + 1 < n && line[i + 1] == '"')) {
				int quoteIndex = c == '$' ? i + 1 : i;
				int end = FindVisualBasicStringEnd(line, quoteIndex + 1);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (IsIdentStart(c)) {
				int start = i;
				int j = i + 1;
				while (j < n && IsIdentPart(line[j]))
					j++;
				string name = line.Substring(start, j - start);
				if (string.Equals(name, "REM", StringComparison.OrdinalIgnoreCase) &&
					(j == n || char.IsWhiteSpace(line[j]))) {
					Add(spans, CodeTokenKind.Comment, start, n - start);
					break;
				}
				bool isKeyword = VisualBasicKeywords.Contains(name);
				CodeTokenKind kind;
				if (isKeyword) {
					kind = CodeTokenKind.Keyword;
				}
				else {
					int k = j;
					while (k < n && (line[k] == ' ' || line[k] == '\t'))
						k++;
					bool followedByParen = k < n && line[k] == '(';
					if (typeContext)
						kind = CodeTokenKind.TypeName;
					else if (followedByParen)
						kind = CodeTokenKind.MethodName;
					else if (name.Length > 0 && char.IsUpper(name[0]))
						kind = CodeTokenKind.TypeName;
					else
						kind = CodeTokenKind.Plain;
				}
				Add(spans, kind, start, j - start);
				i = j;
				seenNonWhitespace = true;
				typeContext = isKeyword && VisualBasicTypeContextKeywords.Contains(name);
				continue;
			}

			if (c == '&' && i + 1 < n && line[i + 1] is 'H' or 'h' or 'B' or 'b' or 'O' or 'o') {
				int end = ScanVisualBasicNumber(line, i);
				Add(spans, CodeTokenKind.Number, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1]))) {
				int end = ScanVisualBasicNumber(line, i);
				if (end <= i)
					end = i + 1;
				Add(spans, CodeTokenKind.Number, i, end - i);
				i = end;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (TryMatchOperator(line, i, out int opLength) || c == '\\') {
				if (c == '\\')
					opLength = 1;
				Add(spans, CodeTokenKind.Operator, i, opLength);
				i += opLength;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			if (IsCSharpPunctuation(c)) {
				Add(spans, CodeTokenKind.Punctuation, i, 1);
				i++;
				seenNonWhitespace = true;
				typeContext = false;
				continue;
			}

			Add(spans, CodeTokenKind.Plain, i, 1);
			i++;
			seenNonWhitespace = true;
			typeContext = false;
		}
	}

	private static int FindVisualBasicStringEnd(string line, int start)
	{
		int n = line.Length;
		int i = start;
		while (i < n) {
			if (line[i] != '"') {
				i++;
				continue;
			}
			if (i + 1 < n && line[i + 1] == '"') {
				i += 2;
				continue;
			}
			return i + 1;
		}
		return n;
	}

	private static int ScanVisualBasicNumber(string line, int start)
	{
		int i = start;
		int n = line.Length;
		if (i < n && line[i] == '&' && i + 1 < n) {
			char kind = char.ToUpperInvariant(line[i + 1]);
			if (kind is 'H' or 'B' or 'O') {
				i += 2;
				while (i < n && (IsHexDigit(line[i]) || line[i] == '_'))
					i++;
				while (i < n && line[i] is 'S' or 's' or 'I' or 'i' or 'L' or 'l' or 'U' or 'u' or 'R' or 'r' or 'D' or 'd' or 'F' or 'f' or '%' or '&')
					i++;
				return i;
			}
		}
		while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
			i++;
		if (i < n && line[i] == '.' && i + 1 < n && char.IsDigit(line[i + 1])) {
			i++;
			while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
				i++;
		}
		if (i < n && (line[i] == 'e' || line[i] == 'E')) {
			int save = i;
			i++;
			if (i < n && (line[i] == '+' || line[i] == '-'))
				i++;
			if (i < n && char.IsDigit(line[i])) {
				while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
					i++;
			}
			else {
				i = save;
			}
		}
		while (i < n && line[i] is 'S' or 's' or 'I' or 'i' or 'L' or 'l' or 'U' or 'u' or 'R' or 'r' or 'D' or 'd' or 'F' or 'f' or 'M' or 'm' or '%' or '&') {
			if (line[i] is 'U' or 'u' && i + 1 < n && line[i + 1] is 'S' or 's' or 'I' or 'i' or 'L' or 'l') {
				i += 2;
				continue;
			}
			i++;
		}
		return i;
	}

	// ---------------------------------------------------------------------
	// IL lexer
	// ---------------------------------------------------------------------

	private static void HighlightILLine(string line, List<HighlightedSpan> spans)
	{
		int n = line.Length;
		int i = 0;
		bool atLineStart = true;

		while (i < n) {
			char c = line[i];

			if (char.IsWhiteSpace(c)) {
				int j = i + 1;
				while (j < n && char.IsWhiteSpace(line[j]))
					j++;
				Add(spans, CodeTokenKind.Whitespace, i, j - i);
				i = j;
				continue;
			}

			if (c == '/' && i + 1 < n && line[i + 1] == '/') {
				Add(spans, CodeTokenKind.Comment, i, n - i);
				break;
			}

			if (c == '/' && i + 1 < n && line[i + 1] == '*') {
				int close = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
				if (close < 0) {
					Add(spans, CodeTokenKind.Comment, i, n - i);
					break;
				}
				Add(spans, CodeTokenKind.Comment, i, close + 2 - i);
				i = close + 2;
				atLineStart = false;
				continue;
			}

			if (atLineStart && c == '.' && i + 1 < n && IsIdentStart(line[i + 1])) {
				int j = i + 1;
				while (j < n && IsIdentPart(line[j]))
					j++;
				string candidate = line.Substring(i, j - i);
				var kind = ILPrefixOpcodes.Contains(candidate) ? CodeTokenKind.Opcode : CodeTokenKind.Directive;
				Add(spans, kind, i, j - i);
				i = j;
				atLineStart = false;
				continue;
			}

			if (c == '"') {
				int end = FindRegularStringEnd(line, i + 1);
				Add(spans, CodeTokenKind.String, i, end - i);
				i = end;
				atLineStart = false;
				continue;
			}

			if (c == '\'') {
				int end = FindCharLiteralEnd(line, i);
				Add(spans, CodeTokenKind.Character, i, end - i);
				i = end;
				atLineStart = false;
				continue;
			}

			if (char.IsDigit(c)) {
				int end = ScanILNumber(line, i);
				string token = line.Substring(i, end - i);
				var kind = IsMetadataToken(token) ? CodeTokenKind.MetadataToken : CodeTokenKind.Number;
				Add(spans, kind, i, end - i);
				i = end;
				atLineStart = false;
				continue;
			}

			if (IsIdentStart(c)) {
				int j = i;
				while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_' || line[j] == '.'))
					j++;
				string candidate = line.Substring(i, j - i);
				if (ILOpcodes.Contains(candidate)) {
					Add(spans, CodeTokenKind.Opcode, i, j - i);
					i = j;
					atLineStart = false;
					continue;
				}

				int k = i;
				while (k < n && (char.IsLetterOrDigit(line[k]) || line[k] == '_'))
					k++;
				string word = line.Substring(i, k - i);
				CodeTokenKind kind = ClassifyILIdentifier(word);
				Add(spans, kind, i, k - i);
				i = k;
				atLineStart = false;
				continue;
			}

			if (c is '(' or ')' or '{' or '}' or '[' or ']' or ',' or ':' or ';' or '.') {
				Add(spans, CodeTokenKind.Punctuation, i, 1);
				i++;
				atLineStart = false;
				continue;
			}

			if (c is '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^' or '~' or '!' or '=' or '<' or '>') {
				if (i + 1 < n && EqualsPair(line, i)) {
					Add(spans, CodeTokenKind.Operator, i, 2);
					i += 2;
				}
				else {
					Add(spans, CodeTokenKind.Operator, i, 1);
					i++;
				}
				atLineStart = false;
				continue;
			}

			Add(spans, CodeTokenKind.Plain, i, 1);
			i++;
			atLineStart = false;
		}
	}

	private static bool EqualsPair(string line, int i)
	{
		char a = line[i], b = line[i + 1];
		return (a == '=' && b == '=') || (a == '!' && b == '=') || (a == '<' && b == '=') || (a == '>' && b == '=');
	}

	private static CodeTokenKind ClassifyILIdentifier(string word)
	{
		if (word.Length == 0)
			return CodeTokenKind.Plain;

		if (word.StartsWith("IL_", StringComparison.Ordinal) && word.Length > 3) {
			bool allHex = true;
			for (int i = 3; i < word.Length; i++) {
				if (!IsHexDigit(word[i])) {
					allHex = false;
					break;
				}
			}
			if (allHex)
				return CodeTokenKind.Label;
		}

		if (word.Length > 2 && word[1] == '_' && (word[0] == 'V' || word[0] == 'A')) {
			bool allDigits = true;
			for (int i = 2; i < word.Length; i++) {
				if (word[i] < '0' || word[i] > '9') {
					allDigits = false;
					break;
				}
			}
			if (allDigits)
				return word[0] == 'V' ? CodeTokenKind.Local : CodeTokenKind.Parameter;
		}

		if (ILKeywords.Contains(word))
			return CodeTokenKind.Keyword;

		if (ILPrimitiveTypes.Contains(word))
			return CodeTokenKind.TypeName;

		if (char.IsUpper(word[0]))
			return CodeTokenKind.TypeName;

		return CodeTokenKind.Plain;
	}

	private static int ScanILNumber(string line, int start)
	{
		int i = start;
		int n = line.Length;

		if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'x' || line[i + 1] == 'X')) {
			i += 2;
			while (i < n && (IsHexDigit(line[i]) || line[i] == '_'))
				i++;
			while (i < n && line[i] is 'u' or 'U' or 'l' or 'L')
				i++;
			return i;
		}

		if (line[i] == '0' && i + 1 < n && (line[i + 1] == 'b' || line[i + 1] == 'B')) {
			i += 2;
			while (i < n && (line[i] == '0' || line[i] == '1' || line[i] == '_'))
				i++;
			return i;
		}

		while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
			i++;

		if (i < n && line[i] == '.' && i + 1 < n && char.IsDigit(line[i + 1])) {
			i++;
			while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
				i++;
		}

		if (i < n && (line[i] == 'e' || line[i] == 'E')) {
			int save = i;
			i++;
			if (i < n && (line[i] == '+' || line[i] == '-'))
				i++;
			if (i < n && char.IsDigit(line[i])) {
				while (i < n && (char.IsDigit(line[i]) || line[i] == '_'))
					i++;
			}
			else {
				i = save;
			}
		}

		while (i < n && line[i] is 'f' or 'F' or 'd' or 'D' or 'm' or 'M' or 'u' or 'U' or 'l' or 'L')
			i++;

		return i;
	}

	private static bool IsMetadataToken(string token)
	{
		if (token.Length != 10)
			return false;
		if (token[0] != '0' || (token[1] != 'x' && token[1] != 'X'))
			return false;
		for (int i = 2; i < token.Length; i++) {
			if (!IsHexDigit(token[i]))
				return false;
		}
		int high = (HexValue(token[2]) << 4) | HexValue(token[3]);
		return high <= 0x2C || high == 0x70;
	}

	private static int HexValue(char c)
	{
		if (c >= '0' && c <= '9')
			return c - '0';
		if (c >= 'a' && c <= 'f')
			return c - 'a' + 10;
		return c - 'A' + 10;
	}

	// ---------------------------------------------------------------------
	// XML lexer
	// ---------------------------------------------------------------------

	private static void HighlightXmlLine(string line, List<HighlightedSpan> spans)
	{
		int n = line.Length;
		int i = 0;
		while (i < n) {
			if (MatchesAt(line, i, "<!--")) {
				int close = line.IndexOf("-->", i + 4, StringComparison.Ordinal);
				int end = close < 0 ? n : close + 3;
				Add(spans, CodeTokenKind.Comment, i, end - i);
				i = end;
				continue;
			}

			if (line[i] == '<') {
				int end = FindXmlTagEnd(line, i);
				HighlightXmlTag(line, i, end, spans);
				i = end;
				continue;
			}

			int next = line.IndexOf('<', i);
			if (next < 0)
				next = n;
			Add(spans, CodeTokenKind.Plain, i, next - i);
			i = next;
		}
	}

	private static bool MatchesAt(string line, int index, string value) =>
		index + value.Length <= line.Length && string.CompareOrdinal(line, index, value, 0, value.Length) == 0;

	private static int FindXmlTagEnd(string line, int start)
	{
		int n = line.Length;
		int i = start + 1;
		char quote = '\0';
		while (i < n) {
			char c = line[i];
			if (quote != '\0') {
				if (c == quote)
					quote = '\0';
				i++;
				continue;
			}
			if (c == '"' || c == '\'') {
				quote = c;
				i++;
				continue;
			}
			if (c == '>')
				return i + 1;
			i++;
		}
		return n;
	}

	private static void HighlightXmlTag(string line, int start, int end, List<HighlightedSpan> spans)
	{
		int i = start;
		Add(spans, CodeTokenKind.Punctuation, i, 1);
		i++;

		if (i < end && (line[i] == '/' || line[i] == '?')) {
			Add(spans, CodeTokenKind.Punctuation, i, 1);
			i++;
		}

		// Tag name.
		int nameStart = i;
		while (i < end && IsXmlNameChar(line[i]))
			i++;
		if (i > nameStart)
			Add(spans, CodeTokenKind.TypeName, nameStart, i - nameStart);

		while (i < end) {
			char c = line[i];
			if (char.IsWhiteSpace(c)) {
				int j = i + 1;
				while (j < end && char.IsWhiteSpace(line[j]))
					j++;
				Add(spans, CodeTokenKind.Whitespace, i, j - i);
				i = j;
				continue;
			}

			if (c == '>' || c == '/' || c == '?' || c == '<') {
				Add(spans, CodeTokenKind.Punctuation, i, 1);
				i++;
				continue;
			}

			if (c == '=') {
				Add(spans, CodeTokenKind.Operator, i, 1);
				i++;
				continue;
			}

			if (c == '"' || c == '\'') {
				int j = i + 1;
				while (j < end && line[j] != c)
					j++;
				if (j < end)
					j++;
				Add(spans, CodeTokenKind.String, i, j - i);
				i = j;
				continue;
			}

			if (IsXmlNameChar(c)) {
				int j = i + 1;
				while (j < end && IsXmlNameChar(line[j]))
					j++;
				Add(spans, CodeTokenKind.Plain, i, j - i);
				i = j;
				continue;
			}

			Add(spans, CodeTokenKind.Plain, i, 1);
			i++;
		}
	}

	private static bool IsXmlNameChar(char c) =>
		char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or '&' or '#';
}
