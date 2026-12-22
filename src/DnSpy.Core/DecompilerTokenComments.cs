using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>Result of adding token/RVA comments; maps original 1-based line numbers to the new text.</summary>
public sealed record TokenCommentApplication(
	string Text,
	IReadOnlyList<KeyValuePair<int, int>> InsertionsByLineIndex,
	IReadOnlyDictionary<int, int>? TokenLines = null)
{
	/// <summary>Maps a token to the 1-based declaration line that follows its injected comment.</summary>
	public int? GetTokenLine(int token) =>
		TokenLines is not null && TokenLines.TryGetValue(token, out var line) ? line : null;

	/// <summary>Maps a 1-based line number in the original text to the corresponding line in <see cref="Text"/>.</summary>
	public int MapLine(int originalLine1Based)
	{
		if (originalLine1Based <= 0)
			return originalLine1Based;
		var originalIndex = originalLine1Based - 1;
		// Values are cumulative counts of inserted lines through each original line index.
		var added = 0;
		foreach (var pair in InsertionsByLineIndex)
		{
			if (pair.Key > originalIndex)
				break;
			added = pair.Value;
		}
		return originalLine1Based + added;
	}
}

/// <summary>
/// Adds dnSpy's metadata token/RVA/file-offset comments to decompiled C# and IL output.
/// Ported from dnSpy's AstBuilder.AddComment (GPLv3) because ICSharpCode.Decompiler 11.x no
/// longer emits them itself.
/// </summary>
public static class DecompilerTokenComments
{
	private sealed record Insertion(int LineIndex, string Indent, List<string> Comments);

	private sealed class LexState
	{
		public bool BlockComment;
		public bool VerbatimString;
		public bool String;
		public bool Char;
		public bool RawString;
		public int RawQuoteCount;
		public bool Escaped;
	}

	private sealed class TypeScope
	{
		public required TypeDef Type { get; init; }
		public required int BodyDepth { get; init; }
	}

	private sealed class PendingScope
	{
		public TypeDef? Type { get; init; }
		public string? Namespace { get; init; }
		public required int DeclDepth { get; init; }
	}

	private sealed class NsScope
	{
		public required string Name { get; init; }
		public required int BodyDepth { get; init; }
	}

	/// <summary>
	/// Inserts <c>// Token: 0x... RID: n RVA: 0x... File Offset: 0x...</c> comments before
	/// types and members in decompiled C# text.
	/// </summary>
	public static TokenCommentApplication InjectCSharp(string source, ModuleDef? module, IMDTokenProvider? fallbackToken = null)
	{
		if (string.IsNullOrEmpty(source) || module is null)
			return new TokenCommentApplication(source ?? "", Array.Empty<KeyValuePair<int, int>>());

		var lines = (source ?? "").Split('\n');
		var insertions = new List<Insertion>();
		var usedTokens = new HashSet<uint>();
		var allTypes = new List<TypeDef>();
		try
		{
			foreach (var type in module.GetTypes())
				allTypes.Add(type);
		}
		catch
		{
			return new TokenCommentApplication(source ?? "", Array.Empty<KeyValuePair<int, int>>());
		}

		var typeStack = new List<TypeScope>();
		var nsStack = new List<NsScope>();
		var pendingScopes = new List<PendingScope>();
		var fileScopedNamespace = "";
		var pendingAttributeStart = -1;
		var attributeBracketDepth = 0;
		var depth = 0;
		var lex = new LexState();

		int CurrentDeclDepth()
		{
			if (typeStack.Count > 0)
				return typeStack[^1].BodyDepth;
			if (nsStack.Count > 0)
				return nsStack[^1].BodyDepth;
			return 0;
		}

		string CurrentNamespace()
		{
			var parts = new List<string>();
			foreach (var ns in nsStack)
			{
				if (!string.IsNullOrEmpty(ns.Name))
					parts.Add(ns.Name);
			}
			if (!string.IsNullOrEmpty(fileScopedNamespace))
				parts.Add(fileScopedNamespace);
			return string.Join(".", parts);
		}

		for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
		{
			var rawLine = lines[lineIndex];
			var depthBefore = depth;
			var codeOnly = ScanLine(rawLine, lex, out var braceDelta);
			var depthAfter = depth + braceDelta;
			var trimmed = codeOnly.Trim();

			// Activate pending type/namespace scopes when their opening brace appears.
			if (pendingScopes.Count > 0)
			{
				foreach (var pending in pendingScopes)
				{
					if (depthAfter > pending.DeclDepth)
					{
						if (pending.Type is not null)
							typeStack.Add(new TypeScope { Type = pending.Type, BodyDepth = pending.DeclDepth + 1 });
						else if (pending.Namespace is not null)
							nsStack.Add(new NsScope { Name = pending.Namespace, BodyDepth = pending.DeclDepth + 1 });
					}
				}
				pendingScopes.RemoveAll(p => depthAfter > p.DeclDepth);
			}

			var declDepth = CurrentDeclDepth();
			var isTopLevelContext = depthBefore == declDepth;
			var activeType = typeStack.Count > 0 && typeStack[^1].BodyDepth == depthBefore ? typeStack[^1].Type : null;

			if (trimmed.Length > 0 && isTopLevelContext && pendingAttributeStart < 0 && trimmed.StartsWith('[') &&
				!trimmed.StartsWith("[assembly:", StringComparison.Ordinal) &&
				!trimmed.StartsWith("[module:", StringComparison.Ordinal))
			{
				pendingAttributeStart = lineIndex;
				attributeBracketDepth = 0;
			}
			if (pendingAttributeStart >= 0)
			{
				foreach (var c in codeOnly)
				{
					if (c == '[')
						attributeBracketDepth++;
					else if (c == ']')
						attributeBracketDepth = Math.Max(0, attributeBracketDepth - 1);
				}
				if (attributeBracketDepth > 0 || trimmed.StartsWith('[') || trimmed.Length == 0)
				{
					// Still inside attribute list or blank continuation.
				}
			}

			if (trimmed.Length > 0 && isTopLevelContext && attributeBracketDepth == 0 && !trimmed.StartsWith('[') &&
				!trimmed.StartsWith('#') && !trimmed.StartsWith("//"))
			{
				// Namespace declaration.
				if (TryParseNamespace(trimmed, out var nsName, out var isFileScoped))
				{
					if (isFileScoped)
						fileScopedNamespace = CombineNamespace(fileScopedNamespace, nsName);
					else
						pendingScopes.Add(new PendingScope { Namespace = nsName, DeclDepth = depthBefore });
					// Namespace declaration can have attributes? no.
				}
				else if (TryParseTypeDeclaration(trimmed, out var typeKeyword, out var typeName))
				{
					var parentType = typeStack.Count > 0 ? typeStack[^1].Type : null;
					var ns = CurrentNamespace();
					var typeDef = FindType(allTypes, ns, parentType, typeName, fallbackToken);
					if (typeDef is not null)
					{
						var insertLine = pendingAttributeStart >= 0 ? pendingAttributeStart : lineIndex;
						var comments = new List<string>();
						if (typeKeyword == "delegate")
						{
							var invoke = typeDef.Methods.FirstOrDefault(m => m.Name?.String == "Invoke" && usedTokens.Add(m.MDToken.Raw));
							if (invoke is not null)
							{
								var invokeComment = FormatMemberComment(invoke, "Invoke");
								if (invokeComment is not null)
									comments.Add(invokeComment);
							}
						}
						var typeComment = FormatMemberComment(typeDef);
						if (typeComment is not null)
							comments.Insert(0, typeComment);
						AddInsertion(insertions, insertLine, rawLine, comments);
						usedTokens.Add(typeDef.MDToken.Raw);
						pendingScopes.Add(new PendingScope { Type = typeDef, DeclDepth = depthBefore });
						if (depthAfter > depthBefore)
						{
							typeStack.Add(new TypeScope { Type = typeDef, BodyDepth = depthBefore + 1 });
							pendingScopes.RemoveAll(p => ReferenceEquals(p.Type, typeDef));
						}
						pendingAttributeStart = -1;
						attributeBracketDepth = 0;
					}
				}
				else if (activeType is not null)
				{
					var insertLine = pendingAttributeStart >= 0 ? pendingAttributeStart : lineIndex;
					var comments = new List<string>();
					if (activeType.IsEnum && TryParseEnumMember(trimmed, out var enumName))
					{
						var field = TakeField(activeType, enumName, usedTokens);
						if (field is not null)
						{
							var c = FormatMemberComment(field);
							if (c is not null)
								comments.Add(c);
						}
					}
					else
					{
						CollectMemberComments(activeType, trimmed, usedTokens, comments);
					}
					if (comments.Count > 0)
					{
						AddInsertion(insertions, insertLine, rawLine, comments);
						pendingAttributeStart = -1;
						attributeBracketDepth = 0;
					}
					else if (pendingAttributeStart >= 0 && !IsLikelyDeclarationLine(trimmed))
					{
						// Keep pending attribute if this was e.g. a multi-line attribute continuation.
					}
					else
					{
						pendingAttributeStart = -1;
						attributeBracketDepth = 0;
					}
				}
				else if (pendingAttributeStart >= 0 && !trimmed.StartsWith('['))
				{
					pendingAttributeStart = -1;
					attributeBracketDepth = 0;
				}
			}

			depth = depthAfter;
			while (typeStack.Count > 0 && depth < typeStack[^1].BodyDepth)
				typeStack.RemoveAt(typeStack.Count - 1);
			while (nsStack.Count > 0 && depth < nsStack[^1].BodyDepth)
				nsStack.RemoveAt(nsStack.Count - 1);
		}

		if (insertions.Count == 0 && fallbackToken is IMemberDef fallbackMember && fallbackMember is not TypeDef)
		{
			// Member-only decompilation (no containing type declaration in the text): place the
			// comment directly above the declaration line.
			var comment = FormatMemberComment(fallbackMember);
			if (comment is not null)
			{
				var lineIndex = FindFallbackMemberLine(lines, fallbackMember);
				if (lineIndex >= 0)
					AddInsertion(insertions, lineIndex, lines[lineIndex], new List<string> { comment });
			}
		}

		return ApplyInsertions(source ?? "", lines, insertions);
	}

	/// <summary>
	/// Adds token/RVA comments before IL type and member declarations. Uses the inline metadata
	/// token comments emitted by ReflectionDisassembler when available; falls back to matching
	/// type declarations by name.
	/// </summary>
	public static TokenCommentApplication InjectIL(
		string source,
		ModuleDef? module,
		IMDTokenProvider? fallbackToken = null,
		bool includeTokenComments = true,
		Func<IMemberDef, IEnumerable<string>>? extraComments = null)
	{
		if (string.IsNullOrEmpty(source) || module is null)
			return new TokenCommentApplication(source ?? "", Array.Empty<KeyValuePair<int, int>>());
		var lines = (source ?? "").Split('\n');
		var insertions = new List<Insertion>();
		var allTypes = new List<TypeDef>();
		try
		{
			foreach (var type in module.GetTypes())
				allTypes.Add(type);
		}
		catch
		{
			return new TokenCommentApplication(source ?? "", Array.Empty<KeyValuePair<int, int>>());
		}
		var typeStack = new List<TypeDef?>();
		var usedTokens = new HashSet<uint>();
		for (var i = 0; i < lines.Length; i++)
		{
			var raw = lines[i];
			var trimmed = raw.TrimStart();
			if (trimmed.StartsWith("} // end of class", StringComparison.Ordinal))
			{
				if (typeStack.Count > 0)
					typeStack.RemoveAt(typeStack.Count - 1);
				continue;
			}
			if (!(trimmed.StartsWith(".class", StringComparison.Ordinal) ||
				trimmed.StartsWith(".method", StringComparison.Ordinal) ||
				trimmed.StartsWith(".field", StringComparison.Ordinal) ||
				trimmed.StartsWith(".property", StringComparison.Ordinal) ||
				trimmed.StartsWith(".event", StringComparison.Ordinal)))
				continue;

			var logicalLine = trimmed;
			if ((trimmed.StartsWith(".method", StringComparison.Ordinal) || trimmed.StartsWith(".property", StringComparison.Ordinal)) &&
				trimmed.IndexOf('(') < 0)
			{
				// ReflectionDisassembler splits long method/property signatures over multiple lines;
				// join the following lines until the parameter list starts so the member name is found.
				var sbLine = new StringBuilder(logicalLine);
				for (var j = i + 1; j < lines.Length && j < i + 32 && sbLine.ToString().IndexOf('(') < 0; j++)
				{
					var next = lines[j].Trim();
					if (next.Length == 0 || next.StartsWith("//", StringComparison.Ordinal) ||
						next.StartsWith(".", StringComparison.Ordinal) || next.StartsWith("{", StringComparison.Ordinal) ||
						next.StartsWith("}", StringComparison.Ordinal))
						break;
					sbLine.Append(' ').Append(next);
				}
				logicalLine = sbLine.ToString();
			}

			var comments = new List<string>();
			void AddCommentsFor(IMemberDef? resolved)
			{
				if (resolved is null)
					return;
				if (extraComments is not null)
				{
					try
					{
						foreach (var extra in extraComments(resolved))
						{
							if (!string.IsNullOrWhiteSpace(extra))
								comments.Add(extra);
						}
					}
					catch
					{
						// Optional extras (for example XML docs) must never fail disassembly.
					}
				}
				if (!includeTokenComments)
					return;
				var tokenComment = FormatMemberComment(resolved);
				if (tokenComment is not null)
					comments.Add(tokenComment);
			}
			var inlineToken = TryExtractInlineToken(trimmed);
			IMDTokenProvider? provider = null;
			if (inlineToken != 0)
			{
				try { provider = module.ResolveToken(inlineToken); }
				catch { provider = null; }
			}
			if (trimmed.StartsWith(".class", StringComparison.Ordinal))
			{
				var resolvedType = provider as TypeDef;
				if (resolvedType is null)
					resolvedType = FindTypeByILName(allTypes, trimmed, typeStack);
				if (resolvedType is not null)
				{
					AddCommentsFor(resolvedType);
					usedTokens.Add(resolvedType.MDToken.Raw);
					typeStack.Add(resolvedType);
				}
				else
					typeStack.Add(null);
			}
			else
			{
				IMemberDef? member = provider as IMemberDef;
				if (member is not null && !IsMemberOfCurrentType(member, typeStack))
					member = null;
				if (member is null)
				{
					var currentType = typeStack.Count > 0 ? typeStack[^1] : null;
					if (currentType is not null)
						member = ResolveILMember(currentType, logicalLine, usedTokens);
				}
				if (member is not null)
				{
					AddCommentsFor(member);
					usedTokens.Add(member.MDToken.Raw);
				}
			}
			if (comments.Count > 0)
			{
				var indent = GetIndent(raw);
				insertions.Add(new Insertion(i, indent, comments));
			}
			else if (i == 0 && fallbackToken is IMemberDef fb)
			{
				var fallbackComments = new List<string>();
				if (extraComments is not null)
				{
					try
					{
						foreach (var extra in extraComments(fb))
						{
							if (!string.IsNullOrWhiteSpace(extra))
								fallbackComments.Add(extra);
						}
					}
					catch
					{
					}
				}
				if (includeTokenComments)
				{
					var c = FormatMemberComment(fb);
					if (c is not null)
						fallbackComments.Add(c);
				}
				if (fallbackComments.Count > 0)
					insertions.Add(new Insertion(i, "", fallbackComments));
			}
		}
		return ApplyInsertions(source ?? "", lines, insertions);
	}

	private static TokenCommentApplication ApplyInsertions(string source, string[] lines, List<Insertion> insertions)
	{
		if (insertions.Count == 0)
			return new TokenCommentApplication(source, Array.Empty<KeyValuePair<int, int>>(), new Dictionary<int, int>());
		var merged = new Dictionary<int, (string Indent, List<string> Comments)>();
		foreach (var ins in insertions.OrderBy(i => i.LineIndex))
		{
			if (ins.LineIndex < 0 || ins.LineIndex >= lines.Length)
				continue;
			if (!merged.TryGetValue(ins.LineIndex, out var existing))
			{
				existing = (ins.Indent, new List<string>());
				merged[ins.LineIndex] = existing;
			}
			existing.Comments.AddRange(ins.Comments);
		}
		var output = new List<string>(lines.Length + merged.Values.Sum(v => v.Comments.Count));
		var byOriginalIndex = new List<KeyValuePair<int, int>>();
		var tokenLines = new Dictionary<int, int>();
		var addedSoFar = 0;
		for (var i = 0; i < lines.Length; i++)
		{
			if (merged.TryGetValue(i, out var entry) && entry.Comments.Count > 0)
			{
				int declarationLine = output.Count + entry.Comments.Count + 1;
				foreach (var comment in entry.Comments)
				{
					output.Add(entry.Indent + comment);
					foreach (var token in ExtractTokens(comment))
						tokenLines.TryAdd(unchecked((int)token), declarationLine);
				}
				addedSoFar += entry.Comments.Count;
				byOriginalIndex.Add(new KeyValuePair<int, int>(i, addedSoFar));
			}
			output.Add(lines[i]);
		}
		return new TokenCommentApplication(string.Join("\n", output), byOriginalIndex, tokenLines);
	}

	private static IEnumerable<uint> ExtractTokens(string comment)
	{
		const string marker = "Token: 0x";
		int search = 0;
		while (true)
		{
			int index = comment.IndexOf(marker, search, StringComparison.Ordinal);
			if (index < 0)
				yield break;
			int start = index + marker.Length;
			int end = start;
			while (end < comment.Length && end - start < 8 && Uri.IsHexDigit(comment[end]))
				end++;
			if (end - start == 8 && uint.TryParse(comment.AsSpan(start, 8), System.Globalization.NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var token))
				yield return token;
			search = end;
		}
	}

	private static void AddInsertion(List<Insertion> insertions, int lineIndex, string rawLine, List<string> comments)
	{
		if (comments.Count == 0 || lineIndex < 0)
			return;
		insertions.RemoveAll(i => i.LineIndex == lineIndex);
		insertions.Add(new Insertion(lineIndex, GetIndent(rawLine), comments));
	}

	private static string GetIndent(string line)
	{
		var i = 0;
		while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
			i++;
		return i == 0 ? "" : line[..i];
	}

	internal static string? FormatMemberComment(IMemberDef? member, string? label = null)
	{
		if (member is null)
			return null;
		try
		{
			var raw = member.MDToken.Raw;
			if (raw == 0)
				return null;
			var sb = new StringBuilder();
			sb.Append("// ");
			if (!string.IsNullOrEmpty(label))
				sb.Append('(').Append(label).Append(") ");
			sb.Append("Token: 0x").Append(raw.ToString("X8", CultureInfo.InvariantCulture));
			sb.Append(" RID: ").Append(member.MDToken.Rid.ToString(CultureInfo.InvariantCulture));
			if (TryGetRva(member, out var rva, out var fileOffset))
			{
				sb.Append(" RVA: 0x").Append(rva.ToString("X8", CultureInfo.InvariantCulture));
				sb.Append(" File Offset: 0x").Append(fileOffset.ToString("X8", CultureInfo.InvariantCulture));
			}
			return sb.ToString();
		}
		catch
		{
			return null;
		}
	}

	private static bool TryGetRva(IMemberDef member, out uint rva, out uint fileOffset)
	{
		rva = 0;
		fileOffset = 0;
		try
		{
			if (member is MethodDef method)
				rva = (uint)method.RVA;
			else if (member is FieldDef field)
				rva = (uint)field.RVA;
			if (rva == 0)
				return false;
			if (member.Module is ModuleDefMD md && md.Metadata?.PEImage is { } pe)
				fileOffset = (uint)pe.ToFileOffset((RVA)rva);
			else
				fileOffset = rva;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static string ScanLine(string line, LexState st, out int braceDelta)
	{
		var sb = new StringBuilder(line.Length);
		for (var i = 0; i < line.Length; i++)
		{
			var c = line[i];
			if (st.BlockComment)
			{
				if (c == '*' && i + 1 < line.Length && line[i + 1] == '/')
				{
					st.BlockComment = false;
					i++;
					sb.Append("  ");
				}
				else
					sb.Append(' ');
				continue;
			}
			if (st.RawString)
			{
				if (c == '"')
				{
					var count = 0;
					while (i < line.Length && line[i] == '"')
					{
						count++;
						i++;
					}
					i--;
					if (count >= st.RawQuoteCount)
					{
						st.RawString = false;
						st.RawQuoteCount = 0;
					}
				}
				sb.Append(' ');
				continue;
			}
			if (st.VerbatimString)
			{
				if (c == '"')
				{
					if (i + 1 < line.Length && line[i + 1] == '"')
						i++;
					else
					{
						st.VerbatimString = false;
						st.String = false;
					}
				}
				sb.Append(' ');
				continue;
			}
			if (st.String)
			{
				if (st.Escaped)
					st.Escaped = false;
				else if (c == '\\')
					st.Escaped = true;
				else if (c == '"')
					st.String = false;
				sb.Append(' ');
				continue;
			}
			if (st.Char)
			{
				if (st.Escaped)
					st.Escaped = false;
				else if (c == '\\')
					st.Escaped = true;
				else if (c == '\'')
					st.Char = false;
				sb.Append(' ');
				continue;
			}

			if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
			{
				sb.Append(' ', line.Length - i);
				break;
			}
			if (c == '/' && i + 1 < line.Length && line[i + 1] == '*')
			{
				st.BlockComment = true;
				sb.Append("  ");
				i++;
				continue;
			}
			// Raw string literal prefix: one or more '$' followed by at least three '"'.
			if ((c == '$' || c == '"') && i < line.Length)
			{
				var quoteStart = i;
				while (quoteStart < line.Length && line[quoteStart] == '$')
					quoteStart++;
				var quoteCount = 0;
				while (quoteStart + quoteCount < line.Length && line[quoteStart + quoteCount] == '"')
					quoteCount++;
				if (quoteCount >= 3)
				{
					st.RawString = true;
					st.RawQuoteCount = quoteCount;
					sb.Append(' ', quoteStart + quoteCount - i);
					i = quoteStart + quoteCount - 1;
					continue;
				}
			}
			if (c == '@' && i + 1 < line.Length && line[i + 1] == '"')
			{
				st.VerbatimString = true;
				st.String = true;
				sb.Append("  ");
				i++;
				continue;
			}
			if (c == '$' && i + 1 < line.Length && line[i + 1] == '"')
			{
				st.String = true;
				sb.Append("  ");
				i++;
				continue;
			}
			if (c == '"')
			{
				st.String = true;
				sb.Append(' ');
				continue;
			}
			if (c == '\'')
			{
				st.Char = true;
				sb.Append(' ');
				continue;
			}
			sb.Append(c);
		}
		var code = sb.ToString();
		braceDelta = 0;
		foreach (var c in code)
		{
			if (c == '{')
				braceDelta++;
			else if (c == '}')
				braceDelta--;
		}
		return code;
	}

	private static bool TryParseNamespace(string trimmed, out string name, out bool fileScoped)
	{
		name = "";
		fileScoped = false;
		if (!trimmed.StartsWith("namespace ", StringComparison.Ordinal))
			return false;
		var rest = trimmed["namespace ".Length..].Trim();
		var semi = rest.IndexOf(';');
		var brace = rest.IndexOf('{');
		if (semi >= 0 && (brace < 0 || semi < brace))
		{
			name = rest[..semi].Trim();
			fileScoped = true;
			return name.Length > 0;
		}
		if (brace >= 0)
			rest = rest[..brace].Trim();
		name = rest.Trim();
		return name.Length > 0;
	}

	private static string CombineNamespace(string a, string b)
	{
		if (string.IsNullOrEmpty(a))
			return b;
		if (string.IsNullOrEmpty(b))
			return a;
		return a + "." + b;
	}

	private static bool TryParseTypeDeclaration(string trimmed, out string keyword, out string typeName)
	{
		keyword = "";
		typeName = "";
		// Strip leading modifiers until a type keyword.
		var tokens = Tokenize(trimmed);
		for (var i = 0; i < tokens.Count; i++)
		{
			var t = tokens[i];
			if (t is "class" or "struct" or "interface" or "enum" or "delegate" or "record")
			{
				// 'record' may be followed by 'class'/'struct'
				keyword = t;
				var nameIndex = i + 1;
				if (t == "record")
				{
					if (nameIndex < tokens.Count && tokens[nameIndex] is "class" or "struct")
						nameIndex++;
					keyword = "class";
				}
				// 'delegate' keyword is followed by return type then name; find name before '('
				if (t == "delegate")
				{
					var paren = trimmed.IndexOf('(');
					var header = paren >= 0 ? trimmed[..paren] : trimmed;
					var hTokens = Tokenize(header);
					for (var j = hTokens.Count - 1; j >= 0; j--)
					{
						if (IsIdentifier(hTokens[j]))
						{
							typeName = hTokens[j];
							return typeName.Length > 0;
						}
					}
					return false;
				}
				if (nameIndex < tokens.Count && IsIdentifier(tokens[nameIndex]))
				{
					typeName = tokens[nameIndex];
					return typeName.Length > 0;
				}
				return false;
			}
			if (t is "=" or ";" or "(" or "{" or "=>" || t.StartsWith("//", StringComparison.Ordinal))
				break;
		}
		return false;
	}

	private static bool TryParseEnumMember(string trimmed, out string name)
	{
		name = "";
		var t = trimmed.TrimEnd(',', ';', ' ');
		if (t.Length == 0 || !(char.IsLetter(t[0]) || t[0] == '_' || t[0] == '@'))
			return false;
		var tokens = Tokenize(t);
		if (tokens.Count == 0 || !IsIdentifier(tokens[0]))
			return false;
		name = tokens[0];
		return name.Length > 0;
	}

	private static void CollectMemberComments(TypeDef type, string trimmed, HashSet<uint> usedTokens, List<string> comments)
	{
		var header = ExtractDeclarationHeader(trimmed, out var terminator);
		if (header.Length == 0)
			return;
		var tokens = Tokenize(header);
		if (tokens.Count == 0)
			return;

		// Event declaration.
		var eventIndex = tokens.IndexOf("event");
		if (eventIndex >= 0)
		{
			var name = ExtractLastIdentifier(header);
			if (name.Length == 0 || name == "event")
				name = tokens.Count > eventIndex + 1 ? tokens[^1] : "";
			var simpleName = StripExplicitInterface(name);
			var evt = TakeEvent(type, simpleName, name, usedTokens);
			if (evt is not null)
			{
				var own = FormatMemberComment(evt);
				if (own is not null)
					comments.Add(own);
				if (evt.AddMethod is not null)
				{
					var c = FormatMemberComment(evt.AddMethod, "add");
					if (c is not null)
						comments.Add(c);
				}
				if (evt.RemoveMethod is not null)
				{
					var c = FormatMemberComment(evt.RemoveMethod, "remove");
					if (c is not null)
						comments.Add(c);
				}
				if (evt.InvokeMethod is not null && evt.AddMethod is null && evt.RemoveMethod is null)
				{
					var c = FormatMemberComment(evt.InvokeMethod, "invoke");
					if (c is not null)
						comments.Add(c);
				}
			}
			return;
		}

		// Indexer -> property named Item.
		if (header.StartsWith("this[", StringComparison.Ordinal) || header.Contains(" this[", StringComparison.Ordinal))
		{
			var prop = TakeProperty(type, "Item", "Item", usedTokens);
			if (prop is not null)
				AddPropertyComments(prop, comments);
			return;
		}

		var paren = FindTopLevelChar(header, '(');
		var operatorIndex = tokens.IndexOf("operator");
		if (operatorIndex >= 0)
		{
			var name = ResolveOperatorName(tokens, operatorIndex);
			var method = TakeMethod(type, name, name, usedTokens);
			if (method is not null)
				AddComment(comments, method);
			return;
		}
		// Conversion operators: 'implicit operator Type(...)' / 'explicit operator Type(...)'.
		var implicitIndex = tokens.IndexOf("implicit");
		var explicitIndex = tokens.IndexOf("explicit");
		if (implicitIndex >= 0 || explicitIndex >= 0)
		{
			var convIndex = implicitIndex >= 0 ? implicitIndex : explicitIndex;
			if (convIndex + 1 < tokens.Count && tokens[convIndex + 1] == "operator")
			{
				var name = implicitIndex >= 0 ? "op_Implicit" : "op_Explicit";
				var method = TakeMethod(type, name, name, usedTokens);
				if (method is not null)
					AddComment(comments, method);
				return;
			}
		}

		if (paren >= 0)
		{
			// Method or constructor (unless the '(' belongs to an initializer after '=').
			var eq = FindTopLevelChar(header, '=');
			if (eq >= 0 && eq < paren)
			{
				CollectFieldComments(type, header, usedTokens, comments);
				return;
			}
			var methodName = ExtractMethodName(header, paren);
			if (methodName.Length == 0)
				return;
			var simpleName = StripExplicitInterface(methodName);
			if (simpleName == "~" + StripArity(type.Name?.String ?? ""))
				simpleName = "Finalize";
			if (simpleName == StripArity(type.Name?.String ?? ""))
			{
				// Constructor or method sharing the type name: no return type before name => ctor.
				var nameIndexInTokens = tokens.FindIndex(t => StripExplicitInterface(t) == simpleName);
				var hasReturnType = nameIndexInTokens > 0 && tokens.Take(nameIndexInTokens).Any(t => IsTypeToken(t) && !IsModifier(t));
				if (!hasReturnType)
				{
					var isStatic = tokens.Contains("static");
					var ctorName = isStatic ? ".cctor" : ".ctor";
					var ctor = TakeMethod(type, ctorName, ctorName, usedTokens);
					if (ctor is not null)
						AddComment(comments, ctor);
					return;
				}
			}
			var methodDef = TakeMethod(type, simpleName, methodName, usedTokens);
			if (methodDef is not null)
				AddComment(comments, methodDef);
			return;
		}

		if (terminator == '{' || terminator == '=')
		{
			var name = ExtractLastIdentifier(header);
			if (name.Length == 0)
				return;
			var simpleName = StripExplicitInterface(name);
			var prop = TakeProperty(type, simpleName, name, usedTokens);
			if (prop is not null)
				AddPropertyComments(prop, comments);
			return;
		}

		// Field declaration (possibly multiple declarators).
		CollectFieldComments(type, header, usedTokens, comments);
	}

	private static void AddPropertyComments(PropertyDef prop, List<string> comments)
	{
		AddComment(comments, prop);
		if (prop.GetMethod is not null)
		{
			var c = FormatMemberComment(prop.GetMethod, "get");
			if (c is not null)
				comments.Add(c);
		}
		if (prop.SetMethod is not null)
		{
			var c = FormatMemberComment(prop.SetMethod, "set");
			if (c is not null)
				comments.Add(c);
		}
	}

	private static void AddComment(List<string> comments, IMemberDef member)
	{
		var c = FormatMemberComment(member);
		if (c is not null)
			comments.Add(c);
	}

	private static void CollectFieldComments(TypeDef type, string header, HashSet<uint> usedTokens, List<string> comments)
	{
		var segments = SplitTopLevel(header, ',');
		foreach (var segment in segments)
		{
			var trimmedSeg = segment.Trim();
			var eq = FindTopLevelChar(trimmedSeg, '=');
			if (eq >= 0)
				trimmedSeg = trimmedSeg[..eq].Trim();
			var name = ExtractLastIdentifier(trimmedSeg);
			if (name.Length == 0)
				continue;
			var simpleName = StripExplicitInterface(name);
			var field = TakeField(type, simpleName, name, usedTokens);
			if (field is not null)
				AddComment(comments, field);
		}
	}

	private static string ExtractDeclarationHeader(string trimmed, out char terminator)
	{
		terminator = ';';
		var end = trimmed.Length;
		var i = 0;
		int paren = 0, bracket = 0, angle = 0;
		while (i < trimmed.Length)
		{
			var c = trimmed[i];
			if (c == '(') { paren++; i++; continue; }
			if (c == ')') { paren = Math.Max(0, paren - 1); i++; continue; }
			if (c == '[') { bracket++; i++; continue; }
			if (c == ']') { bracket = Math.Max(0, bracket - 1); i++; continue; }
			if (c == '<') { angle++; i++; continue; }
			if (c == '>') { angle = Math.Max(0, angle - 1); i++; continue; }
			if (paren == 0 && bracket == 0 && angle == 0)
			{
				if (c == ';') { end = i; terminator = ';'; break; }
				if (c == '{') { end = i; terminator = '{'; break; }
				if (c == '=')
				{
					if (i + 1 < trimmed.Length && trimmed[i + 1] == '>')
					{
						end = i;
						terminator = '=';
						break;
					}
				}
			}
			i++;
		}
		return trimmed[..end].Trim();
	}

	private static string ExtractMethodName(string header, int parenIndex)
	{
		var end = parenIndex - 1;
		while (end >= 0 && char.IsWhiteSpace(header[end]))
			end--;
		if (end < 0)
			return "";
		// Skip generic parameter list <...>
		if (header[end] == '>')
		{
			var depth = 0;
			var i = end;
			for (; i >= 0; i--)
			{
				if (header[i] == '>') depth++;
				else if (header[i] == '<')
				{
					depth--;
					if (depth == 0) break;
				}
			}
			end = i - 1;
			while (end >= 0 && char.IsWhiteSpace(header[end]))
				end--;
		}
		var start = end;
		while (start >= 0 && (IsIdentifierPart(header[start]) || header[start] == '.' || header[start] == '~'))
			start--;
		start++;
		return start <= end ? header[start..(end + 1)] : "";
	}

	private static string ExtractLastIdentifier(string header)
	{
		var end = header.Length - 1;
		while (end >= 0 && char.IsWhiteSpace(header[end]))
			end--;
		if (end < 0)
			return "";
		// Skip generic params on name
		if (header[end] == '>')
		{
			var depth = 0;
			var i = end;
			for (; i >= 0; i--)
			{
				if (header[i] == '>') depth++;
				else if (header[i] == '<')
				{
					depth--;
					if (depth == 0) break;
				}
			}
			end = i - 1;
			while (end >= 0 && char.IsWhiteSpace(header[end]))
				end--;
		}
		var start = end;
		while (start >= 0 && (IsIdentifierPart(header[start]) || header[start] == '.'))
			start--;
		start++;
		return start <= end ? header[start..(end + 1)] : "";
	}

	private static string ResolveOperatorName(List<string> tokens, int operatorIndex)
	{
		// Collect operator token(s) after 'operator'.
		var sb = new StringBuilder();
		for (var i = operatorIndex + 1; i < tokens.Count; i++)
		{
			var t = tokens[i];
			if (t == "(")
				break;
			sb.Append(t);
		}
		var op = sb.ToString();
		return op switch
		{
			"+" => "op_Addition",
			"-" => "op_Subtraction",
			"*" => "op_Multiply",
			"/" => "op_Division",
			"%" => "op_Modulus",
			"&" => "op_BitwiseAnd",
			"|" => "op_BitwiseOr",
			"^" => "op_ExclusiveOr",
			"!" => "op_LogicalNot",
			"~" => "op_OnesComplement",
			"++" => "op_Increment",
			"--" => "op_Decrement",
			"<<" => "op_LeftShift",
			">>" => "op_RightShift",
			">>>" => "op_UnsignedRightShift",
			"==" => "op_Equality",
			"!=" => "op_Inequality",
			">" => "op_GreaterThan",
			"<" => "op_LessThan",
			">=" => "op_GreaterThanOrEqual",
			"<=" => "op_LessThanOrEqual",
			"true" => "op_True",
			"false" => "op_False",
			_ => "op_" + op,
		};
	}

	private static int FindFallbackMemberLine(string[] lines, IMemberDef member)
	{
		var name = member.Name?.String ?? "";
		if (name.Length == 0)
			return -1;
		if (name is ".ctor" or ".cctor")
			return FindFirstLine(lines, " " + member.DeclaringType?.Name?.String + "(");
		if (member is MethodDef)
			return FindFirstLine(lines, name + "(");
		if (member is PropertyDef or EventDef or FieldDef)
			return FindFirstLine(lines, name);
		return -1;
	}

	private static int FindFirstLine(string[] lines, string needle)
	{
		if (string.IsNullOrEmpty(needle))
			return -1;
		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(needle, StringComparison.Ordinal) && !lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
				return i;
		}
		return -1;
	}

	private static bool IsLikelyDeclarationLine(string trimmed)
	{
		if (trimmed.Length == 0)
			return false;
		var tokens = Tokenize(trimmed);
		if (tokens.Count == 0)
			return false;
		return tokens.Any(t => t is "class" or "struct" or "interface" or "enum" or "delegate" or "record" or "event" or "operator") ||
			trimmed.Contains('(') || trimmed.Contains('{') || trimmed.Contains("=>", StringComparison.Ordinal) || trimmed.EndsWith(';');
	}

	private static List<string> Tokenize(string text)
	{
		var tokens = new List<string>();
		var i = 0;
		while (i < text.Length)
		{
			var c = text[i];
			if (char.IsWhiteSpace(c))
			{
				i++;
				continue;
			}
			if (IsIdentifierStart(c))
			{
				var start = i++;
				while (i < text.Length && IsIdentifierPart(text[i]))
					i++;
				tokens.Add(text[start..i]);
				continue;
			}
			if (char.IsDigit(c))
			{
				var start = i++;
				while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
					i++;
				tokens.Add(text[start..i]);
				continue;
			}
			// Multi-char operators.
			if (i + 2 < text.Length && text.Substring(i, 3) == ">>>")
			{
				tokens.Add(">>>");
				i += 3;
				continue;
			}
			if (i + 1 < text.Length)
			{
				var two = text.Substring(i, 2);
				if (two is "==" or "!=" or ">=" or "<=" or "&&" or "||" or "=>" or "<<" or ">>" or "++" or "--" or "??" or "?." or "::")
				{
					tokens.Add(two);
					i += 2;
					continue;
				}
			}
			tokens.Add(c.ToString());
			i++;
		}
		return tokens;
	}

	private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_' || c == '@';
	private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
	private static bool IsIdentifier(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_' || s[0] == '@');
	private static bool IsModifier(string s) => s is "public" or "private" or "protected" or "internal" or "static" or "sealed" or "abstract" or "virtual" or "override" or "readonly" or "ref" or "new" or "unsafe" or "partial" or "async" or "extern" or "const" or "volatile" or "required" or "file" or "extern" or "implicit" or "explicit";
	private static bool IsTypeToken(string s) => !IsModifier(s) && s is not ("void" or "class" or "struct" or "interface" or "enum" or "delegate" or "record" or "operator" or "event") && !s.Contains('=') && !s.Contains(';');

	private static string StripExplicitInterface(string name)
	{
		var idx = name.LastIndexOf('.');
		return idx >= 0 && idx + 1 < name.Length ? name[(idx + 1)..] : name;
	}

	private static string StripArity(string name)
	{
		var idx = name.IndexOf('`');
		return idx >= 0 ? name[..idx] : name;
	}

	private static int FindTopLevelChar(string text, char target)
	{
		var paren = 0;
		var bracket = 0;
		var angle = 0;
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (c == target && paren == 0 && bracket == 0 && angle == 0)
			{
				if (target == '=' && i + 1 < text.Length && text[i + 1] == '>')
					continue;
				return i;
			}
			if (c == '(') paren++;
			else if (c == ')') paren = Math.Max(0, paren - 1);
			else if (c == '[') bracket++;
			else if (c == ']') bracket = Math.Max(0, bracket - 1);
			else if (c == '<') angle++;
			else if (c == '>') angle = Math.Max(0, angle - 1);
		}
		return -1;
	}

	private static List<string> SplitTopLevel(string text, char separator)
	{
		var result = new List<string>();
		var start = 0;
		var paren = 0;
		var bracket = 0;
		var angle = 0;
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (c == '(') paren++;
			else if (c == ')') paren = Math.Max(0, paren - 1);
			else if (c == '[') bracket++;
			else if (c == ']') bracket = Math.Max(0, bracket - 1);
			else if (c == '<') angle++;
			else if (c == '>') angle = Math.Max(0, angle - 1);
			else if (c == separator && paren == 0 && bracket == 0 && angle == 0)
			{
				result.Add(text[start..i]);
				start = i + 1;
			}
		}
		result.Add(text[start..]);
		return result;
	}

	private static TypeDef? FindType(List<TypeDef> allTypes, string ns, TypeDef? parentType, string name, IMDTokenProvider? fallbackToken)
	{
		var simple = StripArity(name);
		if (fallbackToken is TypeDef fallbackType && string.Equals(StripArity(fallbackType.Name?.String ?? ""), simple, StringComparison.Ordinal))
		{
			if (parentType is null || ReferenceEquals(fallbackType.DeclaringType, parentType))
				return fallbackType;
		}
		if (parentType is not null)
		{
			foreach (var nested in parentType.NestedTypes)
			{
				if (string.Equals(StripArity(nested.Name?.String ?? ""), simple, StringComparison.Ordinal))
					return nested;
			}
		}
		foreach (var type in allTypes)
		{
			if (type.DeclaringType is not null)
				continue;
			if (!string.Equals(StripArity(type.Name?.String ?? ""), simple, StringComparison.Ordinal))
				continue;
			if (string.Equals(type.Namespace?.String ?? "", ns, StringComparison.Ordinal))
				return type;
		}
		// Decompiled Standalone type text may omit the namespace: match by simple name when unambiguous
		// or when there is no namespace context.
		if (string.IsNullOrEmpty(ns))
		{
			TypeDef? match = null;
			foreach (var type in allTypes)
			{
				if (type.DeclaringType is not null)
					continue;
				if (!string.Equals(StripArity(type.Name?.String ?? ""), simple, StringComparison.Ordinal))
					continue;
				if (match is not null)
					return match; // ambiguous; use first
				match = type;
			}
			return match;
		}
		// Try suffix match in case namespace was omitted while still having one in metadata.
		foreach (var type in allTypes)
		{
			if (type.DeclaringType is null && string.Equals(StripArity(type.Name?.String ?? ""), simple, StringComparison.Ordinal))
				return type;
		}
		return null;
	}

	private static MethodDef? TakeMethod(TypeDef type, string simpleName, string rawName, HashSet<uint> usedTokens)
	{
		foreach (var m in type.Methods)
		{
			var name = m.Name?.String ?? "";
			if (usedTokens.Contains(m.MDToken.Raw))
				continue;
			if (string.Equals(name, rawName, StringComparison.Ordinal) ||
				string.Equals(name, simpleName, StringComparison.Ordinal) ||
				string.Equals(name, "." + simpleName, StringComparison.Ordinal) ||
				name.EndsWith("." + simpleName, StringComparison.Ordinal))
			{
				usedTokens.Add(m.MDToken.Raw);
				return m;
			}
		}
		return null;
	}

	private static FieldDef? TakeField(TypeDef type, string simpleName, string rawName, HashSet<uint> usedTokens)
	{
		foreach (var f in type.Fields)
		{
			var name = f.Name?.String ?? "";
			if (usedTokens.Contains(f.MDToken.Raw))
				continue;
			if (string.Equals(name, rawName, StringComparison.Ordinal) ||
				string.Equals(name, simpleName, StringComparison.Ordinal) ||
				name.EndsWith("." + simpleName, StringComparison.Ordinal))
			{
				usedTokens.Add(f.MDToken.Raw);
				return f;
			}
		}
		return null;
	}

	private static FieldDef? TakeField(TypeDef type, string name, HashSet<uint> usedTokens) => TakeField(type, name, name, usedTokens);

	private static PropertyDef? TakeProperty(TypeDef type, string simpleName, string rawName, HashSet<uint> usedTokens)
	{
		foreach (var p in type.Properties)
		{
			var name = p.Name?.String ?? "";
			if (usedTokens.Contains(p.MDToken.Raw))
				continue;
			if (string.Equals(name, rawName, StringComparison.Ordinal) ||
				string.Equals(name, simpleName, StringComparison.Ordinal) ||
				name.EndsWith("." + simpleName, StringComparison.Ordinal))
			{
				usedTokens.Add(p.MDToken.Raw);
				return p;
			}
		}
		return null;
	}

	private static EventDef? TakeEvent(TypeDef type, string simpleName, string rawName, HashSet<uint> usedTokens)
	{
		foreach (var e in type.Events)
		{
			var name = e.Name?.String ?? "";
			if (usedTokens.Contains(e.MDToken.Raw))
				continue;
			if (string.Equals(name, rawName, StringComparison.Ordinal) ||
				string.Equals(name, simpleName, StringComparison.Ordinal) ||
				name.EndsWith("." + simpleName, StringComparison.Ordinal))
			{
				usedTokens.Add(e.MDToken.Raw);
				return e;
			}
		}
		return null;
	}

	private static uint TryExtractInlineToken(string line)
	{
		var idx = line.IndexOf("/* ", StringComparison.Ordinal);
		if (idx < 0)
			return 0;
		var end = line.IndexOf(" */", idx + 3, StringComparison.Ordinal);
		if (end < 0)
			return 0;
		var text = line[(idx + 3)..end].Trim();
		if (text.Length == 0 || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var token))
			return 0;
		return token;
	}

	private static bool IsMemberOfCurrentType(IMemberDef member, List<TypeDef?> typeStack)
	{
		// Nested types change the current type; members declared inside them belong there.
		if (member is TypeDef)
			return false;
		var current = typeStack.Count > 0 ? typeStack[^1] : null;
		if (current is null)
			return true;
		return ReferenceEquals(member.DeclaringType, current);
	}

	private static IMemberDef? ResolveILMember(TypeDef type, string line, HashSet<uint> usedTokens)
	{
		var directive = line.Split(' ', 2)[0];
		var name = ExtractILDeclarationName(line, directive);
		if (name.Length == 0)
			return null;
		var simple = StripArity(name);
		switch (directive)
		{
			case ".method":
				foreach (var m in type.Methods)
				{
					if (usedTokens.Contains(m.MDToken.Raw))
						continue;
					var memberName = m.Name?.String ?? "";
					if (string.Equals(memberName, name, StringComparison.Ordinal) ||
						string.Equals(memberName, simple, StringComparison.Ordinal) ||
						StripArity(memberName) == simple ||
						memberName.EndsWith("." + simple, StringComparison.Ordinal))
						return m;
				}
				break;
			case ".field":
				foreach (var f in type.Fields)
				{
					if (usedTokens.Contains(f.MDToken.Raw))
						continue;
					var memberName = f.Name?.String ?? "";
					if (string.Equals(memberName, name, StringComparison.Ordinal) ||
						string.Equals(memberName, simple, StringComparison.Ordinal) ||
						memberName.EndsWith("." + simple, StringComparison.Ordinal))
						return f;
				}
				break;
			case ".property":
				foreach (var p in type.Properties)
				{
					if (usedTokens.Contains(p.MDToken.Raw))
						continue;
					var memberName = p.Name?.String ?? "";
					if (string.Equals(memberName, name, StringComparison.Ordinal) ||
						string.Equals(memberName, simple, StringComparison.Ordinal) ||
						memberName.EndsWith("." + simple, StringComparison.Ordinal))
						return p;
				}
				break;
			case ".event":
				foreach (var e in type.Events)
				{
					if (usedTokens.Contains(e.MDToken.Raw))
						continue;
					var memberName = e.Name?.String ?? "";
					if (string.Equals(memberName, name, StringComparison.Ordinal) ||
						string.Equals(memberName, simple, StringComparison.Ordinal) ||
						memberName.EndsWith("." + simple, StringComparison.Ordinal))
						return e;
				}
				break;
		}
		return null;
	}

	private static string ExtractILDeclarationName(string line, string directive)
	{
		var rest = line.Length > directive.Length ? line[directive.Length..].TrimStart() : "";
		// Remove inline metadata token comment written by ReflectionDisassembler when present.
		var commentStart = rest.IndexOf("/*", StringComparison.Ordinal);
		if (commentStart >= 0)
		{
			var commentEnd = rest.IndexOf("*/", commentStart + 2, StringComparison.Ordinal);
			if (commentEnd >= 0)
				rest = rest[..commentStart] + " " + rest[(commentEnd + 2)..];
		}
		if (directive == ".method" || directive == ".property")
		{
			var paren = rest.IndexOf('(');
			if (paren >= 0)
				rest = rest[..paren];
			rest = rest.TrimEnd();
			// Last whitespace-delimited token is the method/property name; quoted names may contain spaces.
			int end = rest.Length - 1;
			if (end < 0)
				return "";
			if (rest[end] == '"')
			{
				int startQ = rest.LastIndexOf('"', end - 1);
				if (startQ >= 0)
					return rest[(startQ + 1)..end];
			}
			int start = end;
			while (start >= 0 && !char.IsWhiteSpace(rest[start]))
				start--;
			var token = rest[(start + 1)..(end + 1)].Trim();
			return token == "cil" || token == "managed" ? "" : token;
		}
		// Field/event: declaration may end with a value initializer; take the last token before it.
		var eq = rest.IndexOf('=');
		if (eq >= 0)
			rest = rest[..eq];
		rest = rest.TrimEnd();
		int lastEnd = rest.Length - 1;
		if (lastEnd < 0)
			return "";
		if (rest[lastEnd] == '"')
		{
			int startQ = rest.LastIndexOf('"', lastEnd - 1);
			if (startQ >= 0)
				return rest[(startQ + 1)..lastEnd];
		}
		int lastStart = lastEnd;
		while (lastStart >= 0 && !char.IsWhiteSpace(rest[lastStart]))
			lastStart--;
		return rest[(lastStart + 1)..(lastEnd + 1)];
	}

	private static TypeDef? FindTypeByILName(List<TypeDef> allTypes, string line, List<TypeDef?> typeStack)
	{
		var best = (TypeDef?)null;
		var bestLen = 0;
		foreach (var type in allTypes)
		{
			var full = (string.IsNullOrEmpty(type.Namespace?.String) ? "" : type.Namespace.String + ".") +
				(type.DeclaringType is null ? type.Name?.String ?? "" : type.FullName?.Replace('/', '.') ?? "");
			if (full.Length == 0)
				continue;
			if (line.Contains(full, StringComparison.Ordinal) && full.Length > bestLen)
			{
				best = type;
				bestLen = full.Length;
			}
		}
		return best;
	}
}
