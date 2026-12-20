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
			var argumentList = FindInnermostArgumentList(root, caret);
			if (argumentList is null)
				return null;
			var candidates = CollectSignatureCandidates(context.SemanticModel, argumentList, cancellationToken);
			if (candidates.Count == 0)
				return null;

			var activeParameter = 0;
			foreach (var separator in argumentList.Arguments.GetSeparators())
			{
				if (separator.SpanStart < caret)
					activeParameter++;
			}
			if (argumentList.Arguments.Count > 0)
			{
				var lastArg = argumentList.Arguments[^1];
				if (lastArg.Span.End <= caret && lastArg.SpanStart < caret)
				{
					// Caret after the last argument and after all separators is already accounted for.
				}
			}

			var signatures = new List<CSharpSignatureItem>();
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var method in candidates)
			{
				var signature = BuildMethodSignature(method);
				if (!seen.Add(signature))
					continue;
				var parameters = BuildSignatureParameters(method);
				signatures.Add(new CSharpSignatureItem(
					signature,
					GetXmlDocumentation(method),
					parameters,
					method.ReturnType.ToDisplayString(CompletionParameterTypeFormat),
					method.ContainingType?.ToDisplayString(CompletionFullTypeNameFormat),
					method.ContainingType?.Name ?? method.Name));
			}
			if (signatures.Count == 0)
				return null;

			// Prefer an overload whose parameter count fits the active argument position.
			var activeSignature = 0;
			var bestScore = int.MaxValue;
			for (var i = 0; i < candidates.Count && i < signatures.Count; i++)
			{
				var count = candidates[i].Parameters.Length;
				var minRequired = candidates[i].Parameters.Count(p => !p.IsOptional && !p.HasExplicitDefaultValue && !p.IsParams);
				var score = activeParameter < minRequired ? (minRequired - activeParameter) * 10 :
					activeParameter >= count && !candidates[i].Parameters.Any(p => p.IsParams) ? (activeParameter - count + 1) * 10 : 0;
				if (score < bestScore)
				{
					bestScore = score;
					activeSignature = i;
				}
			}
			var clampedActiveParameter = activeParameter;
			if (activeSignature < signatures.Count && signatures[activeSignature].Parameters is { Count: > 0 } activeParams)
				clampedActiveParameter = Math.Clamp(activeParameter, 0, activeParams.Count - 1);
			return new CSharpSignatureHelp(signatures, Math.Clamp(activeSignature, 0, signatures.Count - 1), Math.Max(0, clampedActiveParameter));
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
			if (token.IsKind(SyntaxKind.None))
				return null;
			var semanticModel = context.SemanticModel;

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
				return null;
			if (node is not (ExpressionSyntax or SimpleNameSyntax))
				node = node.FirstAncestorOrSelf<ExpressionSyntax>();
			if (node is null)
				return null;

			var symbolInfo = semanticModel.GetSymbolInfo(node, cancellationToken);
			var symbol = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
			if (symbol is null && node is SimpleNameSyntax nameNode)
			{
				var parentInfo = semanticModel.GetSymbolInfo(nameNode, cancellationToken);
				symbol = parentInfo.Symbol ?? parentInfo.CandidateSymbols.FirstOrDefault();
			}
			if (symbol is not null)
				return BuildQuickInfo(symbol);

			// Literals / predefined types / expressions without a symbol: show the type info and constant value.
			var typeInfo = semanticModel.GetTypeInfo(node, cancellationToken);
			var type = typeInfo.Type ?? typeInfo.ConvertedType;
			if (type is null || type.TypeKind == TypeKind.Error)
				return null;
			var text = type.ToDisplayString(CompletionParameterTypeFormat);
			var constant = semanticModel.GetConstantValue(node, cancellationToken);
			if (constant.HasValue && constant.Value is not null)
			{
				var valueText = constant.Value switch
				{
					string s => "\"" + s + "\"",
					char c => "'" + c + "'",
					bool b => b ? "true" : "false",
					IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
					_ => constant.Value.ToString() ?? "",
				};
				if (!string.IsNullOrEmpty(valueText) && valueText.Length <= 200)
					text += " = " + valueText;
			}
			return new CSharpQuickInfo(text, null, type.TypeKind.ToString(), text);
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
				token.IsKind(SyntaxKind.InterpolatedStringTextToken))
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

	private static ArgumentListSyntax? FindInnermostArgumentList(SyntaxNode root, int caret)
	{
		ArgumentListSyntax? best = null;
		foreach (var argList in root.DescendantNodes().OfType<ArgumentListSyntax>())
		{
			if (argList.OpenParenToken.Span.End > caret)
				continue;
			if (!argList.CloseParenToken.IsMissing && caret > argList.CloseParenToken.SpanStart)
				continue;
			if (best is null || argList.FullSpan.Length < best.FullSpan.Length)
				best = argList;
		}
		return best;
	}

	private static List<IMethodSymbol> CollectSignatureCandidates(SemanticModel semanticModel, ArgumentListSyntax argumentList, CancellationToken cancellationToken)
	{
		var candidates = new List<IMethodSymbol>();
		var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
		void Add(ISymbol? symbol)
		{
			if (symbol is IMethodSymbol method && seen.Add(method))
				candidates.Add(method);
			else if (symbol is IMethodSymbol method2)
			{
				var reduced = method2.ReducedFrom ?? method2;
				if (seen.Add(reduced))
					candidates.Add(method2);
			}
		}
		void AddRange(IEnumerable<ISymbol> symbols)
		{
			foreach (var symbol in symbols)
				Add(symbol);
		}

		switch (argumentList.Parent)
		{
			case InvocationExpressionSyntax invocation:
			{
				var info = semanticModel.GetSymbolInfo(invocation, cancellationToken);
				Add(info.Symbol);
				AddRange(info.CandidateSymbols);
				if (info.Symbol is null && info.CandidateSymbols.Length == 0)
				{
					var exprInfo = semanticModel.GetSymbolInfo(invocation.Expression, cancellationToken);
					Add(exprInfo.Symbol);
					AddRange(exprInfo.CandidateSymbols);
					try { AddRange(semanticModel.GetMemberGroup(invocation.Expression, cancellationToken)); }
					catch { }
				}
				if (candidates.Count == 0 && invocation.Expression is MemberAccessExpressionSyntax memberAccess)
				{
					var nameInfo = semanticModel.GetSymbolInfo(memberAccess.Name, cancellationToken);
					Add(nameInfo.Symbol);
					AddRange(nameInfo.CandidateSymbols);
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
				if (type is not null)
				{
					foreach (var ctor in type.InstanceConstructors)
						Add(ctor);
				}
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
				break;
			}
		}
		return candidates;
	}
}
