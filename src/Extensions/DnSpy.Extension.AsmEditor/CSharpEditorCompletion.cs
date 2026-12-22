using System.Collections.Concurrent;
using System.Text;
using System.Xml.Linq;
using DnSpy.Core;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.Extension.AsmEditor;

public sealed partial class CSharpEditorService
{
	private static readonly ConcurrentDictionary<
		(string CompilationAssemblyName, byte[] TargetBytes, string TargetAssemblyName, string? EditedTopTypeFullName, byte[]? StrongNameKey, string ExtraRefs),
		IReadOnlyList<MetadataReference>> CompletionReferenceCache = new();

	private static readonly Lazy<IReadOnlyList<string>> CompletionKeywords = new(() =>
	{
		var keywords = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var kind in SyntaxFacts.GetReservedKeywordKinds())
		{
			var text = SyntaxFacts.GetText(kind);
			if (!string.IsNullOrEmpty(text))
				keywords.Add(text);
		}
		foreach (var kind in SyntaxFacts.GetContextualKeywordKinds())
		{
			var text = SyntaxFacts.GetText(kind);
			if (!string.IsNullOrEmpty(text))
				keywords.Add(text);
		}
		return keywords.ToList();
	}, LazyThreadSafetyMode.ExecutionAndPublication);

	private static readonly SymbolDisplayFormat CompletionParameterTypeFormat = new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
			SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

	private static readonly SymbolDisplayFormat CompletionFullTypeNameFormat = new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

	private static readonly SymbolDisplayFormat CompletionSignatureTypeFormat = new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
			SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

	internal sealed record IntellisenseCompilation(
		CSharpCompilation Compilation,
		SyntaxTree MainTree,
		SemanticModel SemanticModel,
		string Text,
		int CaretOffset);

	/// <summary>
	/// Returns Roslyn IntelliSense completion items at the 1-based caret line/column of
	/// <c>documents[0].Text</c>. Additional visible documents and the hidden context document
	/// (<c>main.g.cs</c>) are compiled into the same compilation; extra assembly references from
	/// <see cref="CSharpCompileOptions.AdditionalReferencePaths"/> are included.
	/// </summary>
	public async Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(
		LoadedAssembly assembly,
		int typeToken,
		IReadOnlyList<CSharpSourceDocument> documents,
		int line,
		int column,
		CancellationToken cancellationToken = default,
		CSharpCompileOptions? options = null)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();
		var effectiveOptions = options ?? DefaultCompileOptions ?? CSharpCompileOptions.Default;
		try
		{
			if (assembly is null || documents is null || documents.Count == 0)
				return Array.Empty<CSharpCompletionItem>();
			var document = documents[0];
			if (document is null || string.IsNullOrWhiteSpace(document.Text))
				return Array.Empty<CSharpCompletionItem>();

			var text = document.Text;
			var caret = ComputeCaretOffset(text, line, column);
			var prefix = AnalyzeCompletionPrefix(text, caret);
			var isMemberAccess = TryGetMemberAccessOperator(text, prefix.Start, out var operatorStart, out var operatorEnd);
			if (!isMemberAccess && TryGetIncompleteMemberAccessOperator(text, caret, out operatorStart, out operatorEnd))
				isMemberAccess = true;

			var context = CreateIntellisenseCompilation(assembly, typeToken, documents, effectiveOptions, line, column, cancellationToken);
			if (context is null)
				return Array.Empty<CSharpCompletionItem>();
			var semanticModel = context.SemanticModel;
			var tree = context.MainTree;
			var lookupPosition = Math.Clamp(caret, 0, tree.Length);
			var items = new List<CSharpCompletionItem>();
			var seen = new HashSet<string>(StringComparer.Ordinal);

			if (isMemberAccess)
			{
				var root = tree.GetRoot(cancellationToken);
				var receiver = TryFindMemberAccessReceiver(root, operatorEnd, text.Length, cancellationToken) ??
					TryFindReceiverBeforeOperator(root, operatorStart);
				if (receiver is not null)
				{
					var resolution = ResolveReceiver(semanticModel, receiver, cancellationToken);
					if (resolution is not null)
					{
						IEnumerable<ISymbol> symbols;
						if (resolution.Container is INamespaceSymbol namespaceSymbol)
						{
							symbols = semanticModel.LookupSymbols(lookupPosition, namespaceSymbol, name: null, includeReducedExtensionMethods: false);
						}
						else
						{
							symbols = semanticModel.LookupSymbols(lookupPosition, resolution.Container, name: null, includeReducedExtensionMethods: true);
							if (resolution.IsStaticAccess)
							{
								symbols = symbols.Where(s => IsStaticAccessMember(s));
							}
							else
							{
								symbols = symbols.Where(s => IsInstanceAccessMember(s));
							}
						}
						AddSymbolCompletionItems(items, seen, symbols, prefix.Name, prefix.Start, prefix.Length);
					}
				}
			}
			else
			{
				var symbols = semanticModel.LookupSymbols(lookupPosition, name: null);
				AddSymbolCompletionItems(items, seen, symbols, prefix.Name, prefix.Start, prefix.Length);
				AddKeywordCompletionItems(items, seen, prefix.Name, prefix.Start, prefix.Length);
			}

			cancellationToken.ThrowIfCancellationRequested();

			var manualItems = items
				.OrderBy(i => i.DisplayText, StringComparer.OrdinalIgnoreCase)
				.ThenBy(i => i.DisplayText, StringComparer.Ordinal)
				.ThenBy(i => i.InsertionText, StringComparer.OrdinalIgnoreCase)
				.ThenBy(i => i.InsertionText, StringComparer.Ordinal)
				.ThenBy(i => i.Kind, StringComparer.Ordinal)
				.ToList();

			// Host the real Roslyn CompletionService on top of the same compilation snapshot.
			// Items only Roslyn knows about (override templates, snippets, using/directive,
			// attributes, object initializer/named-argument lists, preprocessor) are merged in
			// with their commit/Enter rules and computed text changes; the manual provider stays
			// authoritative for symbol items and acts as the fallback if the Roslyn host fails.
			IReadOnlyList<CSharpCompletionItem>? roslynItems = null;
			try
			{
				roslynItems = await TryGetRoslynCompletionItemsAsync(context, prefix, cancellationToken);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex) when (ex is not OutOfMemoryException)
			{
				roslynItems = null;
			}
			var merged = MergeRoslynCompletionItems(manualItems, roslynItems);
			return merged
				.OrderBy(i => i.DisplayText, StringComparer.OrdinalIgnoreCase)
				.ThenBy(i => i.DisplayText, StringComparer.Ordinal)
				.ThenBy(i => i.InsertionText, StringComparer.OrdinalIgnoreCase)
				.ThenBy(i => i.InsertionText, StringComparer.Ordinal)
				.ThenBy(i => i.Kind, StringComparer.Ordinal)
				.ToList();
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException)
		{
			return Array.Empty<CSharpCompletionItem>();
		}
	}

	/// <summary>Builds the shared compilation/semantic model used by completion, signature help and quick info.</summary>
	private IntellisenseCompilation? CreateIntellisenseCompilation(
		LoadedAssembly assembly,
		int typeToken,
		IReadOnlyList<CSharpSourceDocument> documents,
		CSharpCompileOptions effectiveOptions,
		int line,
		int column,
		CancellationToken cancellationToken)
	{
		if (assembly is null || documents is null || documents.Count == 0)
			return null;
		var document = documents[0];
		if (document is null)
			return null;
		var text = document.Text ?? "";
		var caret = ComputeCaretOffset(text, line, column);
		var parseOptions = CreateParseOptions(effectiveOptions);
		var fileName = string.IsNullOrWhiteSpace(document.FileName) ? DefaultSourceFileName : document.FileName;
		var mainTree = CSharpSyntaxTree.ParseText(
			text, parseOptions, path: fileName, encoding: Encoding.UTF8, cancellationToken: cancellationToken);
		var syntaxTrees = new List<SyntaxTree>(documents.Count * 2) { mainTree };
		for (var i = 0; i < documents.Count; i++)
		{
			var doc = documents[i];
			if (doc is null)
				continue;
			if (i > 0 && !string.IsNullOrWhiteSpace(doc.Text))
			{
				var extraName = string.IsNullOrWhiteSpace(doc.FileName) ? $"extra{i}.cs" : doc.FileName;
				syntaxTrees.Add(CSharpSyntaxTree.ParseText(
					doc.Text, parseOptions, path: extraName, encoding: Encoding.UTF8, cancellationToken: cancellationToken));
			}
			if (!string.IsNullOrWhiteSpace(doc.ContextText))
			{
				var contextFileName = string.IsNullOrWhiteSpace(doc.ContextFileName) ? "main.g.cs" : doc.ContextFileName;
				syntaxTrees.Add(CSharpSyntaxTree.ParseText(
					doc.ContextText, parseOptions, path: contextFileName, encoding: Encoding.UTF8, cancellationToken: cancellationToken));
			}
		}

		cancellationToken.ThrowIfCancellationRequested();

		var targetBytes = assembly.GetInMemoryModuleBytes() ?? ReadFileBytesUncachedOrCached(assembly.Path);
		var targetAssemblyName = GetTargetAssemblySimpleName(assembly, targetBytes);
		var strongNameKey = GetTemporaryAssemblyPublicKey(targetBytes);
		string? editedTopTypeFullName = null;
		if (typeToken != 0)
		{
			try
			{
				var editedType = ResolveType(assembly, typeToken, out _);
				while (editedType.DeclaringType is not null)
					editedType = editedType.DeclaringType;
				editedTopTypeFullName = string.IsNullOrEmpty(editedType.Namespace?.String)
					? editedType.Name?.String
					: editedType.Namespace!.String + "." + editedType.Name?.String;
			}
			catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
			{
				return null;
			}
		}

		var assemblyName = "DnSpyEdit_" + CreateStableAssemblyId(assembly.Path);
		var references = GetCompletionReferences(
			assembly, targetBytes, targetAssemblyName, compilationAssemblyName: assemblyName, strongNameKey,
			editedTopTypeFullName, effectiveOptions.AdditionalReferencePaths);
		var compilationOptions = CreateCompilationOptions(effectiveOptions, strongNameKey);
		cancellationToken.ThrowIfCancellationRequested();
		var compilation = CSharpCompilation.Create(assemblyName, syntaxTrees, references, compilationOptions);
		var semanticModel = compilation.GetSemanticModel(mainTree, ignoreAccessibility: false);
		return new IntellisenseCompilation(compilation, mainTree, semanticModel, text, caret);
	}

	private static IReadOnlyList<MetadataReference> GetCompletionReferences(
		LoadedAssembly assembly,
		byte[] targetBytes,
		string targetAssemblyName,
		string compilationAssemblyName,
		byte[]? strongNameKey,
		string? editedTopTypeFullName,
		IReadOnlyList<string>? additionalReferencePaths)
	{
		var extraKey = additionalReferencePaths is { Count: > 0 }
			? string.Join("\u0000", additionalReferencePaths)
			: "";
		var cacheKey = (compilationAssemblyName, targetBytes, targetAssemblyName, editedTopTypeFullName, strongNameKey, extraKey);
		if (CompletionReferenceCache.TryGetValue(cacheKey, out var cached))
			return cached;
		var references = CreateMetadataReferences(
			assembly,
			targetBytes,
			targetAssemblyName,
			compilationAssemblyName,
			strongNameKey,
			editedTopTypeFullName,
			additionalReferencePaths);
		if (CompletionReferenceCache.Count > 16)
			CompletionReferenceCache.Clear();
		CompletionReferenceCache[cacheKey] = references;
		return references;
	}

	private static bool IsStaticAccessMember(ISymbol symbol)
	{
		if (symbol is INamespaceSymbol or INamedTypeSymbol or IAliasSymbol)
			return true;
		if (symbol is IMethodSymbol method && (method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null))
			return false;
		return symbol.IsStatic;
	}

	private static bool IsInstanceAccessMember(ISymbol symbol)
	{
		if (symbol is INamespaceSymbol or INamedTypeSymbol)
			return false;
		if (symbol is IMethodSymbol method && (method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null))
			return true;
		if (symbol.IsStatic)
			return false;
		if (symbol is IFieldSymbol field && field.ContainingType?.TypeKind == TypeKind.Enum)
			return false;
		return symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol;
	}

	private readonly record struct CompletionPrefix(int Start, int Length, string Name);

	private static CompletionPrefix AnalyzeCompletionPrefix(string text, int caret)
	{
		var end = Math.Clamp(caret, 0, text.Length);
		var identStart = end;
		while (identStart > 0 && SyntaxFacts.IsIdentifierPartCharacter(text[identStart - 1]))
			identStart--;
		if (identStart < end && !SyntaxFacts.IsIdentifierStartCharacter(text[identStart]))
			return new CompletionPrefix(end, 0, "");

		var start = identStart;
		if (start > 0 && text[start - 1] == '@')
			start--;
		var name = text.Substring(identStart, end - identStart);
		return new CompletionPrefix(start, end - start, name);
	}

	private static bool TryGetMemberAccessOperator(string text, int prefixStart, out int operatorStart, out int operatorEnd)
	{
		operatorStart = -1;
		operatorEnd = -1;
		var i = prefixStart - 1;
		while (i >= 0 && char.IsWhiteSpace(text[i]))
			i--;
		if (i < 0)
			return false;
		if (text[i] == '.')
		{
			operatorEnd = i + 1;
			operatorStart = i > 0 && text[i - 1] == '?' ? i - 1 : i;
			return true;
		}
		if (text[i] == '>' && i > 0 && text[i - 1] == '-')
		{
			operatorEnd = i + 1;
			operatorStart = i - 1;
			return true;
		}
		return false;
	}

	private static bool TryGetIncompleteMemberAccessOperator(string text, int caret, out int operatorStart, out int operatorEnd)
	{
		operatorStart = -1;
		operatorEnd = -1;
		var i = Math.Clamp(caret, 0, text.Length) - 1;
		while (i >= 0 && char.IsWhiteSpace(text[i]))
			i--;
		if (i < 0)
			return false;
		if (text[i] == '.')
		{
			operatorEnd = i + 1;
			operatorStart = i > 0 && text[i - 1] == '?' ? i - 1 : i;
			return true;
		}
		if (text[i] == '>' && i > 0 && text[i - 1] == '-')
		{
			operatorEnd = i + 1;
			operatorStart = i - 1;
			return true;
		}
		return false;
	}

	private static int ComputeCaretOffset(string text, int line, int column)
	{
		var targetLine = Math.Max(1, line);
		var targetColumn = Math.Max(1, column);
		var currentLine = 1;
		var lineStart = 0;
		var i = 0;
		while (currentLine < targetLine && i < text.Length)
		{
			var c = text[i];
			if (c == '\r')
			{
				if (i + 1 < text.Length && text[i + 1] == '\n')
					i++;
				i++;
				currentLine++;
				lineStart = i;
			}
			else if (c == '\n')
			{
				i++;
				currentLine++;
				lineStart = i;
			}
			else
			{
				i++;
			}
		}
		var lineEnd = lineStart;
		while (lineEnd < text.Length && text[lineEnd] != '\r' && text[lineEnd] != '\n')
			lineEnd++;
		var offset = lineStart + Math.Min(targetColumn - 1, lineEnd - lineStart);
		return Math.Clamp(offset, 0, text.Length);
	}

	private static ExpressionSyntax? TryFindMemberAccessReceiver(
		SyntaxNode root,
		int operatorEnd,
		int textLength,
		CancellationToken cancellationToken)
	{
		if (operatorEnd <= 0 || textLength == 0)
			return null;
		var tokenPosition = Math.Clamp(operatorEnd - 1, 0, Math.Max(0, textLength - 1));
		var token = root.FindToken(tokenPosition);
		for (var node = token.Parent; node is not null; node = node.Parent)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (node is MemberAccessExpressionSyntax memberAccess &&
				memberAccess.OperatorToken.Span.End == operatorEnd)
			{
				return memberAccess.Expression;
			}
			if (node is MemberBindingExpressionSyntax memberBinding &&
				memberBinding.OperatorToken.Span.End == operatorEnd &&
				memberBinding.Parent is ConditionalAccessExpressionSyntax conditional &&
				conditional.OperatorToken.Span.End == memberBinding.OperatorToken.SpanStart)
			{
				return conditional.Expression;
			}
			if (node is ConditionalAccessExpressionSyntax conditionalAccess &&
				conditionalAccess.OperatorToken.Span.End == operatorEnd - 1)
			{
				return conditionalAccess.Expression;
			}
		}
		return null;
	}

	private static ExpressionSyntax? TryFindReceiverBeforeOperator(SyntaxNode root, int operatorStart)
	{
		if (operatorStart <= 0)
			return null;
		var token = root.FindToken(Math.Clamp(operatorStart - 1, 0, Math.Max(0, root.FullSpan.End)));
		ExpressionSyntax? best = null;
		for (var node = token.Parent; node is not null; node = node.Parent)
		{
			if (node.SpanStart >= operatorStart)
				break;
			if (node is ExpressionSyntax expression && expression.Span.End <= operatorStart)
			{
				best = expression;
				if (node.Parent is ExpressionSyntax parentExpression && parentExpression.Span.End <= operatorStart)
					continue;
				if (node.Parent is ArgumentListSyntax or BracketedArgumentListSyntax or TypeArgumentListSyntax)
					continue;
				break;
			}
		}
		return best;
	}

	private sealed record ReceiverResolution(INamespaceOrTypeSymbol Container, bool IsStaticAccess);

	private static ReceiverResolution? ResolveReceiver(
		SemanticModel semanticModel,
		ExpressionSyntax receiver,
		CancellationToken cancellationToken)
	{
		var symbolInfo = semanticModel.GetSymbolInfo(receiver, cancellationToken);
		var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
		var typeInfo = semanticModel.GetTypeInfo(receiver, cancellationToken);

		if (symbol is INamespaceSymbol namespaceSymbol)
			return new ReceiverResolution(namespaceSymbol, true);
		if (symbol is IAliasSymbol alias)
		{
			if (alias.Target is INamespaceSymbol aliasNs)
				return new ReceiverResolution(aliasNs, true);
			if (alias.Target is ITypeSymbol aliasType && aliasType.TypeKind != TypeKind.Error)
				return new ReceiverResolution(aliasType, true);
		}
		if (receiver is not (ThisExpressionSyntax or BaseExpressionSyntax) &&
			symbol is ITypeSymbol symbolType && symbolType.TypeKind != TypeKind.Error)
			return new ReceiverResolution(symbolType, true);

		var type = typeInfo.Type ?? typeInfo.ConvertedType;
		if (type is null || type.TypeKind == TypeKind.Error)
		{
			type = symbol switch
			{
				ILocalSymbol local => local.Type,
				IParameterSymbol parameter => parameter.Type,
				IFieldSymbol field => field.Type,
				IPropertySymbol property => property.Type,
				IMethodSymbol method => method.ReturnType,
				IEventSymbol evt => evt.Type,
				_ => typeInfo.ConvertedType,
			};
		}
		if (type is INamespaceOrTypeSymbol container && type.TypeKind != TypeKind.Error)
			return new ReceiverResolution(container, false);
		if (symbol is INamespaceOrTypeSymbol symbolContainer &&
			(symbolContainer is INamespaceSymbol || (symbolContainer is ITypeSymbol st && st.TypeKind != TypeKind.Error)))
			return new ReceiverResolution(symbolContainer, false);
		return null;
	}

	private static void AddSymbolCompletionItems(
		List<CSharpCompletionItem> items,
		HashSet<string> seen,
		IEnumerable<ISymbol> symbols,
		string prefix,
		int replaceStart,
		int replaceLength)
	{
		foreach (var symbol in symbols)
		{
			if (symbol is null)
				continue;
			var filterName = GetFilterName(symbol);
			if (string.IsNullOrEmpty(filterName))
				continue;
			if (prefix.Length > 0 && !filterName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				continue;
			var item = CreateCompletionItem(symbol, replaceStart, replaceLength);
			if (item is null)
				continue;
			var key = item.DisplayText + "\u0000" + item.InsertionText;
			if (seen.Add(key))
				items.Add(item);
		}
	}

	private static void AddKeywordCompletionItems(
		List<CSharpCompletionItem> items,
		HashSet<string> seen,
		string prefix,
		int replaceStart,
		int replaceLength)
	{
		foreach (var keyword in CompletionKeywords.Value)
		{
			if (prefix.Length > 0 && !keyword.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				continue;
			var item = new CSharpCompletionItem(
				keyword, keyword, "Keyword", "keyword", replaceStart, replaceLength,
				FilterText: keyword, Signature: keyword, ReturnType: null,
				Tags: new[] { "Keyword" });
			var key = item.DisplayText + "\u0000" + item.InsertionText;
			if (seen.Add(key))
				items.Add(item);
		}
	}

	private static string GetFilterName(ISymbol symbol)
	{
		if (symbol is IMethodSymbol method &&
			method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor)
		{
			return method.ContainingType?.Name ?? method.Name;
		}
		return symbol.Name;
	}

	private static CSharpCompletionItem? CreateCompletionItem(ISymbol symbol, int replaceStart, int replaceLength)
	{
		string displayText;
		string insertionText;
		string kind;
		string? description;
		string? returnType = null;
		string? signature = null;
		var tags = new List<string>();

		switch (symbol)
		{
			case IAliasSymbol alias:
				displayText = alias.Name;
				insertionText = alias.Name;
				kind = GetAliasKind(alias);
				description = GetAliasDescription(alias);
				signature = GetAliasDescription(alias) ?? alias.Name;
				if (alias.Target is INamespaceSymbol)
					tags.Add("Namespace");
				else if (alias.Target is INamedTypeSymbol aliasNamed)
					tags.Add(TagForTypeKind(aliasNamed.TypeKind));
				break;
			case INamespaceSymbol namespaceSymbol:
				if (namespaceSymbol.IsGlobalNamespace || string.IsNullOrEmpty(namespaceSymbol.Name))
					return null;
				var namespaceFullName = GetNamespaceFullName(namespaceSymbol);
				displayText = namespaceFullName;
				insertionText = namespaceSymbol.Name;
				kind = "Namespace";
				description = "namespace " + namespaceFullName;
				signature = "namespace " + namespaceFullName;
				tags.Add("Namespace");
				break;
			case ITypeParameterSymbol typeParameter:
				displayText = typeParameter.Name;
				insertionText = typeParameter.Name;
				kind = "TypeParameter";
				description = "type parameter";
				signature = "type parameter " + typeParameter.Name;
				returnType = typeParameter.Name;
				tags.Add("TypeParameter");
				break;
			case INamedTypeSymbol namedType:
				displayText = namedType.Name;
				insertionText = namedType.Name;
				kind = GetTypeKindLabel(namedType);
				returnType = namedType.ToDisplayString(CompletionFullTypeNameFormat);
				description = "type " + namedType.ToDisplayString(CompletionFullTypeNameFormat);
				signature = BuildTypeSignature(namedType, kind);
				tags.Add(TagForTypeKind(namedType.TypeKind));
				break;
			case IMethodSymbol method:
				if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or
					MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise or MethodKind.Destructor)
				{
					return null;
				}
				var methodName = method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor
					? method.ContainingType?.Name ?? method.Name
					: method.Name;
				displayText = methodName + FormatMethodTypeParameters(method) + FormatMethodParameters(method);
				insertionText = methodName;
				kind = method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null ? "ExtensionMethod" : "Method";
				description = GetMemberDescription(method);
				returnType = method.ReturnType.ToDisplayString(CompletionParameterTypeFormat);
				signature = BuildMethodSignature(method);
				tags.Add(kind == "ExtensionMethod" ? "ExtensionMethod" : "Method");
				break;
			case IPropertySymbol property:
				if (property.IsIndexer)
					return null;
				displayText = property.Name;
				insertionText = property.Name;
				kind = "Property";
				description = GetMemberDescription(property);
				returnType = property.Type.ToDisplayString(CompletionParameterTypeFormat);
				signature = BuildMemberSignature(property, property.Type);
				tags.Add("Property");
				break;
			case IEventSymbol evt:
				displayText = evt.Name;
				insertionText = evt.Name;
				kind = "Event";
				description = GetMemberDescription(evt);
				returnType = evt.Type.ToDisplayString(CompletionParameterTypeFormat);
				signature = BuildMemberSignature(evt, evt.Type);
				tags.Add("Event");
				break;
			case IFieldSymbol field:
				if (field.ContainingType?.TypeKind == TypeKind.Enum)
				{
					kind = "Field";
					description = GetMemberDescription(field);
					signature = BuildMemberSignature(field, field.Type);
					tags.Add("Field");
				}
				else
				{
					kind = field.IsConst ? "Constant" : "Field";
					description = GetMemberDescription(field);
					signature = BuildMemberSignature(field, field.Type);
					tags.Add(kind == "Constant" ? "Constant" : "Field");
				}
				displayText = field.Name;
				insertionText = field.Name;
				returnType = field.Type.ToDisplayString(CompletionParameterTypeFormat);
				break;
			case ILocalSymbol local:
				displayText = local.Name;
				insertionText = local.Name;
				kind = local.IsConst ? "Constant" : "Local";
				description = "local variable";
				returnType = local.Type.ToDisplayString(CompletionParameterTypeFormat);
				signature = (local.IsConst ? "const " : "") + returnType + " " + local.Name;
				tags.Add(kind == "Constant" ? "Constant" : "Local");
				break;
			case IParameterSymbol parameter:
				displayText = parameter.Name;
				insertionText = parameter.Name;
				kind = "Parameter";
				description = "parameter";
				returnType = parameter.Type.ToDisplayString(CompletionParameterTypeFormat);
				signature = returnType + " " + parameter.Name;
				tags.Add("Parameter");
				break;
			case IRangeVariableSymbol rangeVariable:
				displayText = rangeVariable.Name;
				insertionText = rangeVariable.Name;
				kind = "Local";
				description = "range variable";
				signature = "range variable " + rangeVariable.Name;
				tags.Add("Local");
				break;
			default:
				return null;
		}

		if (string.IsNullOrEmpty(displayText) || string.IsNullOrEmpty(insertionText))
			return null;

		var filterText = GetFilterName(symbol);
		var xml = GetXmlDocumentation(symbol);
		return new CSharpCompletionItem(
			displayText, insertionText, kind, description, replaceStart, replaceLength, CaretOffset: 0,
			FilterText: filterText,
			Signature: signature,
			ReturnType: returnType,
			XmlDocumentation: xml,
			Tags: tags);
	}

	private static string TagForTypeKind(TypeKind typeKind) => typeKind switch
	{
		TypeKind.Interface => "Interface",
		TypeKind.Struct => "Structure",
		TypeKind.Enum => "Enum",
		TypeKind.Delegate => "Delegate",
		TypeKind.Module => "Module",
		_ => "Class",
	};

	private static string BuildTypeSignature(INamedTypeSymbol type, string kindLabel)
	{
		var keyword = type.TypeKind switch
		{
			TypeKind.Interface => "interface",
			TypeKind.Struct => "struct",
			TypeKind.Enum => "enum",
			TypeKind.Delegate => "delegate",
			_ => "class",
		};
		return keyword + " " + type.ToDisplayString(CompletionFullTypeNameFormat);
	}

	private static string BuildMemberSignature(ISymbol member, ITypeSymbol memberType)
	{
		var containing = member.ContainingType?.ToDisplayString(CompletionSignatureTypeFormat);
		var typeText = memberType.ToDisplayString(CompletionParameterTypeFormat);
		if (memberType.NullableAnnotation == NullableAnnotation.Annotated && !typeText.EndsWith("?", StringComparison.Ordinal))
			typeText += "?";
		return string.IsNullOrEmpty(containing) ? $"{typeText} {member.Name}" : $"{typeText} {containing}.{member.Name}";
	}

	private static string BuildMethodSignature(IMethodSymbol method)
	{
		var containing = method.ContainingType?.ToDisplayString(CompletionSignatureTypeFormat);
		var returnType = method.ReturnType.ToDisplayString(CompletionParameterTypeFormat);
		if (method.ReturnType.NullableAnnotation == NullableAnnotation.Annotated && !returnType.EndsWith("?", StringComparison.Ordinal))
			returnType += "?";
		var methodName = method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor
			? method.ContainingType?.Name ?? method.Name
			: method.Name;
		var prefix = IsAwaitableReturnType(method.ReturnType) ? "(awaitable) " : "";
		var extension = method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null ? "(extension) " : "";
		var left = string.IsNullOrEmpty(containing) ? methodName : $"{containing}.{methodName}";
		return $"{prefix}{extension}{returnType} {left}{FormatMethodTypeParameters(method)}{FormatMethodParameters(method, optionalBrackets: true)}";
	}

	private static bool IsAwaitableReturnType(ITypeSymbol type)
	{
		if (type is not INamedTypeSymbol named)
			return false;
		var name = named.OriginalDefinition?.Name ?? named.Name;
		return name is "Task" or "ValueTask";
	}

	private static string? GetXmlDocumentation(ISymbol symbol)
	{
		try
		{
			var xml = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: default);
			if (string.IsNullOrWhiteSpace(xml))
				return null;
			var doc = XDocument.Parse("<root>" + xml + "</root>");
			var lines = new List<string>();
			var summary = doc.Descendants("summary").FirstOrDefault()?.Value;
			if (!string.IsNullOrWhiteSpace(summary))
			{
				var normalized = string.Join(" ", summary.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0));
				if (normalized.Length > 0)
					lines.Add(normalized);
			}
			foreach (var param in doc.Descendants("param"))
			{
				var name = param.Attribute("name")?.Value;
				var text = string.Join(" ", (param.Value ?? "").Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0));
				if (!string.IsNullOrWhiteSpace(name) && text.Length > 0)
					lines.Add($"{name}: {text}");
			}
			foreach (var returns in doc.Descendants("returns"))
			{
				var text = string.Join(" ", (returns.Value ?? "").Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0));
				if (text.Length > 0)
					lines.Add("Returns: " + text);
			}
			return lines.Count == 0 ? null : string.Join("\n", lines);
		}
		catch
		{
			return null;
		}
	}

	private static string GetTypeKindLabel(INamedTypeSymbol symbol) => symbol.TypeKind switch
	{
		TypeKind.Struct => "Struct",
		TypeKind.Interface => "Interface",
		TypeKind.Enum => "Enum",
		TypeKind.Delegate => "Delegate",
		_ => "Class",
	};

	private static string GetAliasKind(IAliasSymbol alias)
	{
		if (alias.Target is INamespaceSymbol)
			return "Namespace";
		if (alias.Target is INamedTypeSymbol namedType)
			return GetTypeKindLabel(namedType);
		return "Alias";
	}

	private static string? GetAliasDescription(IAliasSymbol alias) => alias.Target switch
	{
		INamespaceSymbol namespaceSymbol => "namespace " + GetNamespaceFullName(namespaceSymbol),
		INamedTypeSymbol namedType => "type " + namedType.ToDisplayString(CompletionFullTypeNameFormat),
		_ => null,
	};

	private static string FormatMethodTypeParameters(IMethodSymbol method)
	{
		if (method.TypeParameters.Length == 0)
			return "";
		return "<" + string.Join(", ", method.TypeParameters.Select(t => t.Name)) + ">";
	}

	private static string FormatMethodParameters(IMethodSymbol method, bool optionalBrackets = false)
	{
		var parameters = method.MethodKind == MethodKind.ReducedExtension && method.ReducedFrom is not null
			? method.Parameters
			: method.Parameters;
		var sb = new StringBuilder();
		sb.Append('(');
		for (var i = 0; i < parameters.Length; i++)
		{
			if (i > 0)
				sb.Append(", ");
			var parameter = parameters[i];
			var item = new StringBuilder();
			if (parameter.IsParams)
				item.Append("params ");
			switch (parameter.RefKind)
			{
				case RefKind.Ref:
					item.Append("ref ");
					break;
				case RefKind.Out:
					item.Append("out ");
					break;
				case RefKind.In:
					item.Append("in ");
					break;
			}
			var typeText = parameter.Type.ToDisplayString(CompletionParameterTypeFormat);
			if (parameter.Type.NullableAnnotation == NullableAnnotation.Annotated && !typeText.EndsWith("?", StringComparison.Ordinal))
				typeText += "?";
			item.Append(typeText).Append(' ').Append(parameter.Name);
			if (parameter.IsOptional || parameter.HasExplicitDefaultValue)
			{
				item.Append(" = ");
				if (parameter.HasExplicitDefaultValue)
				{
					if (parameter.ExplicitDefaultValue is null)
						item.Append("default");
					else if (parameter.ExplicitDefaultValue is bool b)
						item.Append(b ? "true" : "false");
					else if (parameter.ExplicitDefaultValue is string str)
						item.Append('"').Append(str).Append('"');
					else
						item.Append(Convert.ToString(parameter.ExplicitDefaultValue, System.Globalization.CultureInfo.InvariantCulture));
				}
				else
					item.Append("default");
			}
			if (optionalBrackets && (parameter.IsOptional || parameter.HasExplicitDefaultValue))
				sb.Append('[').Append(item).Append(']');
			else
				sb.Append(item);
		}
		sb.Append(')');
		return sb.ToString();
	}

	private static string? GetMemberDescription(ISymbol symbol)
	{
		var containingType = symbol.ContainingType;
		if (containingType is not null)
			return containingType.ToDisplayString(CompletionFullTypeNameFormat);
		var containingNamespace = symbol.ContainingNamespace;
		if (containingNamespace is not null && !containingNamespace.IsGlobalNamespace)
			return "namespace " + GetNamespaceFullName(containingNamespace);
		return null;
	}

	private static string GetNamespaceFullName(INamespaceSymbol namespaceSymbol)
	{
		var parts = new List<string>();
		for (var current = namespaceSymbol; current is not null && !current.IsGlobalNamespace; current = current.ContainingNamespace)
		{
			if (!string.IsNullOrEmpty(current.Name))
				parts.Add(current.Name);
		}
		parts.Reverse();
		return string.Join(".", parts);
	}
}
