using System.Text.RegularExpressions;
using DnSpy.Core;
using DnSpy.Core.Text;
using dnlib.DotNet;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.App.Services;

/// <summary>A semantic classification span (0-based line/column, UTF-16 length).</summary>
public readonly record struct SemanticTokenSpan(int Line, int Column, int Length, CodeTokenKind Kind);

/// <summary>A reference highlight span inside a document (0-based).</summary>
public readonly record struct ReferenceHighlightSpan(int Line, int Start, int Length, bool Related = false);

public sealed partial class CodeSymbolNavigator
{
	private readonly object _classificationCacheLock = new();
	private readonly Dictionary<SemanticDocument, IReadOnlyList<SemanticTokenSpan>> _classificationCache = new();

	/// <summary>
	/// Returns Roslyn semantic token classification for a C# document. Returns null when the
	/// document has no semantic classification (for non-C# text the caller keeps the lexical
	/// highlighter's output).
	/// </summary>
	public IReadOnlyList<SemanticTokenSpan>? GetSemanticClassification(
		LoadedAssembly assembly,
		string documentText,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null,
		CancellationToken cancellationToken = default)
	{
		try
		{
			if (assembly is null || string.IsNullOrEmpty(documentText))
				return null;
			var assemblies = BuildAssemblyList(assembly, otherLoadedAssemblies);
			var doc = GetSemanticDocument(assembly, documentText, assemblies);
			if (doc is null)
				return null;
			lock (_classificationCacheLock)
			{
				if (_classificationCache.TryGetValue(doc, out var cached))
					return cached;
			}
			lock (doc.Gate)
			{
				if (_classificationCache.TryGetValue(doc, out var raced))
					return raced;
				var root = doc.Tree.GetRoot(cancellationToken);
				var result = new List<SemanticTokenSpan>();
				foreach (var token in root.DescendantTokens())
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (token.IsKind(SyntaxKind.None) || token.IsKind(SyntaxKind.EndOfFileToken))
						continue;
					if (token.IsKind(SyntaxKind.IdentifierToken))
					{
						var kind = ClassifySemanticToken(doc.Model, token, cancellationToken);
						if (kind == CodeTokenKind.Plain)
							continue;
						AddSpan(doc, token, kind, result);
					}
					else if (SyntaxFacts.IsPredefinedType(token.Kind()) && !token.IsKind(SyntaxKind.VoidKeyword))
					{
						var text = token.ValueText;
						var kind = text is "string" or "object" ? CodeTokenKind.TypeName : CodeTokenKind.ValueType;
						AddSpan(doc, token, kind, result);
					}
					else if (token.IsKind(SyntaxKind.NullKeyword) || token.IsKind(SyntaxKind.TrueKeyword) ||
						token.IsKind(SyntaxKind.FalseKeyword) || token.IsKind(SyntaxKind.DefaultKeyword))
					{
						AddSpan(doc, token, CodeTokenKind.Literal, result);
					}
				}
				lock (_classificationCacheLock)
				{
					if (_classificationCache.Count > 8)
						_classificationCache.Clear();
					_classificationCache[doc] = result;
				}
				return result;
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return null;
		}
	}

	private static void AddSpan(SemanticDocument doc, SyntaxToken token, CodeTokenKind kind, List<SemanticTokenSpan> result)
	{
		if (token.Span.Length <= 0 || token.SpanStart < 0 || token.Span.End > doc.Text.Length)
			return;
		int line = FindLineIndex(doc.LineStarts, token.SpanStart);
		int column = token.SpanStart - doc.LineStarts[Math.Clamp(line, 0, doc.LineStarts.Length - 1)];
		result.Add(new SemanticTokenSpan(line, column, token.Span.Length, kind));
	}

	private static int FindLineIndex(int[] lineStarts, int offset)
	{
		int lo = 0;
		int hi = lineStarts.Length - 1;
		while (lo <= hi)
		{
			int mid = (lo + hi) / 2;
			if (lineStarts[mid] <= offset)
				lo = mid + 1;
			else
				hi = mid - 1;
		}
		return Math.Max(0, hi);
	}

	private static CodeTokenKind ClassifySemanticToken(SemanticModel model, SyntaxToken token, CancellationToken cancellationToken)
	{
		try
		{
			var declared = TryGetDeclaredSymbol(model, token);
			var symbol = declared;
			if (symbol is null)
			{
				var node = token.Parent;
				if (node is SimpleNameSyntax name)
				{
					SyntaxNode candidate = name;
					if (name.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == name)
						candidate = memberAccess;
					else if (name.Parent is MemberBindingExpressionSyntax binding && binding.Name == name)
						candidate = binding;
					symbol = GetBestSymbol(model, candidate) ?? GetBestSymbol(model, name);
				}
				else if (node is not null)
				{
					symbol = GetBestSymbol(model, node);
				}
			}
			symbol = NormalizeSemanticSymbol(symbol);
			if (symbol is null)
				return CodeTokenKind.Plain;
			return MapSymbolKind(symbol);
		}
		catch
		{
			return CodeTokenKind.Plain;
		}
	}

	private static CodeTokenKind MapSymbolKind(ISymbol symbol)
	{
		switch (symbol)
		{
			case IAliasSymbol alias:
				return MapSymbolKind(alias.Target);
			case INamedTypeSymbol type:
				if (type.TypeKind == Microsoft.CodeAnalysis.TypeKind.Enum)
					return CodeTokenKind.EnumType;
				if (type.TypeKind == Microsoft.CodeAnalysis.TypeKind.Interface)
					return CodeTokenKind.InterfaceName;
				if (type.TypeKind == Microsoft.CodeAnalysis.TypeKind.Delegate)
					return CodeTokenKind.Delegate;
				if (type.TypeKind == Microsoft.CodeAnalysis.TypeKind.Struct)
					return CodeTokenKind.ValueType;
				if (type.IsStatic)
					return CodeTokenKind.StaticType;
				if (type.IsSealed)
					return CodeTokenKind.SealedType;
				return CodeTokenKind.TypeName;
			case IFieldSymbol field:
				if (field.ContainingType?.TypeKind == Microsoft.CodeAnalysis.TypeKind.Enum)
					return CodeTokenKind.EnumField;
				if (field.IsConst)
					return CodeTokenKind.Constant;
				return field.IsStatic ? CodeTokenKind.StaticField : CodeTokenKind.InstanceField;
			case IMethodSymbol method:
				if (method.MethodKind is MethodKind.LocalFunction or MethodKind.AnonymousFunction)
					return CodeTokenKind.InstanceMethod;
				if (method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null)
					return CodeTokenKind.ExtensionMethod;
				if (method.IsExtensionMethod && method.ContainingType?.IsStatic == true &&
					method.DeclaringSyntaxReferences.Length > 0)
					return CodeTokenKind.ExtensionMethod;
				return method.IsStatic ? CodeTokenKind.StaticMethod : CodeTokenKind.InstanceMethod;
			case IPropertySymbol property:
				return property.IsStatic ? CodeTokenKind.StaticProperty : CodeTokenKind.InstanceProperty;
			case IEventSymbol evt:
				return evt.IsStatic ? CodeTokenKind.StaticEvent : CodeTokenKind.InstanceEvent;
			case ILocalSymbol:
				return CodeTokenKind.Local;
			case IParameterSymbol:
				return CodeTokenKind.Parameter;
			case IRangeVariableSymbol:
				return CodeTokenKind.Local;
			case ITypeParameterSymbol:
				return CodeTokenKind.TypeParameter;
			case INamespaceSymbol:
				return CodeTokenKind.Namespace;
			default:
				return CodeTokenKind.Plain;
		}
	}

	/// <summary>
	/// Finds all true semantic references to the symbol at (lineIndex, columnIndex) inside the
	/// document. Returns null when no symbol can be resolved (the caller falls back to lexical
	/// word matching).
	/// </summary>
	public IReadOnlyList<ReferenceHighlightSpan>? GetSemanticReferenceHighlights(
		LoadedAssembly assembly,
		AssemblyTreeNode? contextNode,
		string documentText,
		int lineIndex,
		int columnIndex,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null)
	{
		try
		{
			if (assembly is null || string.IsNullOrEmpty(documentText))
				return null;
			var assemblies = BuildAssemblyList(assembly, otherLoadedAssemblies);
			var doc = GetSemanticDocument(assembly, documentText, assemblies);
			if (doc is null)
				return null;
			lock (doc.Gate)
			{
				int offset = LineColumnToOffset(doc.LineStarts, doc.Text, lineIndex, columnIndex);
				var root = doc.Tree.GetRoot();
				var token = FindSemanticTokenForReference(doc.Model, root, offset, doc.Text.Length, out var symbol);
				if (symbol is null || token.IsKind(SyntaxKind.None))
					return null;
				var result = new List<ReferenceHighlightSpan>();
				foreach (var candidate in root.DescendantTokens())
				{
					if (!candidate.IsKind(SyntaxKind.IdentifierToken) &&
						!candidate.IsKind(SyntaxKind.ThisKeyword) &&
						!candidate.IsKind(SyntaxKind.BaseKeyword))
						continue;
					if (result.Count >= 4000)
						break;
					if (!SymbolsMatchAt(doc.Model, candidate, symbol))
						continue;
					int line = FindLineIndex(doc.LineStarts, candidate.SpanStart);
					int col = candidate.SpanStart - doc.LineStarts[Math.Clamp(line, 0, doc.LineStarts.Length - 1)];
					result.Add(new ReferenceHighlightSpan(line, col, candidate.Span.Length, false));
				}
				return result.Count > 0 ? result : null;
			}
		}
		catch
		{
			return null;
		}
	}

	private static SyntaxToken FindSemanticTokenForReference(SemanticModel model, SyntaxNode root, int offset, int textLength, out ISymbol? symbol)
	{
		symbol = null;
		offset = Math.Clamp(offset, 0, textLength);
		var token = FindSemanticToken(root, offset, textLength);
		if (token.IsKind(SyntaxKind.None))
			return token;
		if (!token.IsKind(SyntaxKind.IdentifierToken) &&
			!token.IsKind(SyntaxKind.ThisKeyword) &&
			!token.IsKind(SyntaxKind.BaseKeyword))
			return default;
		ISymbol? resolved = TryGetDeclaredSymbol(model, token);
		if (resolved is null)
		{
			var node = token.Parent;
			if (node is not null)
			{
				SyntaxNode lookup = node;
				if (node is SimpleNameSyntax name)
				{
					if (name.Parent is MemberAccessExpressionSyntax ma && ma.Name == name)
						lookup = ma;
					else if (name.Parent is MemberBindingExpressionSyntax mb && mb.Name == name)
						lookup = mb;
				}
				resolved = GetBestSymbol(model, lookup) ?? GetBestSymbol(model, node);
			}
		}
		symbol = NormalizeSemanticSymbol(resolved);
		return symbol is null ? default : token;
	}

	private static bool SymbolsMatchAt(SemanticModel model, SyntaxToken candidate, ISymbol target)
	{
		try
		{
			ISymbol? sym = TryGetDeclaredSymbol(model, candidate);
			if (sym is null)
			{
				var node = candidate.Parent;
				if (node is not null)
				{
					SyntaxNode lookup = node;
					if (node is SimpleNameSyntax name)
					{
						if (name.Parent is MemberAccessExpressionSyntax ma && ma.Name == name)
							lookup = ma;
						else if (name.Parent is MemberBindingExpressionSyntax mb && mb.Name == name)
							lookup = mb;
					}
					sym = GetBestSymbol(model, lookup) ?? GetBestSymbol(model, node);
				}
			}
			sym = NormalizeSemanticSymbol(sym);
			if (sym is null)
				return false;
			if (SymbolEqualityComparer.Default.Equals(sym, target))
				return true;
			if (SymbolEqualityComparer.Default.Equals(sym.OriginalDefinition, target.OriginalDefinition))
				return true;
			return false;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>Finds next/previous references to the symbol at the caret (semantic when available, lexical fallback).</summary>
	public IReadOnlyList<(int Line, int Column, int Length)> FindReferenceOccurrences(
		LoadedAssembly assembly,
		AssemblyTreeNode? contextNode,
		string documentText,
		int lineIndex,
		int columnIndex,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null)
	{
		var semantic = GetSemanticReferenceHighlights(assembly, contextNode, documentText, lineIndex, columnIndex, otherLoadedAssemblies);
		if (semantic is not null)
			return semantic.Select(s => (s.Line, s.Start, s.Length)).ToList();
		return FindLexicalWordOccurrences(documentText, lineIndex, columnIndex);
	}

	/// <summary>Finds definition positions (types/members) in the document for Alt+Up/Down navigation.</summary>
	public IReadOnlyList<(int Line, int Column)> FindDefinitionPositions(
		LoadedAssembly assembly,
		string documentText,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null)
	{
		var result = new List<(int Line, int Column)>();
		try
		{
			if (assembly is not null && !string.IsNullOrEmpty(documentText))
			{
				var assemblies = BuildAssemblyList(assembly, otherLoadedAssemblies);
				var doc = GetSemanticDocument(assembly, documentText, assemblies);
				if (doc is not null)
				{
					lock (doc.Gate)
					{
						var root = doc.Tree.GetRoot();
						foreach (var token in root.DescendantTokens())
						{
							if (!token.IsKind(SyntaxKind.IdentifierToken))
								continue;
							bool isDefinition = token.Parent switch
							{
								BaseTypeDeclarationSyntax td when td.Identifier == token => true,
								DelegateDeclarationSyntax dd when dd.Identifier == token => true,
								BaseMethodDeclarationSyntax md when md is MethodDeclarationSyntax m && m.Identifier == token ||
									md is ConstructorDeclarationSyntax c && c.Identifier == token ||
									md is DestructorDeclarationSyntax d && d.Identifier == token ||
									md is OperatorDeclarationSyntax o && o.OperatorToken == token ||
									md is ConversionOperatorDeclarationSyntax co && co.ImplicitOrExplicitKeyword == token => true,
								BasePropertyDeclarationSyntax pd when pd is PropertyDeclarationSyntax p && p.Identifier == token ||
									pd is EventDeclarationSyntax e && e.Identifier == token ||
									pd is IndexerDeclarationSyntax => true,
								EventFieldDeclarationSyntax => false,
								EnumMemberDeclarationSyntax em when em.Identifier == token => true,
								VariableDeclaratorSyntax vd when vd.Identifier == token && vd.Parent is VariableDeclarationSyntax decl &&
									decl.Parent is BaseFieldDeclarationSyntax => true,
								LocalFunctionStatementSyntax lf when lf.Identifier == token => true,
								_ => false,
							};
							if (!isDefinition)
								continue;
							int line = FindLineIndex(doc.LineStarts, token.SpanStart);
							int col = token.SpanStart - doc.LineStarts[Math.Clamp(line, 0, doc.LineStarts.Length - 1)];
							result.Add((line, col));
						}
					}
				}
			}
		}
		catch
		{
			// fall through to lexical definitions
		}
		if (result.Count == 0)
		{
			var lines = documentText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
			var regex = new Regex(@"^\s*(?:(?:public|private|protected|internal|static|sealed|abstract|partial|readonly|virtual|override|async|extern|unsafe|new)\s+)*(?:class|struct|interface|enum|delegate|record|namespace)\s+([A-Za-z_][A-Za-z0-9_]*)|^\s*(?:(?:public|private|protected|internal|static|virtual|override|async|new|sealed|extern|unsafe|partial)\s+)+[A-Za-z_][\w<>,\.\?\[\]\s]*\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.CultureInvariant);
			for (int i = 0; i < lines.Length; i++)
			{
				var match = regex.Match(lines[i]);
				if (!match.Success)
					continue;
				var group = match.Groups[1].Success ? match.Groups[1] : match.Groups[2];
				result.Add((i, Math.Max(0, group.Index)));
			}
		}
		return result;
	}

	private static IReadOnlyList<(int Line, int Column, int Length)> FindLexicalWordOccurrences(
		string documentText, int lineIndex, int columnIndex)
	{
		var lines = documentText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		if (lineIndex < 0 || lineIndex >= lines.Length)
			return Array.Empty<(int, int, int)>();
		var line = lines[lineIndex];
		int col = Math.Clamp(columnIndex, 0, line.Length);
		int start = col;
		while (start > 0 && IsWordChar(line[start - 1]))
			start--;
		int end = col;
		while (end < line.Length && IsWordChar(line[end]))
			end++;
		if (end <= start)
			return Array.Empty<(int, int, int)>();
		var word = line[start..end];
		var result = new List<(int Line, int Column, int Length)>();
		for (int i = 0; i < lines.Length && result.Count < 4000; i++)
		{
			var text = lines[i];
			int search = 0;
			while (search < text.Length)
			{
				int idx = text.IndexOf(word, search, StringComparison.Ordinal);
				if (idx < 0)
					break;
				bool left = idx == 0 || !IsWordChar(text[idx - 1]);
				bool right = idx + word.Length >= text.Length || !IsWordChar(text[idx + word.Length]);
				if (left && right)
					result.Add((i, idx, word.Length));
				search = idx + Math.Max(1, word.Length);
			}
		}
		return result;
	}

	private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

	/// <summary>True when the position points at a followable non-definition reference (single-click follow).</summary>
	public bool IsReferencePosition(
		LoadedAssembly assembly,
		string documentText,
		int lineIndex,
		int columnIndex,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null)
	{
		try
		{
			if (assembly is null || string.IsNullOrEmpty(documentText))
				return false;
			if (LooksLikeIL(documentText))
			{
				var target = Resolve(assembly, null, documentText, lineIndex, columnIndex, otherLoadedAssemblies);
				return target is not null && !target.SameDocument;
			}
			if (LooksLikeVisualBasic(documentText))
			{
				var vbTarget = Resolve(assembly, null, documentText, lineIndex, columnIndex, otherLoadedAssemblies);
				return vbTarget is not null && !vbTarget.SameDocument;
			}
			var assemblies = BuildAssemblyList(assembly, otherLoadedAssemblies);
			var doc = GetSemanticDocument(assembly, documentText, assemblies);
			if (doc is null)
				return false;
			lock (doc.Gate)
			{
				int offset = LineColumnToOffset(doc.LineStarts, doc.Text, lineIndex, columnIndex);
				var root = doc.Tree.GetRoot();
				var token = FindSemanticToken(root, offset, doc.Text.Length);
				if (!token.IsKind(SyntaxKind.IdentifierToken))
					return false;
				if (token.Parent switch
				{
					VariableDeclaratorSyntax vd => vd.Identifier == token,
					ParameterSyntax pa => pa.Identifier == token,
					MethodDeclarationSyntax md => md.Identifier == token,
					ConstructorDeclarationSyntax cd => cd.Identifier == token,
					DestructorDeclarationSyntax dd => dd.Identifier == token,
					PropertyDeclarationSyntax pd => pd.Identifier == token,
					EventDeclarationSyntax ed => ed.Identifier == token,
					BaseTypeDeclarationSyntax td => td.Identifier == token,
					DelegateDeclarationSyntax del => del.Identifier == token,
					EnumMemberDeclarationSyntax em => em.Identifier == token,
					LocalFunctionStatementSyntax lf => lf.Identifier == token,
					TypeParameterSyntax tp => tp.Identifier == token,
					SingleVariableDesignationSyntax sv => sv.Identifier == token,
					ForEachStatementSyntax fe => fe.Identifier == token,
					CatchDeclarationSyntax catchDecl => catchDecl.Identifier == token,
					_ => false,
				})
					return false;
				if (TryGetDeclaredSymbol(doc.Model, token) is not null)
					return false;
				var node = token.Parent;
				if (node is null)
					return false;
				SyntaxNode candidate = node;
				if (node is SimpleNameSyntax name)
				{
					if (name.Parent is MemberAccessExpressionSyntax ma && ma.Name == name)
						candidate = ma;
					else if (name.Parent is MemberBindingExpressionSyntax mb && mb.Name == name)
						candidate = mb;
				}
				var symbol = NormalizeSemanticSymbol(GetBestSymbol(doc.Model, candidate) ?? GetBestSymbol(doc.Model, node));
				if (symbol is null)
					return false;
				if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ITypeParameterSymbol or ILabelSymbol)
					return false;
				if (symbol is IMethodSymbol lm && lm.MethodKind is MethodKind.LocalFunction or MethodKind.AnonymousFunction)
					return false;
				return true;
			}
		}
		catch
		{
			return false;
		}
	}

	// ---------------------------------------------------------------------
	// IL document navigation
	// ---------------------------------------------------------------------

	private static bool LooksLikeIL(string text)
	{
		if (string.IsNullOrEmpty(text))
			return false;
		if (text.Contains("IL_0000:", StringComparison.Ordinal) ||
			text.Contains(".method ", StringComparison.Ordinal) && text.Contains("cil managed", StringComparison.Ordinal) ||
			text.Contains(".assembly extern", StringComparison.Ordinal))
			return true;
		var lines = text.Split('\n');
		int hits = 0;
		foreach (var line in lines)
		{
			var trimmed = line.TrimStart();
			if (trimmed.StartsWith(".method", StringComparison.Ordinal) ||
				trimmed.StartsWith(".class", StringComparison.Ordinal) ||
				trimmed.StartsWith("IL_", StringComparison.Ordinal))
				hits++;
			if (hits >= 2)
				return true;
		}
		return false;
	}

	private SymbolNavigationTarget? TryResolveIL(
		LoadedAssembly documentAssembly,
		AssemblyTreeNode? contextNode,
		string documentText,
		string[] rawLines,
		int lineIndex,
		int columnIndex,
		string clickedName,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		var line = rawLines[lineIndex];
		int col = Math.Clamp(columnIndex, 0, line.Length);

		// 1. Token comments (// Token: 0x06000001) on this line or an immediately preceding comment line.
		foreach (var candidateLine in new[] { line, lineIndex > 0 ? rawLines[lineIndex - 1] : "" })
		{
			var match = Regex.Match(candidateLine, @"Token:\s*0x([0-9A-Fa-f]{8})", RegexOptions.CultureInvariant);
			if (match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
			{
				var byToken = TryResolveMetadataToken(documentAssembly, parsed, assemblies, clickedName);
				if (byToken is not null)
					return byToken;
			}
			// Bare metadata token literal at the caret (0x06000001 or 06000001).
			foreach (Match tm in Regex.Matches(candidateLine, @"\b0x([0-9A-Fa-f]{8})\b", RegexOptions.CultureInvariant))
			{
				if (col >= tm.Index && col <= tm.Index + tm.Length &&
					int.TryParse(tm.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int tokenValue))
				{
					var byLiteral = TryResolveMetadataToken(documentAssembly, tokenValue, assemblies, clickedName);
					if (byLiteral is not null)
						return byLiteral;
				}
			}
		}

		var instructionText = StripILComment(line);
		// 2. Member reference operand: [Assembly]Namespace.Type::Member(...)
		int scopeIndex = instructionText.IndexOf("::", StringComparison.Ordinal);
		if (scopeIndex > 0)
		{
			string typePart = ExtractTypeBeforeScope(instructionText, scopeIndex);
			string memberPart = ExtractIdentifierAfter(instructionText, scopeIndex + 2);
			var resolvedType = ResolveILTypeName(typePart, documentAssembly, assemblies);
			if (resolvedType is not null)
			{
				if (string.Equals(clickedName, "ctor", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(clickedName, ".ctor", StringComparison.OrdinalIgnoreCase) ||
					memberPart is ".ctor" or ".cctor")
				{
					if (!string.IsNullOrEmpty(memberPart) && memberPart.StartsWith(".c", StringComparison.Ordinal))
					{
						var ctor = FindMemberInSingleType(resolvedType.Value, memberPart);
						if (ctor is not null)
							return ToTarget(ctor.Value);
					}
					var typeNode = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type);
					if (typeNode is not null)
						return new SymbolNavigationTarget(resolvedType.Value.Assembly, typeNode, false, 0, 0, typeNode.DisplayName,
							unchecked((int)resolvedType.Value.Type.MDToken.Raw));
				}
				var memberName = string.IsNullOrEmpty(memberPart) ? clickedName : memberPart;
				var match = FindMemberInHierarchy(resolvedType.Value, memberName, assemblies, baseFirst: false);
				if (match is not null)
					return ToTarget(match.Value);
				// Accessor syntaxes: get_Name / set_Name / add_/remove_
				var accessorMatch = FindPropertyOrEventAccessorTarget(resolvedType.Value, memberName);
				if (accessorMatch is not null)
					return accessorMatch;
			}
		}

		// 3. Type operand / type reference in the instruction or nearby token.
		var operandWord = ExtractIdentifierAt(instructionText, col);
		var query = !string.IsNullOrEmpty(operandWord) ? operandWord : clickedName;
		var type = ResolveILTypeName(query, documentAssembly, assemblies);
		if (type is not null)
		{
			var node = FindTypeNode(type.Value.Assembly, type.Value.Type);
			if (node is not null)
				return new SymbolNavigationTarget(type.Value.Assembly, node, false, 0, 0, node.DisplayName,
					unchecked((int)type.Value.Type.MDToken.Raw));
		}

		// 4. Try member name unique lookup in loaded assemblies.
		var unique = FindUniqueMember(clickedName, documentAssembly, assemblies);
		if (unique is not null)
			return unique;

		// 5. Assembly reference [Name] -> loaded assembly root.
		if (line.Contains('[', StringComparison.Ordinal) && col >= 0)
		{
			var asmMatch = Regex.Match(line, @"\[([A-Za-z_][\w\.\-]*)\]", RegexOptions.CultureInvariant);
			if (asmMatch.Success)
			{
				var asmName = asmMatch.Groups[1].Value.Split(',')[0].Trim();
				var asm = assemblies.FirstOrDefault(a => string.Equals(a.Assembly?.Name?.String, asmName, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(a.Name, asmName, StringComparison.OrdinalIgnoreCase));
				if (asm is not null)
					return new SymbolNavigationTarget(asm, asm.Tree, false, 0, 0, asm.DisplayName);
			}
		}
		return null;
	}

	private static SymbolNavigationTarget? TryResolveMetadataToken(
		LoadedAssembly documentAssembly, int token, IReadOnlyList<LoadedAssembly> assemblies, string? fallbackName)
	{
		if (token == 0)
			return null;
		try
		{
			var resolved = documentAssembly.Module.ResolveToken(token);
			switch (resolved)
			{
				case TypeDef td:
				{
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, td.Module)) ?? documentAssembly;
					return TryTargetFromToken(owner, unchecked((int)td.MDToken.Raw), fallbackName);
				}
				case MethodDef md:
				{
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, md.Module)) ?? documentAssembly;
					return TryTargetFromToken(owner, unchecked((int)md.MDToken.Raw), fallbackName);
				}
				case FieldDef fd:
				{
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, fd.Module)) ?? documentAssembly;
					return TryTargetFromToken(owner, unchecked((int)fd.MDToken.Raw), fallbackName);
				}
				case PropertyDef pd:
				{
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, pd.Module)) ?? documentAssembly;
					return TryTargetFromToken(owner, unchecked((int)pd.MDToken.Raw), fallbackName);
				}
				case EventDef ed:
				{
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, ed.Module)) ?? documentAssembly;
					return TryTargetFromToken(owner, unchecked((int)ed.MDToken.Raw), fallbackName);
				}
				case MemberRef memberRef:
				{
					var declaring = memberRef.DeclaringType;
					var resolvedType = ResolveTypeRef(declaring, documentAssembly, assemblies);
					if (resolvedType is not null)
					{
						var name = memberRef.Name?.String ?? fallbackName ?? "";
						var match = FindMemberInHierarchy(resolvedType.Value, name, assemblies, baseFirst: false);
						if (match is not null)
							return ToTarget(match.Value);
						var accessor = FindPropertyOrEventAccessorTarget(resolvedType.Value, name);
						if (accessor is not null)
							return accessor;
						var typeNode = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type);
						if (typeNode is not null)
							return new SymbolNavigationTarget(resolvedType.Value.Assembly, typeNode, false, 0, 0, typeNode.DisplayName,
								unchecked((int)resolvedType.Value.Type.MDToken.Raw));
					}
					break;
				}
				case TypeRef typeRef:
				{
					var resolvedType = ResolveTypeRef(typeRef, documentAssembly, assemblies);
					if (resolvedType is not null)
					{
						var node = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type);
						if (node is not null)
							return new SymbolNavigationTarget(resolvedType.Value.Assembly, node, false, 0, 0, node.DisplayName,
								unchecked((int)resolvedType.Value.Type.MDToken.Raw));
					}
					break;
				}
				case TypeSpec typeSpec when typeSpec.TypeSig is GenericInstSig generic:
				{
					var genericDef = generic.GenericType?.TypeDefOrRef;
					if (genericDef is not null)
					{
						var resolvedType = ResolveTypeRef(genericDef, documentAssembly, assemblies);
						if (resolvedType is not null)
						{
							var node = FindTypeNode(resolvedType.Value.Assembly, resolvedType.Value.Type);
							if (node is not null)
								return new SymbolNavigationTarget(resolvedType.Value.Assembly, node, false, 0, 0, node.DisplayName,
									unchecked((int)resolvedType.Value.Type.MDToken.Raw));
						}
					}
					break;
				}
			}
			var fallbackNode = FindNodeByToken(documentAssembly, token);
			if (fallbackNode is not null)
				return new SymbolNavigationTarget(documentAssembly, fallbackNode, false, 0, 0, fallbackNode.DisplayName, TokenToken(fallbackNode, token));
		}
		catch
		{
			// ignore malformed tokens
		}
		return null;

		static int TokenToken(AssemblyTreeNode node, int token) => token != 0 ? token : node.Token;
	}

	private static SymbolNavigationTarget? FindPropertyOrEventAccessorTarget(ResolvedType type, string memberName)
	{
		try
		{
			foreach (var property in type.Type.Properties)
			{
				if (string.Equals(property.GetMethod?.Name?.String, memberName, StringComparison.Ordinal) ||
					string.Equals(property.SetMethod?.Name?.String, memberName, StringComparison.Ordinal))
				{
					var node = FindNodeByToken(type.Assembly, unchecked((int)property.MDToken.Raw));
					if (node is not null)
						return new SymbolNavigationTarget(type.Assembly, node, false, 0, 0, node.DisplayName,
							unchecked((int)property.MDToken.Raw));
				}
			}
			foreach (var evt in type.Type.Events)
			{
				if (string.Equals(evt.AddMethod?.Name?.String, memberName, StringComparison.Ordinal) ||
					string.Equals(evt.RemoveMethod?.Name?.String, memberName, StringComparison.Ordinal) ||
					string.Equals(evt.InvokeMethod?.Name?.String, memberName, StringComparison.Ordinal))
				{
					var node = FindNodeByToken(type.Assembly, unchecked((int)evt.MDToken.Raw));
					if (node is not null)
						return new SymbolNavigationTarget(type.Assembly, node, false, 0, 0, node.DisplayName,
							unchecked((int)evt.MDToken.Raw));
				}
			}
		}
		catch
		{
			// ignore malformed metadata
		}
		return null;
	}

	private static string StripILComment(string line)
	{
		int inString = 0;
		for (int i = 0; i < line.Length; i++)
		{
			if (line[i] == '"')
				inString ^= 1;
			if (inString == 0 && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
				return line[..i];
		}
		return line;
	}

	private static string ExtractTypeBeforeScope(string text, int scopeIndex)
	{
		int start = scopeIndex - 1;
		while (start >= 0)
		{
			char c = text[start];
			if (char.IsLetterOrDigit(c) || c is '_' or '.' or '+' or '/' or '<' or '>' or ',' or ' ' or '`' or '[' or ']')
			{
				// Stop at the instruction operand boundary (a run of spaces separates opcode from type).
				if (c == ' ')
				{
					int probe = start - 1;
					while (probe >= 0 && text[probe] == ' ')
						probe--;
					if (probe >= 0 && (char.IsLetterOrDigit(text[probe]) || text[probe] is ']' or '>' or ')' or '`'))
					{
						// Part of "instance void [Asm]Type::"; keep scanning for '['...']' groups.
						start--;
						continue;
					}
					break;
				}
				start--;
			}
			else
				break;
		}
		var raw = text[(start + 1)..scopeIndex].Trim();
		// Remove generic argument list.
		int lt = raw.IndexOf('<');
		if (lt > 0)
			raw = raw[..lt];
		// Handle array/pointer decorations.
		raw = raw.TrimEnd('[', ']').TrimEnd('*');
		return raw;
	}

	private static string ExtractIdentifierAfter(string text, int start)
	{
		while (start < text.Length && char.IsWhiteSpace(text[start]))
			start++;
		int i = start;
		while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '`' or '<' or '>' or ','))
			i++;
		var token = text[start..i];
		int lt = token.IndexOf('<');
		if (lt > 0)
			token = token[..lt];
		int paren = token.IndexOf('(');
		if (paren > 0)
			token = token[..paren];
		return token;
	}

	private static string ExtractIdentifierAt(string text, int column)
	{
		if (string.IsNullOrEmpty(text))
			return "";
		int col = Math.Clamp(column, 0, text.Length);
		int start = col;
		while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '.' or '`' or '[' or ']'))
			start--;
		int end = col;
		while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.' or '`' or '[' or ']'))
			end++;
		return text[start..end].Trim('[', ']');
	}

	private static ResolvedType? ResolveILTypeName(string raw, LoadedAssembly documentAssembly, IReadOnlyList<LoadedAssembly> assemblies)
	{
		if (string.IsNullOrWhiteSpace(raw))
			return null;
		var query = raw.Trim();
		int closeBracket = query.LastIndexOf(']');
		if (closeBracket >= 0 && closeBracket + 1 < query.Length)
			query = query[(closeBracket + 1)..];
		query = query.Trim('[', ']');
		if (query.Length == 0)
			return null;
		var direct = TryResolveTypeName(query, assemblies);
		if (direct is not null)
			return direct;
		// Normalize nested type separators and generic suffixes.
		int lt = query.IndexOf('<');
		if (lt > 0)
			query = query[..lt];
		int slash = query.IndexOf('/');
		if (slash > 0)
			query = query[(slash + 1)..];
		if (query.StartsWith("System.", StringComparison.Ordinal) || query.StartsWith("Microsoft.", StringComparison.Ordinal))
			return TryResolveTypeName(query, assemblies);
		return TryResolveTypeName(query.Replace('/', '+'), assemblies)
			?? TryResolveTypeName(query.Replace('/', '.'), assemblies);
	}

	// ---------------------------------------------------------------------
	// Visual Basic heuristic navigation
	// ---------------------------------------------------------------------

	private static bool LooksLikeVisualBasic(string text)
	{
		if (string.IsNullOrEmpty(text))
			return false;
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		foreach (var raw in lines)
		{
			var trimmed = raw.TrimStart();
			if (trimmed.Length == 0 || trimmed.StartsWith("'", StringComparison.Ordinal))
				continue;
			if (trimmed.StartsWith("Imports ", StringComparison.Ordinal) ||
				trimmed.StartsWith("End Sub", StringComparison.Ordinal) ||
				trimmed.StartsWith("End Function", StringComparison.Ordinal) ||
				trimmed.StartsWith("End Class", StringComparison.Ordinal) ||
				trimmed.StartsWith("Dim ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Sub ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Function ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Private Sub ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Public Sub ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Private Function ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Public Function ", StringComparison.Ordinal) ||
				trimmed.Contains(" As ", StringComparison.Ordinal) && trimmed.StartsWith("Private ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Module ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Structure ", StringComparison.Ordinal) ||
				trimmed.StartsWith("End Module", StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	private SymbolNavigationTarget? TryResolveVisualBasic(
		LoadedAssembly documentAssembly,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string documentText,
		string[] rawLines,
		int lineIndex,
		int columnIndex,
		string clickedName,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		var line = rawLines[lineIndex];
		int col = Math.Clamp(columnIndex, 0, line.Length);
		var chain = ExtractVbChain(line, col);
		if (chain.Count == 0)
			chain.Add(clickedName);
		string name = chain[^1];
		if (string.IsNullOrEmpty(name))
			return null;

		// Declaration at caret: local/parameter/field/method/type declaration in this document.
		var declaration = TryResolveVbDeclaration(documentAssembly, contextAssembly, contextNode, contextType,
			documentText, rawLines, lineIndex, col, name, assemblies);
		if (declaration is not null)
			return declaration;

		ResolvedType? receiver = null;
		if (chain.Count > 1)
		{
			var first = chain[0];
			if (string.Equals(first, "Me", StringComparison.OrdinalIgnoreCase) || string.Equals(first, "MyClass", StringComparison.OrdinalIgnoreCase))
			{
				if (contextType is not null)
					receiver = new ResolvedType(contextAssembly, contextType);
			}
			else if (string.Equals(first, "MyBase", StringComparison.OrdinalIgnoreCase))
			{
				if (contextType?.BaseType is { } baseRef)
					receiver = ResolveTypeRef(baseRef, contextAssembly, assemblies);
			}
			else
			{
				receiver = ResolveVbReceiverType(first, contextAssembly, contextType, documentText, rawLines, lineIndex, col, assemblies);
			}
			for (int i = 1; i < chain.Count - 1 && receiver is not null; i++)
			{
				var matchMid = FindMemberInHierarchy(receiver.Value, chain[i], assemblies, baseFirst: false);
				if (matchMid is null)
				{
					receiver = null;
					break;
				}
				receiver = ResolveMemberType(matchMid.Value.Metadata, assemblies);
			}
			if (receiver is not null)
			{
				var match = FindMemberInHierarchy(receiver.Value, name, assemblies, baseFirst: false);
				if (match is not null)
					return ToTarget(match.Value);
			}
		}

		// Local/parameter declarations anywhere in the document (same-document target).
		var vbLocal = FindVbLocalDeclaration(documentText, rawLines, name);
		if (vbLocal is not null)
			return new SymbolNavigationTarget(documentAssembly, null, SameDocument: true,
				CaretLine: vbLocal.Value.Line + 1, CaretColumn: vbLocal.Value.Column + 1, DisplayName: name);

		// Context type members.
		if (contextType is not null)
		{
			var contextTypeOwner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, contextType.Module)) ?? contextAssembly;
			var match = FindMemberInHierarchy(new ResolvedType(contextTypeOwner, contextType), name, assemblies, baseFirst: false);
			if (match is not null)
				return ToTarget(match.Value);
		}

		// Type name.
		var type = TryResolveTypeName(name, assemblies);
		if (type is not null)
		{
			var node = FindTypeNode(type.Value.Assembly, type.Value.Type);
			if (node is not null)
				return new SymbolNavigationTarget(type.Value.Assembly, node, false, 0, 0, node.DisplayName,
					unchecked((int)type.Value.Type.MDToken.Raw));
		}

		// Member declarations inside this document (VB source converted from the assembly type).
		var vbMember = TryFindVbDeclaredMember(documentAssembly, rawLines, name, assemblies);
		if (vbMember is not null)
			return vbMember;

		return FindUniqueMember(name, documentAssembly, assemblies);
	}

	private static List<string> ExtractVbChain(string line, int column)
	{
		var result = new List<string>();
		int end = Math.Clamp(column, 0, line.Length);
		int pos = end;
		// Determine word at/just before caret.
		if (pos > 0 && (pos >= line.Length || !IsWordChar(line[pos])))
		{
			while (pos > 0 && char.IsWhiteSpace(line[pos - 1]))
				pos--;
			if (pos > 0 && IsWordChar(line[pos - 1]))
			{
				// walk to the start of the word
				while (pos > 0 && IsWordChar(line[pos - 1]))
					pos--;
			}
		}
		else
		{
			while (pos > 0 && IsWordChar(line[pos - 1]))
				pos--;
		}
		while (pos < line.Length && IsWordChar(line[pos]))
		{
			int start = pos;
			while (pos < line.Length && IsWordChar(line[pos]))
				pos++;
			result.Insert(0, line[start..pos]);
			int probe = pos;
			while (probe < line.Length && char.IsWhiteSpace(line[probe]))
				probe++;
			if (probe < line.Length && line[probe] == '.')
			{
				probe++;
				while (probe < line.Length && char.IsWhiteSpace(line[probe]))
					probe++;
				pos = probe;
			}
			else
				break;
		}
		return result;
	}

	private SymbolNavigationTarget? TryResolveVbDeclaration(
		LoadedAssembly documentAssembly,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string documentText,
		string[] rawLines,
		int lineIndex,
		int col,
		string name,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		var line = rawLines[lineIndex];
		if (!line.Contains(name, StringComparison.Ordinal))
			return null;
		// Type/namespace declaration in document.
		var typeMatch = Regex.Match(line, @"^\s*(?:(?:Public|Private|Protected|Friend|NotInheritable|MustInherit|Partial|Shadows)\s+)*(Class|Structure|Interface|Module|Enum|Delegate)\s+(" + Regex.Escape(name) + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		if (typeMatch.Success)
		{
			var type = TryResolveTypeName(name, assemblies);
			if (type is not null)
			{
				var node = FindTypeNode(type.Value.Assembly, type.Value.Type);
				if (node is not null)
					return new SymbolNavigationTarget(type.Value.Assembly, node, false, 0, 0, node.DisplayName,
						unchecked((int)type.Value.Type.MDToken.Raw));
			}
		}
		// Member/field/property/method declaration in a converted type document -> resolve context type member.
		var memberDecl = Regex.Match(line, @"^\s*(?:(?:Public|Private|Protected|Friend|Shared|Shadows|Overrides|Overridable|Static|ReadOnly|Const|Async|Iterator)\s+)*(?:(Sub|Function|Property|Event|Delegate)\s+(" + Regex.Escape(name) + @")\b|(?:Dim|Const)\s+(" + Regex.Escape(name) + @")\b|(?<mods>(?:Public|Private|Protected|Friend|Shared|ReadOnly)\s+)+(" + Regex.Escape(name) + @")\s+As\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		if (memberDecl.Success && contextType is not null)
		{
			var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, contextType.Module)) ?? contextAssembly;
			var match = FindMemberInHierarchy(new ResolvedType(owner, contextType), name, assemblies, baseFirst: false);
			if (match is not null)
				return ToTarget(match.Value);
		}
		return null;
	}

	private static (int Line, int Column)? FindVbLocalDeclaration(string documentText, string[] lines, string name)
	{
		var escaped = Regex.Escape(name);
		var dimRegex = new Regex(@"\b(?:Dim|Static)\s+(?:As\s+\w+\s+)?(" + escaped + @")\b|\b(Dim|Const)\s+(" + escaped + @")\s+As\b|\b(?:ByVal|ByRef|Optional|ParamArray)?\s*(" + escaped + @")\s+As\s+[A-Za-z_][\w\.\(\)\[\]<>, ]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		for (int i = 0; i < lines.Length; i++)
		{
			var line = lines[i];
			if (line.TrimStart().StartsWith("'", StringComparison.Ordinal))
				continue;
			// Dim x As Type / Const x As Type
			var m = Regex.Match(line, @"\b(?:Dim|Const|Static)\s+" + escaped + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			if (m.Success)
				return (i, Math.Max(0, line.IndexOf(name, StringComparison.OrdinalIgnoreCase)));
			// Parameter declaration: name As Type inside Sub/Function signature.
			if (line.Contains(name, StringComparison.OrdinalIgnoreCase) &&
				Regex.IsMatch(line, @"\b(?:Sub|Function|Operator|Property)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
			{
				var p = Regex.Match(line, @"\b" + escaped + @"\s+As\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
				if (p.Success)
					return (i, p.Index);
			}
			// For loop variable: For x As Integer = ...
			var f = Regex.Match(line, @"\bFor\s+(?:Each\s+)?" + escaped + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			if (f.Success)
				return (i, f.Index + f.Length - name.Length);
		}
		return null;
	}

	private static SymbolNavigationTarget? TryFindVbDeclaredMember(
		LoadedAssembly documentAssembly, string[] lines, string name, IReadOnlyList<LoadedAssembly> assemblies)
	{
		var escaped = Regex.Escape(name);
		var regex = new Regex(@"^\s*(?:(?:Public|Private|Protected|Friend|Shared|Overrides|Overridable|Shadows|Async|Iterator|Partial)\s+)*(Sub|Function|Property|Event)\s+(" + escaped + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		for (int i = 0; i < lines.Length; i++)
		{
			var m = regex.Match(lines[i]);
			if (m.Success)
			{
				// Find the member in the loaded assemblies (usually the document's type was already
				// checked; this handles VB source documents without a known context type).
				var unique = FindUniqueMemberForType(documentAssembly, name, assemblies);
				if (unique is not null)
					return unique;
			}
		}
		return null;
	}

	private static SymbolNavigationTarget? FindUniqueMemberForType(LoadedAssembly documentAssembly, string name, IReadOnlyList<LoadedAssembly> assemblies)
	{
		foreach (var asm in assemblies)
		{
			try
			{
				var matches = CollectMembersInAssembly(asm, name);
				var picked = PickUniqueMember(matches);
				if (picked is not null)
					return ToTarget(picked.Value);
			}
			catch
			{
				// ignore
			}
		}
		return null;
	}

	private ResolvedType? ResolveVbReceiverType(
		string receiverName,
		LoadedAssembly contextAssembly,
		TypeDef? contextType,
		string documentText,
		string[] rawLines,
		int lineIndex,
		int columnIndex,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		// Field/member in context type.
		if (contextType is not null)
		{
			var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, contextType.Module)) ?? contextAssembly;
			var match = FindMemberInHierarchy(new ResolvedType(owner, contextType), receiverName, assemblies, baseFirst: false);
			if (match is not null)
				return ResolveMemberType(match.Value.Metadata, assemblies);
		}
		// Local/parameter declaration in the document: Dim name As Type / name As Type / For name As Type.
		var escaped = Regex.Escape(receiverName);
		var declRegex = new Regex(@"(?:\b(?:Dim|Static|Const)\s+(?:\w+\s+As\s+\w+\s*=\s*)?)?" + escaped + @"\s+As\s+(?:New\s+)?([A-Za-z_][\w\.\+]*(?:\([^)]*\))?)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
		foreach (var line in rawLines)
		{
			if (line.TrimStart().StartsWith("'", StringComparison.Ordinal))
				continue;
			if (!line.Contains(receiverName, StringComparison.OrdinalIgnoreCase))
				continue;
			var m = declRegex.Match(line);
			if (!m.Success)
				continue;
			var typeName = m.Groups[1].Value;
			// Ignore "As New Type(...)" trailing constructor arguments.
			var resolved = TryResolveTypeName(typeName, assemblies);
			if (resolved is not null)
				return resolved;
		}
		// Type name (static access).
		var type = TryResolveTypeName(receiverName, assemblies);
		if (type is not null)
			return type;
		return null;
	}
}
