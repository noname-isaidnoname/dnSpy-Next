using System.Globalization;
using DnSpy.Core;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.Extension.AsmEditor;

public sealed partial class CSharpEditorService
{
	/// <summary>Returns signature help (parameter info) at the 1-based caret line/column.</summary>
	public async Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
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
			var context = CreateIntellisenseCompilation(assembly, typeToken, documents, effectiveOptions, line, column, cancellationToken);
			if (context is null)
				return null;
			var root = context.MainTree.GetRoot(cancellationToken);
			var caret = Math.Clamp(context.CaretOffset, 0, root.FullSpan.End);
			var list = FindInnermostSignatureList(root, caret);
			if (list is null)
				return null;
			var semanticModel = context.SemanticModel;
			var candidates = CollectSignatureSymbols(semanticModel, list, cancellationToken);
			if (candidates.Count == 0)
				return null;

			var args = CollectSignatureArguments(list, caret, context.Text);
			var syntacticIndex = args.IndexAtCaret;
			var currentNamed = args.NamedAtCaret;

			var signatures = new List<CSharpSignatureItem>();
			var signatureCandidates = new List<(CSharpSignatureItem Item, ISymbol Symbol, int Score, int ActiveParameter)>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var symbol in candidates)
			{
				var item = BuildSignatureItem(symbol);
				if (item is null)
					continue;
				var key = item.Signature + "\u0000" + item.ContainingType;
				if (!seen.Add(key))
					continue;
				var (score, candidateActiveParameter) = ScoreSignatureCandidate(
					symbol, semanticModel, args, syntacticIndex, currentNamed, cancellationToken);
				signatureCandidates.Add((item, symbol, score, candidateActiveParameter));
			}
			if (signatureCandidates.Count == 0)
				return null;

			// Stable ordering: best (lowest) semantic score first, preserving original order for ties.
			var ordered = signatureCandidates
				.Select((entry, index) => (entry, index))
				.OrderBy(x => x.entry.Score)
				.ThenBy(x => x.index)
				.Select(x => x.entry)
				.ToList();
			foreach (var entry in ordered)
				signatures.Add(entry.Item);

			var best = ordered[0];
			var activeParameter = best.ActiveParameter;
			var activeParams = best.Item.Parameters;
			if (activeParams is { Count: > 0 })
				activeParameter = Math.Clamp(activeParameter, 0, activeParams.Count - 1);
			else
				activeParameter = 0;
			return new CSharpSignatureHelp(signatures, 0, Math.Max(0, activeParameter));
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException)
		{
			return null;
		}
	}

	/// <summary>Returns quick info for the symbol or literal at the 1-based caret line/column.</summary>
	public async Task<CSharpQuickInfo?> GetQuickInfoAsync(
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
			var context = CreateIntellisenseCompilation(assembly, typeToken, documents, effectiveOptions, line, column, cancellationToken);
			if (context is null || string.IsNullOrEmpty(context.Text))
				return null;
			var root = context.MainTree.GetRoot(cancellationToken);
			var caret = Math.Clamp(context.CaretOffset, 0, context.Text.Length);
			var token = FindQuickInfoToken(root, caret);
			var semanticModel = context.SemanticModel;
			CSharpQuickInfo? roslynInfo = null;
			try { roslynInfo = await TryGetRoslynQuickInfoAsync(context, cancellationToken); }
			catch (OperationCanceledException) { throw; }
			catch { roslynInfo = null; }
			if (token.IsKind(SyntaxKind.None))
			{
				if (roslynInfo is not null)
					return roslynInfo;
				return null;
			}

			// Keyword / predefined-type descriptions take precedence over semantic type info for
			// keyword tokens (await and var have dedicated multi-part handling below).
			if (!(token.IsKind(SyntaxKind.AwaitKeyword) && token.Parent is AwaitExpressionSyntax) &&
				token.ValueText != "var" &&
				TryBuildKeywordQuickInfo(token) is { } earlyKeyword &&
				(SyntaxFacts.IsPredefinedType(token.Kind()) || SyntaxFacts.IsKeywordKind(token.Kind())))
			{
				return earlyKeyword;
			}

			if (token.ValueText == "var")
			{
				try
				{
					var declaration = token.Parent?.FirstAncestorOrSelf<VariableDeclarationSyntax>();
					ITypeSymbol? inferred = null;
					if (declaration is not null)
					{
						var declarator = declaration.Variables.FirstOrDefault();
						if (declarator is not null && semanticModel.GetDeclaredSymbol(declarator, cancellationToken) is ILocalSymbol localSymbol)
							inferred = localSymbol.Type;
						if (inferred is null || inferred.TypeKind == TypeKind.Error)
							inferred = semanticModel.GetTypeInfo(declaration.Type, cancellationToken).Type;
					}
					if (inferred is not null && inferred.TypeKind != TypeKind.Error)
					{
						var inferredText = inferred.ToDisplayString(CompletionParameterTypeFormat);
						var varText = $"var (inferred {inferredText})";
						return new CSharpQuickInfo(varText, "Implicitly typed local variable inferred by the compiler.", "Local", varText,
							new[]
							{
								new CSharpQuickInfoPart("var", "Keyword"),
								new CSharpQuickInfoPart(" → " + inferredText, "Type"),
							});
					}
				}
				catch (OperationCanceledException) { throw; }
				catch { }
			}

			// Syntactic quick info for a brace: show the containing declaration header.
			if (token.IsKind(SyntaxKind.OpenBraceToken) || token.IsKind(SyntaxKind.CloseBraceToken))
			{
				var braceInfo = TryBuildBraceQuickInfo(root, token, context.Text);
				if (braceInfo is not null)
					return braceInfo;
			}

			// Declarations: only resolve the declared symbol when the caret is on the declaration's
			// own identifier token (not inside an initializer, parameter default or body).
			for (var ancestor = token.Parent; ancestor is not null && ancestor is not CompilationUnitSyntax; ancestor = ancestor.Parent)
			{
				if (IsDeclarationIdentifierToken(ancestor, token))
				{
					ISymbol? declared = null;
					try { declared = semanticModel.GetDeclaredSymbol(ancestor, cancellationToken); }
					catch { declared = null; }
					if (declared is not null)
						return BuildQuickInfo(declared);
				}
				if (ancestor is StatementSyntax or MemberDeclarationSyntax)
					break;
			}

			// Expressions / name references.
			SyntaxNode? node = token.Parent;
			if (node is null)
				return roslynInfo;
			if (node is not (ExpressionSyntax or SimpleNameSyntax))
				node = node.FirstAncestorOrSelf<ExpressionSyntax>();
			if (node is not null)
			{
				var symbolInfo = semanticModel.GetSymbolInfo(node, cancellationToken);
				var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
				if (symbol is null && node is SimpleNameSyntax nameNode)
				{
					var parentInfo = semanticModel.GetSymbolInfo(nameNode, cancellationToken);
					symbol = parentInfo.Symbol ?? parentInfo.CandidateSymbols.FirstOrDefault();
				}
				if (symbol is not null)
					return BuildQuickInfo(symbol);

				// Literals / predefined types / expressions without a symbol: show type info,
				// conversions and constant values, with multi-part sections when meaningful.
				var typeInfo = semanticModel.GetTypeInfo(node, cancellationToken);
				var type = typeInfo.Type ?? typeInfo.ConvertedType;
				if (type is not null && type.TypeKind != TypeKind.Error)
				{
					var text = type.ToDisplayString(CompletionParameterTypeFormat);
					var parts = new List<CSharpQuickInfoPart>
					{
						new(text, type.TypeKind == TypeKind.Enum ? "Enum" : type.TypeKind == TypeKind.Struct ? "Struct" : type.TypeKind == TypeKind.Interface ? "Interface" : "Type"),
					};
					string? conversion = null;
					var converted = typeInfo.ConvertedType;
					if (converted is not null && converted.TypeKind != TypeKind.Error &&
						!SymbolEqualityComparer.Default.Equals(type, converted))
					{
						var convertedText = converted.ToDisplayString(CompletionParameterTypeFormat);
						if (!string.Equals(convertedText, text, StringComparison.Ordinal))
						{
							conversion = "Implicit conversion to " + convertedText;
							parts.Add(new(conversion, "Conversion"));
						}
					}
					var constant = semanticModel.GetConstantValue(node, cancellationToken);
					if (constant.HasValue && constant.Value is not null)
					{
						var valueText = FormatConstantValue(constant.Value);
						if (!string.IsNullOrEmpty(valueText) && valueText.Length <= 200)
						{
							text += " = " + valueText;
							parts[0] = parts[0] with { Text = text };
							parts.Add(new("Constant value: " + valueText, "Constant"));
						}
					}
					// Special expression forms: await / var inferred / error.
					var awaitInfo = BuildAwaitOrVarQuickInfo(node, semanticModel, type, caret, cancellationToken);
					if (awaitInfo is not null)
						return awaitInfo;
					var quick = new CSharpQuickInfo(text, null, type.TypeKind.ToString(), text, parts);
					if (roslynInfo?.Parts is { } roslynParts && roslynParts.Count > parts.Count)
						return MergeQuickInfoParts(quick, roslynInfo);
					return quick;
				}

				// Error type / unbound syntax: keyword descriptions first, then Roslyn quick info
				// (await/error/var multi-part).
				var keywordInfo = TryBuildKeywordQuickInfo(token);
				if (keywordInfo is not null)
					return keywordInfo;
				if (roslynInfo is not null)
					return roslynInfo;
				var errorType = typeInfo.Type ?? typeInfo.ConvertedType;
				if (errorType is not null && errorType.TypeKind == TypeKind.Error)
					return new CSharpQuickInfo("error", null, "Error", "error",
						new[] { new CSharpQuickInfoPart("error", "Error") });
				return null;
			}
			var keywordFallback = TryBuildKeywordQuickInfo(token);
			if (keywordFallback is not null && node is null)
				return keywordFallback;
			if (roslynInfo is not null)
				return roslynInfo;
			return keywordFallback;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException)
		{
			return null;
		}
	}

	private static bool IsDeclarationIdentifierToken(SyntaxNode node, SyntaxToken token)
	{
		SyntaxToken identifier = node switch
		{
			MethodDeclarationSyntax m => m.Identifier,
			ConstructorDeclarationSyntax c => c.Identifier,
			DestructorDeclarationSyntax d => d.Identifier,
			PropertyDeclarationSyntax p => p.Identifier,
			EventDeclarationSyntax e => e.Identifier,
			EnumMemberDeclarationSyntax em => em.Identifier,
			ParameterSyntax pa => pa.Identifier,
			TypeParameterSyntax tp => tp.Identifier,
			TypeDeclarationSyntax td => td.Identifier,
			DelegateDeclarationSyntax dd => dd.Identifier,
			LocalFunctionStatementSyntax lf => lf.Identifier,
			VariableDeclaratorSyntax vd => vd.Identifier,
			SingleVariableDesignationSyntax sv => sv.Identifier,
			ForEachStatementSyntax fe => fe.Identifier,
			CatchDeclarationSyntax cd => cd.Identifier,
			_ => default,
		};
		return identifier.IsKind(SyntaxKind.IdentifierToken) && identifier == token;
	}

	private static SyntaxToken FindQuickInfoToken(SyntaxNode root, int caret)
	{
		if (root.FullSpan.Length == 0)
			return default;
		var limit = Math.Max(0, root.FullSpan.End - 1);
		foreach (var position in new[] { Math.Clamp(caret, 0, limit), Math.Clamp(caret - 1, 0, limit) })
		{
			var token = root.FindToken(position);
			if (token.IsKind(SyntaxKind.None) || token.IsKind(SyntaxKind.EndOfFileToken))
				continue;
			if (token.IsKind(SyntaxKind.IdentifierToken) ||
				SyntaxFacts.IsKeywordKind(token.Kind()) ||
				token.IsKind(SyntaxKind.NumericLiteralToken) ||
				token.IsKind(SyntaxKind.StringLiteralToken) ||
				token.IsKind(SyntaxKind.CharacterLiteralToken) ||
				token.IsKind(SyntaxKind.InterpolatedStringTextToken) ||
				token.IsKind(SyntaxKind.OpenBraceToken) ||
				token.IsKind(SyntaxKind.CloseBraceToken))
			{
				return token;
			}
		}
		return default;
	}

	private static CSharpQuickInfo BuildQuickInfo(ISymbol symbol)
	{
		var doc = GetXmlDocumentation(symbol);
		switch (symbol)
		{
			case IAliasSymbol alias:
				return new CSharpQuickInfo("using " + alias.Name + " = " + alias.Target.ToDisplayString(CompletionFullTypeNameFormat), doc, "Alias", "using " + alias.Name + " = " + alias.Target.ToDisplayString(CompletionFullTypeNameFormat));
			case INamespaceSymbol ns:
				var nsName = "namespace " + GetNamespaceFullName(ns);
				return new CSharpQuickInfo(nsName, doc, "Namespace", nsName);
			case INamedTypeSymbol type:
				var typeSig = BuildTypeSignature(type, GetTypeKindLabel(type));
				return new CSharpQuickInfo(typeSig, doc, GetTypeKindLabel(type), typeSig);
			case IMethodSymbol method:
				var methodSig = BuildMethodSignature(method);
				return new CSharpQuickInfo(methodSig, doc, "Method", methodSig);
			case IPropertySymbol property:
				var propSig = BuildMemberSignature(property, property.Type);
				return new CSharpQuickInfo(propSig, doc, "Property", propSig);
			case IEventSymbol evt:
				var evtSig = BuildMemberSignature(evt, evt.Type);
				return new CSharpQuickInfo(evtSig, doc, "Event", evtSig);
			case IFieldSymbol field:
				var fieldSig = BuildMemberSignature(field, field.Type);
				return new CSharpQuickInfo(fieldSig, doc, field.IsConst ? "Constant" : "Field", fieldSig);
			case ILocalSymbol local:
				var localText = (local.IsConst ? "const " : "") + local.Type.ToDisplayString(CompletionParameterTypeFormat) + " " + local.Name;
				return new CSharpQuickInfo(localText, doc, "Local", localText);
			case IParameterSymbol parameter:
				var paramText = parameter.Type.ToDisplayString(CompletionParameterTypeFormat) + " " + parameter.Name;
				return new CSharpQuickInfo(paramText, doc, "Parameter", paramText);
			case IRangeVariableSymbol range:
				return new CSharpQuickInfo("range variable " + range.Name, doc, "Local", range.Name);
			default:
				var text = symbol.ToDisplayString(CompletionSignatureFormat());
				return new CSharpQuickInfo(text, doc, symbol.Kind.ToString(), text);
		}
	}

	private static string FormatConstantValue(object value) => value switch
	{
		string s => "\"" + s + "\"",
		char c => "'" + c + "'",
		bool b => b ? "true" : "false",
		IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
		_ => value.ToString() ?? "",
	};

	private static CSharpQuickInfo? BuildAwaitOrVarQuickInfo(
		SyntaxNode node,
		SemanticModel semanticModel,
		ITypeSymbol resolvedType,
		int caret,
		CancellationToken cancellationToken)
	{
		if (node is AwaitExpressionSyntax awaitExpr)
		{
			var operandType = semanticModel.GetTypeInfo(awaitExpr.Expression, cancellationToken).Type;
			var resultText = resolvedType.ToDisplayString(CompletionParameterTypeFormat);
			var operandText = operandType is null || operandType.TypeKind == TypeKind.Error
				? null
				: operandType.ToDisplayString(CompletionParameterTypeFormat);
			var awaitText = operandText is null ? "await " + resultText : $"await {operandText} → {resultText}";
			var parts = new List<CSharpQuickInfoPart>();
			if (operandText is not null)
				parts.Add(new("awaitable: " + operandText, "Type"));
			parts.Add(new("result: " + resultText, "Type"));
			return new CSharpQuickInfo(awaitText, null, "Await", awaitText, parts);
		}

		if (node is IdentifierNameSyntax ident && ident.Identifier.ValueText is "var" or "dynamic")
		{
			if (ident.Identifier.ValueText == "dynamic")
			{
				const string dynText = "dynamic";
				return new CSharpQuickInfo(dynText, "Dynamic type: resolved at runtime.", "Keyword", dynText,
					new[] { new CSharpQuickInfoPart(dynText, "Keyword") });
			}
			var inferred = resolvedType.ToDisplayString(CompletionParameterTypeFormat);
			var inferredText = $"var (inferred {inferred})";
			return new CSharpQuickInfo(inferredText, "Implicitly typed local variable inferred by the compiler.", "Local", inferredText,
				new[]
				{
					new CSharpQuickInfoPart("var", "Keyword"),
					new CSharpQuickInfoPart(" → " + inferred, "Type"),
				});
		}
		return null;
	}

	private static CSharpQuickInfo MergeQuickInfoParts(CSharpQuickInfo manual, CSharpQuickInfo roslyn)
	{
		var parts = new List<CSharpQuickInfoPart>();
		if (manual.Parts is not null)
			parts.AddRange(manual.Parts);
		if (roslyn.Parts is not null)
		{
			foreach (var part in roslyn.Parts)
			{
				if (!parts.Any(p => string.Equals(p.Text, part.Text, StringComparison.Ordinal)))
					parts.Add(part);
			}
		}
		return manual with
		{
			Documentation = manual.Documentation ?? roslyn.Documentation,
			Parts = parts,
			Text = manual.Text,
		};
	}

	private static CSharpQuickInfo? TryBuildBraceQuickInfo(SyntaxNode root, SyntaxToken braceToken, string text)
	{
		if (string.IsNullOrEmpty(text))
			return null;
		var parent = braceToken.Parent;
		if (parent is null)
			return null;
		SyntaxNode node = parent;
		node = FindHeaderOwner(node);
		int start = Math.Clamp(node.SpanStart, 0, text.Length);
		int end = Math.Clamp(braceToken.SpanStart, start, text.Length);
		if (braceToken.IsKind(SyntaxKind.CloseBraceToken))
		{
			var open = node.DescendantTokens().FirstOrDefault(t => t.IsKind(SyntaxKind.OpenBraceToken) && t.SpanStart >= start);
			end = open.IsKind(SyntaxKind.OpenBraceToken)
				? Math.Clamp(open.SpanStart, start, text.Length)
				: Math.Clamp(node.Span.End, start, text.Length);
		}
		if (end <= start)
			return null;
		var header = NormalizeHeaderText(text.Substring(start, end - start));
		if (string.IsNullOrEmpty(header))
			return null;
		if (header.Length > 320)
			header = header[..317] + "...";
		return new CSharpQuickInfo(header, null, "Brace", header,
			new[] { new CSharpQuickInfoPart(header, "Signature") });

		static SyntaxNode FindHeaderOwner(SyntaxNode startNode)
		{
			var begin = startNode is BlockSyntax && startNode.Parent is not null ? startNode.Parent : startNode;
			for (var current = begin; current.Parent is not null; current = current.Parent)
			{
				if (current is BlockSyntax)
					continue;
				if (current is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or BaseMethodDeclarationSyntax or
					BasePropertyDeclarationSyntax or NamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax or
					AccessorDeclarationSyntax or IfStatementSyntax or ForStatementSyntax or ForEachStatementSyntax or
					ForEachVariableStatementSyntax or WhileStatementSyntax or DoStatementSyntax or SwitchStatementSyntax or
					TryStatementSyntax or CatchClauseSyntax or FinallyClauseSyntax or UsingStatementSyntax or LockStatementSyntax or
					FixedStatementSyntax or LocalFunctionStatementSyntax or AnonymousMethodExpressionSyntax or
					ParenthesizedLambdaExpressionSyntax or SimpleLambdaExpressionSyntax or BlockSyntax or SwitchExpressionArmSyntax or
					QueryExpressionSyntax or QueryClauseSyntax or IndexerDeclarationSyntax or OperatorDeclarationSyntax or
					ConversionOperatorDeclarationSyntax or ConstructorDeclarationSyntax or DestructorDeclarationSyntax)
				{
					return current;
				}
				if (current is CompilationUnitSyntax)
					break;
			}
			return startNode;
		}
	}

	private static string NormalizeHeaderText(string header)
	{
		if (string.IsNullOrEmpty(header))
			return string.Empty;
		var lines = header.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		var parts = new List<string>();
		foreach (var raw in lines)
		{
			var line = raw.Trim();
			if (line.Length == 0)
				continue;
			if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("/*", StringComparison.Ordinal) ||
				line.StartsWith("*", StringComparison.Ordinal) || line.StartsWith("[", StringComparison.Ordinal))
				continue;
			parts.Add(line);
		}
		if (parts.Count == 0)
			return string.Empty;
		var normalized = string.Join(" ", parts);
		return string.Join(" ", normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	private static CSharpQuickInfo? TryBuildKeywordQuickInfo(SyntaxToken token)
	{
		if (!SyntaxFacts.IsKeywordKind(token.Kind()) && !token.IsKind(SyntaxKind.IdentifierToken))
			return null;
		var keywordText = token.ValueText;
		if (string.IsNullOrEmpty(keywordText))
			return null;
		if (!KeywordDescriptions.TryGetValue(keywordText, out var description))
			return null;
		var signature = keywordText;
		var parts = new List<CSharpQuickInfoPart>
		{
			new(signature, PredefinedTypeKeywords.Contains(keywordText) ? "Type" : "Keyword"),
			new(description, "Documentation"),
		};
		return new CSharpQuickInfo(signature, description, "Keyword", signature, parts);
	}

	private static readonly HashSet<string> PredefinedTypeKeywords = new(StringComparer.Ordinal)
	{
		"bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint",
		"long", "ulong", "short", "ushort", "object", "string", "void", "dynamic", "nint", "nuint",
	};

	private static readonly Dictionary<string, string> KeywordDescriptions = new(StringComparer.Ordinal)
	{
		["int"] = "32-bit signed integer (System.Int32).",
		["uint"] = "32-bit unsigned integer (System.UInt32).",
		["long"] = "64-bit signed integer (System.Int64).",
		["ulong"] = "64-bit unsigned integer (System.UInt64).",
		["short"] = "16-bit signed integer (System.Int16).",
		["ushort"] = "16-bit unsigned integer (System.UInt16).",
		["byte"] = "8-bit unsigned integer (System.Byte).",
		["sbyte"] = "8-bit signed integer (System.SByte).",
		["float"] = "32-bit single-precision floating point (System.Single).",
		["double"] = "64-bit double-precision floating point (System.Double).",
		["decimal"] = "128-bit decimal number (System.Decimal).",
		["bool"] = "Boolean value: true or false (System.Boolean).",
		["char"] = "16-bit Unicode character (System.Char).",
		["string"] = "Sequence of UTF-16 characters (System.String).",
		["object"] = "Base type of all types (System.Object).",
		["void"] = "Specifies that a method has no return value.",
		["var"] = "Implicitly typed local variable; the compiler infers the type from the initializer.",
		["dynamic"] = "Type resolved at runtime; operations are dispatched dynamically.",
		["nameof"] = "Returns the name of a variable, type or member as a string.",
		["await"] = "Suspends the enclosing async method until the awaited task completes.",
		["async"] = "Marks a method or lambda as asynchronous.",
		["yield"] = "Produces a value or ends iteration in an iterator method.",
		["nullable"] = "Enables nullable reference type context annotations/warnings.",
		["record"] = "Defines a reference type with value-based equality semantics.",
		["required"] = "Specifies that a field or property must be initialized by callers.",
		["init"] = "Defines an accessor that can only be called during object initialization.",
		["partial"] = "Splits a type or member definition across multiple declarations.",
		["override"] = "Provides a new implementation for a virtual or abstract member.",
		["virtual"] = "Allows a member to be overridden in derived types.",
		["abstract"] = "Declares a member or type without an implementation.",
		["sealed"] = "Prevents inheritance or further overriding.",
		["static"] = "Declares a member belonging to the type rather than an instance.",
		["readonly"] = "Declares a field that can only be assigned during initialization.",
		["const"] = "Declares a compile-time constant value.",
		["ref"] = "Passes an argument by reference.",
		["out"] = "Passes an argument by reference for output.",
		["in"] = "Passes an argument by read-only reference.",
		["params"] = "Allows a variable number of arguments to a method.",
		["base"] = "Refers to the base class of the current class.",
		["this"] = "Refers to the current instance of the class.",
		["new"] = "Allocates and initializes an object, or hides an inherited member.",
		["null"] = "The null reference literal.",
		["true"] = "Boolean true literal.",
		["false"] = "Boolean false literal.",
		["if"] = "Conditionally executes a statement.",
		["else"] = "Executes a statement when the matching if condition is false.",
		["for"] = "Repeats a statement while a condition holds.",
		["foreach"] = "Iterates over each element of a collection.",
		["while"] = "Repeats a statement while a condition is true.",
		["do"] = "Executes a statement repeatedly until a condition becomes true.",
		["switch"] = "Selects one of several statement branches.",
		["case"] = "Labels a branch in a switch statement.",
		["default"] = "Specifies the default branch or default value.",
		["break"] = "Exits the nearest loop or switch.",
		["continue"] = "Starts the next iteration of the nearest loop.",
		["return"] = "Returns from the current method.",
		["try"] = "Defines a block with exception handling.",
		["catch"] = "Handles an exception thrown in a try block.",
		["finally"] = "Executes cleanup code after a try block.",
		["throw"] = "Raises an exception.",
		["using"] = "Imports a namespace or disposes a resource at the end of scope.",
		["namespace"] = "Declares a namespace scope for types.",
		["class"] = "Declares a reference type.",
		["struct"] = "Declares a value type.",
		["interface"] = "Declares a contract implemented by types.",
		["enum"] = "Declares a distinct set of named constants.",
		["delegate"] = "Declares a reference type that represents a method signature.",
		["event"] = "Declares a publisher event.",
		["public"] = "Accessible from any code.",
		["private"] = "Accessible only within the containing type.",
		["protected"] = "Accessible within the containing type and derived types.",
		["internal"] = "Accessible within the same assembly.",
		["operator"] = "Declares an operator overload or conversion operator.",
		["implicit"] = "Declares an implicit user-defined conversion.",
		["explicit"] = "Declares an explicit user-defined conversion.",
		["get"] = "Declares a property getter accessor.",
		["set"] = "Declares a property setter accessor.",
		["add"] = "Declares an event add accessor.",
		["remove"] = "Declares an event remove accessor.",
		["is"] = "Tests whether a value is compatible with a type.",
		["as"] = "Performs a safe reference conversion, returning null on failure.",
		["typeof"] = "Returns the System.Type object for a type.",
		["sizeof"] = "Returns the size in bytes of an unmanaged type.",
		["checked"] = "Enables overflow checking for integral operations.",
		["unchecked"] = "Disables overflow checking for integral operations.",
		["lock"] = "Acquires a mutual-exclusion lock for a block.",
		["fixed"] = "Pins a movable variable in memory.",
		["unsafe"] = "Marks code that uses unsafe pointer operations.",
		["extern"] = "Declares a method implemented externally.",
		["stackalloc"] = "Allocates a block of memory on the stack.",
		["when"] = "Adds a filter condition to a catch clause or switch case.",
		["where"] = "Adds a generic constraint or query filter clause.",
		["select"] = "Projects a sequence in a query expression.",
		["from"] = "Starts a query expression and identifies the range variable.",
		["orderby"] = "Orders query results.",
		["let"] = "Introduces a range variable in a query expression.",
		["join"] = "Joins two sequences in a query expression.",
		["group"] = "Groups query results by a key.",
		["into"] = "Continues a query after a select or group clause.",
		["on"] = "Specifies the join key in a query expression.",
		["equals"] = "Compares join keys in a query expression.",
		["by"] = "Specifies the grouping key in a query expression.",
		["ascending"] = "Sorts query results in ascending order.",
		["descending"] = "Sorts query results in descending order.",
	};

	private static SymbolDisplayFormat CompletionSignatureFormat() => new(
		globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
		typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
		genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
		memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeContainingType,
		parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut,
		miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

	private static List<CSharpSignatureParameter> BuildSignatureParameters(IMethodSymbol method)
	{
		var list = new List<CSharpSignatureParameter>();
		foreach (var p in method.Parameters)
		{
			var typeText = p.Type.ToDisplayString(CompletionParameterTypeFormat);
			if (p.Type.NullableAnnotation == NullableAnnotation.Annotated && !typeText.EndsWith("?", StringComparison.Ordinal))
				typeText += "?";
			if (p.IsParams)
				typeText = "params " + typeText;
			if (p.RefKind is RefKind.Ref or RefKind.Out or RefKind.In)
				typeText = p.RefKind.ToString().ToLowerInvariant() + " " + typeText;
			string? defaultValue = null;
			if (p.HasExplicitDefaultValue)
			{
				defaultValue = p.ExplicitDefaultValue switch
				{
					null => "default",
					bool b => b ? "true" : "false",
					string s => "\"" + s + "\"",
					char c => "'" + c + "'",
					IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
					_ => p.ExplicitDefaultValue.ToString(),
				};
			}
			else if (p.IsOptional)
				defaultValue = "default";
			list.Add(new CSharpSignatureParameter(p.Name, typeText, p.IsOptional || p.HasExplicitDefaultValue, defaultValue, GetXmlDocumentation(p)));
		}
		return list;
	}

	private sealed record SignatureArgument(string? Name, ExpressionSyntax? Expression, TypeSyntax? TypeArgument);

	private sealed class SignatureArgumentsInfo
	{
		public List<SignatureArgument> Arguments { get; } = new();
		public int IndexAtCaret { get; set; }
		public string? NamedAtCaret { get; set; }
	}

	private static SyntaxNode? FindInnermostSignatureList(SyntaxNode root, int caret)
	{
		SyntaxNode? best = null;
		foreach (var node in root.DescendantNodes())
		{
			bool qualifies = node switch
			{
				ArgumentListSyntax argumentList => argumentList.OpenParenToken.Span.End <= caret &&
					(argumentList.CloseParenToken.IsMissing || caret <= argumentList.CloseParenToken.SpanStart),
				AttributeArgumentListSyntax attributeList => attributeList.OpenParenToken.Span.End <= caret &&
					(attributeList.CloseParenToken.IsMissing || caret <= attributeList.CloseParenToken.SpanStart),
				BracketedArgumentListSyntax bracketedList => bracketedList.OpenBracketToken.Span.End <= caret &&
					(bracketedList.CloseBracketToken.IsMissing || caret <= bracketedList.CloseBracketToken.SpanStart),
				TypeArgumentListSyntax typeArgumentList => typeArgumentList.LessThanToken.Span.End <= caret &&
					(typeArgumentList.GreaterThanToken.IsMissing || caret <= typeArgumentList.GreaterThanToken.SpanStart),
				_ => false,
			};
			if (!qualifies)
				continue;
			if (best is null || node.FullSpan.Length < best.FullSpan.Length)
				best = node;
		}
		return best;
	}

	private static SignatureArgumentsInfo CollectSignatureArguments(SyntaxNode list, int caret, string text)
	{
		var info = new SignatureArgumentsInfo();
		var separators = new List<SyntaxToken>();
		switch (list)
		{
			case ArgumentListSyntax argumentList:
				foreach (var argument in argumentList.Arguments)
				{
					info.Arguments.Add(new SignatureArgument(
						argument.NameColon?.Name.Identifier.ValueText,
						argument.Expression,
						null));
				}
				foreach (var separator in argumentList.Arguments.GetSeparators())
					separators.Add(separator);
				break;
			case AttributeArgumentListSyntax attributeList:
				foreach (var argument in attributeList.Arguments)
				{
					info.Arguments.Add(new SignatureArgument(
						argument.NameColon?.Name.Identifier.ValueText ?? argument.NameEquals?.Name.Identifier.ValueText,
						argument.Expression,
						null));
				}
				foreach (var separator in attributeList.Arguments.GetSeparators())
					separators.Add(separator);
				break;
			case BracketedArgumentListSyntax bracketedList:
				foreach (var argument in bracketedList.Arguments)
				{
					info.Arguments.Add(new SignatureArgument(
						argument.NameColon?.Name.Identifier.ValueText,
						argument.Expression,
						null));
				}
				foreach (var separator in bracketedList.Arguments.GetSeparators())
					separators.Add(separator);
				break;
			case TypeArgumentListSyntax typeArgumentList:
				foreach (var typeArgument in typeArgumentList.Arguments)
				{
					info.Arguments.Add(new SignatureArgument(null, null, typeArgument));
				}
				foreach (var separator in typeArgumentList.Arguments.GetSeparators())
					separators.Add(separator);
				break;
		}

		int indexAtCaret = 0;
		int segmentStart = 0;
		foreach (var separator in separators)
		{
			if (separator.SpanStart < caret)
			{
				indexAtCaret++;
				segmentStart = separator.Span.End;
			}
		}
		info.IndexAtCaret = Math.Max(0, indexAtCaret);

		// Named argument at the caret: prefer the parsed NameColon, fall back to the text typed
		// after the last separator because incomplete named arguments parse as errors.
		if (info.IndexAtCaret < info.Arguments.Count && !string.IsNullOrEmpty(info.Arguments[info.IndexAtCaret].Name))
		{
			info.NamedAtCaret = info.Arguments[info.IndexAtCaret].Name;
			return info;
		}
		if (caret > segmentStart && caret <= text.Length)
		{
			var segment = text.Substring(Math.Clamp(segmentStart, 0, text.Length), Math.Clamp(caret - segmentStart, 0, text.Length - Math.Clamp(segmentStart, 0, text.Length)));
			var trimmed = segment.TrimStart();
			int colon = trimmed.IndexOf(':');
			if (colon > 0)
			{
				var name = trimmed[..colon].Trim();
				if (name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
					name.All(c => char.IsLetterOrDigit(c) || c == '_'))
					info.NamedAtCaret = name;
			}
		}
		return info;
	}

	private static List<ISymbol> CollectSignatureSymbols(SemanticModel semanticModel, SyntaxNode list, CancellationToken cancellationToken)
	{
		var candidates = new List<ISymbol>();
		var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
		void Add(ISymbol? symbol)
		{
			if (symbol is null)
				return;
			if (symbol is IMethodSymbol method && (method.MethodKind == MethodKind.ReducedExtension || method.ReducedFrom is not null))
			{
				var reduced = method.ReducedFrom ?? method;
				if (seen.Add(reduced))
					candidates.Add(method);
				return;
			}
			if (seen.Add(symbol))
				candidates.Add(symbol);
		}
		void AddRange(IEnumerable<ISymbol> symbols)
		{
			foreach (var symbol in symbols)
				Add(symbol);
		}
		void AddConstructors(INamedTypeSymbol? type)
		{
			if (type is null)
				return;
			foreach (var ctor in type.InstanceConstructors)
				Add(ctor);
		}

		if (list is TypeArgumentListSyntax typeArgumentList)
		{
			var parent = typeArgumentList.Parent;
			if (parent is GenericNameSyntax genericName)
			{
				var info = semanticModel.GetSymbolInfo(genericName, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				if (candidates.Count == 0)
				{
					var typeInfo = semanticModel.GetTypeInfo(genericName, cancellationToken);
					Add(typeInfo.Type);
				}
				if (candidates.Count == 0 && genericName.Parent is ExpressionSyntax parentExpression)
				{
					var memberGroup = semanticModel.GetMemberGroup(parentExpression, cancellationToken);
					foreach (var symbol in memberGroup)
					{
						if (symbol is IMethodSymbol m && m.TypeParameters.Length > 0)
							Add(m);
					}
				}
				if (candidates.Count == 0 && genericName.Parent is MemberAccessExpressionSyntax memberAccess)
				{
					var nameInfo = semanticModel.GetSymbolInfo(memberAccess.Name, cancellationToken);
					Add(nameInfo.Symbol);
					AddRange(nameInfo.CandidateSymbols);
				}
				if (candidates.Count == 0 && genericName.Parent is ObjectCreationExpressionSyntax creation)
				{
					AddConstructors(semanticModel.GetTypeInfo(creation.Type, cancellationToken).Type as INamedTypeSymbol);
				}
			}
			else if (parent is QualifiedNameSyntax qualified)
			{
				var info = semanticModel.GetSymbolInfo(qualified, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
			}
			else
			{
				var typeInfo = semanticModel.GetTypeInfo(parent ?? typeArgumentList, cancellationToken);
				Add(typeInfo.Type);
			}
			return candidates;
		}

		SyntaxNode? owner = list.Parent;
		if (list is BracketedArgumentListSyntax bracketedList)
		{
			if (bracketedList.Parent is ElementAccessExpressionSyntax elementAccess)
			{
				var info = semanticModel.GetSymbolInfo(elementAccess, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				var memberGroup = semanticModel.GetMemberGroup(elementAccess.Expression, cancellationToken);
				foreach (var symbol in memberGroup)
				{
					if (symbol is IPropertySymbol property && property.IsIndexer)
						Add(property);
				}
				if (candidates.Count == 0)
				{
					var receiverType = semanticModel.GetTypeInfo(elementAccess.Expression, cancellationToken).Type;
					if (receiverType is INamedTypeSymbol named)
					{
						foreach (var member in named.GetMembers().OfType<IPropertySymbol>())
						{
							if (member.IsIndexer)
								Add(member);
						}
					}
				}
			}
			return candidates;
		}

		if (list is AttributeArgumentListSyntax attributeList)
		{
			if (attributeList.Parent is AttributeSyntax attribute)
			{
				var info = semanticModel.GetSymbolInfo(attribute, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				var type = semanticModel.GetTypeInfo(attribute, cancellationToken).Type as INamedTypeSymbol ??
					semanticModel.GetTypeInfo(attribute.Name, cancellationToken).Type as INamedTypeSymbol ??
					semanticModel.GetSymbolInfo(attribute.Name, cancellationToken).Symbol as INamedTypeSymbol;
				AddConstructors(type);
			}
			return candidates;
		}

		switch (owner)
		{
			case InvocationExpressionSyntax invocation:
			{
				var info = semanticModel.GetSymbolInfo(invocation, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
				{
					var nameInfo = semanticModel.GetSymbolInfo(memberAccess.Name, cancellationToken);
					Add(nameInfo.Symbol);
					AddRange(nameInfo.CandidateSymbols);
					try { AddRange(semanticModel.GetMemberGroup(memberAccess.Name, cancellationToken)); }
					catch { }
				}
				else
				{
					var exprInfo = semanticModel.GetSymbolInfo(invocation.Expression, cancellationToken);
					Add(exprInfo.Symbol);
					AddRange(exprInfo.CandidateSymbols);
					try { AddRange(semanticModel.GetMemberGroup(invocation.Expression, cancellationToken)); }
					catch { }
				}
				if (candidates.Count == 0)
				{
					var typeInfo = semanticModel.GetTypeInfo(invocation.Expression, cancellationToken);
					if (typeInfo.Type is INamedTypeSymbol delegateType && delegateType.DelegateInvokeMethod is { } invoke)
						Add(invoke);
				}
				break;
			}
			case ObjectCreationExpressionSyntax creation:
			{
				var type = semanticModel.GetTypeInfo(creation, cancellationToken).Type as INamedTypeSymbol ??
					semanticModel.GetTypeInfo(creation.Type, cancellationToken).Type as INamedTypeSymbol;
				AddConstructors(type);
				break;
			}
			case ImplicitObjectCreationExpressionSyntax implicitCreation:
			{
				var typeInfo = semanticModel.GetTypeInfo(implicitCreation, cancellationToken);
				var type = typeInfo.Type as INamedTypeSymbol ?? typeInfo.ConvertedType as INamedTypeSymbol;
				AddConstructors(type);
				break;
			}
			case ConstructorInitializerSyntax initializer:
			{
				var info = semanticModel.GetSymbolInfo(initializer, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				break;
			}
			case AttributeSyntax attribute:
			{
				var info = semanticModel.GetSymbolInfo(attribute, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				var type = semanticModel.GetTypeInfo(attribute, cancellationToken).Type as INamedTypeSymbol ??
					semanticModel.GetTypeInfo(attribute.Name, cancellationToken).Type as INamedTypeSymbol;
				AddConstructors(type);
				break;
			}
		}
		return candidates;
	}

	private static CSharpSignatureItem? BuildSignatureItem(ISymbol symbol)
	{
		switch (symbol)
		{
			case IMethodSymbol method when method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise):
			{
				var signature = BuildMethodSignature(method);
				return new CSharpSignatureItem(
					signature,
					GetXmlDocumentation(method),
					BuildSignatureParameters(method),
					method.ReturnType.ToDisplayString(CompletionParameterTypeFormat),
					method.ContainingType?.ToDisplayString(CompletionFullTypeNameFormat),
					method.ContainingType?.Name ?? method.Name);
			}
			case IPropertySymbol property:
			{
				var parameters = BuildSignatureParameters(property.Parameters);
				var parameterText = string.Join(", ", parameters.Select(p => string.IsNullOrEmpty(p.Type) ? p.Name : $"{p.Type} {p.Name}"));
				var returnType = property.Type.ToDisplayString(CompletionParameterTypeFormat);
				var containing = property.ContainingType?.ToDisplayString(CompletionSignatureTypeFormat);
				var signature = string.IsNullOrEmpty(containing)
					? $"{returnType} this[{parameterText}]"
					: $"{returnType} {containing}.this[{parameterText}]";
				return new CSharpSignatureItem(
					signature,
					GetXmlDocumentation(property),
					parameters,
					returnType,
					property.ContainingType?.ToDisplayString(CompletionFullTypeNameFormat),
					property.ContainingType?.Name ?? property.Name);
			}
			case INamedTypeSymbol type:
			{
				var parameters = type.TypeParameters
					.Select(tp => new CSharpSignatureParameter(tp.Name, "type parameter"))
					.ToList();
				if (parameters.Count == 0)
					return null;
				var signature = BuildTypeSignature(type, GetTypeKindLabel(type));
				return new CSharpSignatureItem(
					signature,
					GetXmlDocumentation(type),
					parameters,
					null,
					type.ContainingType?.ToDisplayString(CompletionFullTypeNameFormat),
					type.Name);
			}
			default:
				return null;
		}
	}

	private static List<CSharpSignatureParameter> BuildSignatureParameters(IReadOnlyList<IParameterSymbol> parameters)
	{
		var list = new List<CSharpSignatureParameter>();
		foreach (var p in parameters)
		{
			var typeText = p.Type.ToDisplayString(CompletionParameterTypeFormat);
			if (p.Type.NullableAnnotation == NullableAnnotation.Annotated && !typeText.EndsWith("?", StringComparison.Ordinal))
				typeText += "?";
			if (p.IsParams)
				typeText = "params " + typeText;
			if (p.RefKind is RefKind.Ref or RefKind.Out or RefKind.In)
				typeText = p.RefKind.ToString().ToLowerInvariant() + " " + typeText;
			string? defaultValue = null;
			if (p.HasExplicitDefaultValue)
			{
				defaultValue = p.ExplicitDefaultValue switch
				{
					null => "default",
					bool b => b ? "true" : "false",
					string s => "\"" + s + "\"",
					char c => "'" + c + "'",
					IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
					_ => p.ExplicitDefaultValue.ToString(),
				};
			}
			else if (p.IsOptional)
				defaultValue = "default";
			list.Add(new CSharpSignatureParameter(p.Name, typeText, p.IsOptional || p.HasExplicitDefaultValue, defaultValue, GetXmlDocumentation(p)));
		}
		return list;
	}

	private static (int Score, int ActiveParameter) ScoreSignatureCandidate(
		ISymbol symbol,
		SemanticModel semanticModel,
		SignatureArgumentsInfo arguments,
		int syntacticIndex,
		string? currentNamed,
		CancellationToken cancellationToken)
	{
		if (symbol is INamedTypeSymbol type)
		{
			var typeParams = type.TypeParameters;
			var providedTypeArgs = arguments.Arguments.Count(a => a.TypeArgument is not null && !a.TypeArgument.IsMissing);
			var score = Math.Abs(providedTypeArgs - typeParams.Length) * 4;
			if (providedTypeArgs > typeParams.Length)
				score += (providedTypeArgs - typeParams.Length) * 20;
			var active = Math.Min(syntacticIndex, Math.Max(0, typeParams.Length - 1));
			return (score, active);
		}
		if (symbol is IMethodSymbol method && arguments.Arguments.Count > 0 && arguments.Arguments.All(a => a.TypeArgument is not null || a.Expression is null))
		{
			var typeParams = method.TypeParameters;
			if (typeParams.Length > 0)
			{
				var providedTypeArgs = arguments.Arguments.Count(a => a.TypeArgument is not null && !a.TypeArgument.IsMissing);
				var score = Math.Abs(providedTypeArgs - typeParams.Length) * 4;
				if (providedTypeArgs > typeParams.Length)
					score += (providedTypeArgs - typeParams.Length) * 20;
				var active = Math.Min(syntacticIndex, Math.Max(0, typeParams.Length - 1));
				return (score, active);
			}
		}

		IReadOnlyList<IParameterSymbol> parameters = symbol switch
		{
			IMethodSymbol m => m.Parameters,
			IPropertySymbol p => p.Parameters,
			_ => Array.Empty<IParameterSymbol>(),
		};
		if (parameters.Count == 0)
			return (10, 0);

		int scoreValue = 0;
		var used = new bool[parameters.Count];
		int paramsIndex = -1;
		for (int i = 0; i < parameters.Count; i++)
		{
			if (parameters[i].IsParams)
			{
				paramsIndex = i;
				break;
			}
		}
		var positionalIndex = 0;
		int providedCount = 0;
		int activeFromNamed = -1;
		for (int argIndex = 0; argIndex < arguments.Arguments.Count; argIndex++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var argument = arguments.Arguments[argIndex];
			if (argument.Expression is null && string.IsNullOrEmpty(argument.Name))
				continue;
			providedCount++;
			int targetIndex;
			if (!string.IsNullOrEmpty(argument.Name))
			{
				targetIndex = -1;
				for (int p = 0; p < parameters.Count; p++)
				{
					if (string.Equals(parameters[p].Name, argument.Name, StringComparison.Ordinal))
					{
						targetIndex = p;
						break;
					}
				}
				if (targetIndex < 0)
				{
					scoreValue += 40;
					continue;
				}
				if (argIndex == syntacticIndex)
					activeFromNamed = targetIndex;
				used[targetIndex] = true;
				if (argument.Expression is not null)
					scoreValue += ScoreArgumentType(semanticModel, argument.Expression, parameters[targetIndex], cancellationToken);
				continue;
			}

			if (positionalIndex < parameters.Count && (paramsIndex < 0 || positionalIndex <= paramsIndex))
			{
				targetIndex = positionalIndex;
				if (paramsIndex >= 0 && positionalIndex >= paramsIndex)
					targetIndex = paramsIndex;
				positionalIndex++;
			}
			else if (paramsIndex >= 0)
			{
				targetIndex = paramsIndex;
				scoreValue += 1;
			}
			else
			{
				scoreValue += 30;
				continue;
			}
			used[targetIndex] = true;
			if (argument.Expression is not null)
				scoreValue += ScoreArgumentType(semanticModel, argument.Expression, parameters[targetIndex], cancellationToken);
		}

		// Penalize missing required parameters (but keep in mind the user may not have finished typing).
		int missingRequired = 0;
		for (int i = 0; i < parameters.Count; i++)
		{
			var p = parameters[i];
			if (p.IsOptional || p.HasExplicitDefaultValue || p.IsParams)
				continue;
			if (!used[i])
				missingRequired++;
		}
		scoreValue += missingRequired * 3;
		// Prefer overloads with fewer parameters when the number of supplied arguments is identical.
		scoreValue += Math.Max(0, parameters.Count - Math.Max(providedCount, 1)) / 4;

		int activeParameter;
		if (currentNamed is not null)
		{
			activeParameter = activeFromNamed;
			if (activeParameter < 0)
			{
				for (int p = 0; p < parameters.Count; p++)
				{
					if (string.Equals(parameters[p].Name, currentNamed, StringComparison.Ordinal))
					{
						activeParameter = p;
						break;
					}
				}
			}
			if (activeParameter < 0)
				activeParameter = Math.Min(syntacticIndex, parameters.Count - 1);
		}
		else if (syntacticIndex >= parameters.Count)
		{
			activeParameter = paramsIndex >= 0 ? paramsIndex : parameters.Count - 1;
			if (paramsIndex < 0)
				scoreValue += (syntacticIndex - parameters.Count + 1) * 8;
		}
		else
		{
			activeParameter = syntacticIndex;
		}
		if (paramsIndex >= 0 && syntacticIndex > paramsIndex)
			activeParameter = paramsIndex;

		if (parameters.Count > 0)
			activeParameter = Math.Clamp(activeParameter, 0, parameters.Count - 1);
		else
			activeParameter = 0;
		return (scoreValue, activeParameter);
	}

	private static int ScoreArgumentType(
		SemanticModel semanticModel,
		ExpressionSyntax expression,
		IParameterSymbol parameter,
		CancellationToken cancellationToken)
	{
		var parameterType = parameter.Type;
		if (parameter.IsParams && parameterType is IArrayTypeSymbol paramsArray)
			parameterType = paramsArray.ElementType;
		if (parameterType.TypeKind == TypeKind.Error)
			return 0;
		var argumentTypeInfo = semanticModel.GetTypeInfo(expression, cancellationToken);
		var argumentType = argumentTypeInfo.Type ?? argumentTypeInfo.ConvertedType;
		if (argumentType is null)
		{
			// null/default literals and lambdas match most reference/delegate parameters.
			return parameterType.IsReferenceType || parameterType.TypeKind == TypeKind.Delegate ? 1 : 4;
		}
		if (argumentType.TypeKind == TypeKind.Error)
			return 0;
		if (SymbolEqualityComparer.Default.Equals(argumentType, parameterType))
			return 0;
		if (parameterType is ITypeParameterSymbol)
			return 1;
		try
		{
			if (semanticModel.Compilation is CSharpCompilation csharpCompilation)
			{
				var conversion = csharpCompilation.ClassifyConversion(argumentType, parameterType);
				if (conversion.IsIdentity)
					return 0;
				if (conversion.IsImplicit)
					return conversion.IsNumeric ? 1 : 2;
				if (conversion.IsExplicit)
					return 8;
				return 25;
			}
		}
		catch
		{
			// Fall through to a neutral score.
		}
		return 2;
	}
}
