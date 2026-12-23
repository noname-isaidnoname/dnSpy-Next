using System.Collections.Immutable;
using System.Globalization;
using DnSpy.Core;
using dnlib.DotNet;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.App.Services;

// Roslyn-backed semantic resolution layer for Ctrl+click navigation. It resolves overloads,
// generic/extension methods, inferred `var` locals, constructors and member chains using the
// same argument/type analysis as the compiler, then maps symbols back to dnlib metadata tokens
// (loaded workspace assemblies) or TPA runtime assembly paths (loaded on demand by the caller).
public sealed partial class CodeSymbolNavigator
{
	private sealed class SemanticDocument
	{
		public required string Text { get; init; }
		public required LoadedAssembly DocumentAssembly { get; init; }
		public required LoadedAssembly[] Assemblies { get; init; }
		public required CSharpCompilation Compilation { get; init; }
		public required SyntaxTree Tree { get; init; }
		public required SemanticModel Model { get; init; }
		public required int[] LineStarts { get; init; }
		public readonly object Gate = new();
	}

	private sealed record TpaReference(string Name, string Path, MetadataReference Reference);

	private static readonly Lazy<IReadOnlyList<TpaReference>> TrustedPlatformReferences =
		new(LoadTrustedPlatformReferences, LazyThreadSafetyMode.ExecutionAndPublication);
	private static readonly Lazy<Dictionary<string, string>> TrustedPlatformPathsByName =
		new(BuildTrustedPlatformPathMap, LazyThreadSafetyMode.ExecutionAndPublication);

	private readonly object _semanticCacheLock = new();
	private readonly List<SemanticDocument> _semanticDocuments = new();
	private readonly object _referenceCacheLock = new();
	private readonly Dictionary<LoadedAssembly, CachedAssemblyReference> _assemblyReferenceCache = new();
	private readonly record struct CachedAssemblyReference(ModuleDef Module, MetadataReference Reference);
	private const int MaxCachedSemanticDocuments = 4;

	private SymbolNavigationTarget? TryResolveSemantically(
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
		try {
			var doc = GetSemanticDocument(documentAssembly, documentText, assemblies);
			if (doc is null)
				return null;
			lock (doc.Gate) {
				return ResolveSymbolInSemanticDocument(doc, contextAssembly, contextNode, contextType,
					rawLines, lineIndex, columnIndex, clickedName, assemblies);
			}
		}
		catch {
			return null;
		}
	}

	private SemanticDocument? GetSemanticDocument(
		LoadedAssembly documentAssembly,
		string documentText,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		lock (_semanticCacheLock) {
			for (int i = 0; i < _semanticDocuments.Count; i++) {
				var existing = _semanticDocuments[i];
				if (!ReferenceEquals(existing.Text, documentText) ||
					!ReferenceEquals(existing.DocumentAssembly, documentAssembly) ||
					!SameAssemblies(existing.Assemblies, assemblies))
					continue;
				if (i != _semanticDocuments.Count - 1) {
					_semanticDocuments.RemoveAt(i);
					_semanticDocuments.Add(existing);
				}
				return existing;
			}
		}

		SemanticDocument? built;
		try {
			var references = BuildMetadataReferences(assemblies);
			var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
			var tree = CSharpSyntaxTree.ParseText(documentText, parseOptions, path: "SymbolNavigation.cs");
			var compilationOptions = new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				allowUnsafe: true,
				optimizationLevel: OptimizationLevel.Debug,
				nullableContextOptions: NullableContextOptions.Disable,
				concurrentBuild: false);
			var compilation = CSharpCompilation.Create(
				"DnSpySymbolNavigation", [tree], references, compilationOptions);
			var model = compilation.GetSemanticModel(tree, ignoreAccessibility: false);
			built = new SemanticDocument
			{
				Text = documentText,
				DocumentAssembly = documentAssembly,
				Assemblies = assemblies.Where(a => a is not null).ToArray(),
				Compilation = compilation,
				Tree = tree,
				Model = model,
				LineStarts = ComputeLineStarts(documentText),
			};
		}
		catch {
			return null;
		}

		lock (_semanticCacheLock) {
			for (int i = 0; i < _semanticDocuments.Count; i++) {
				var existing = _semanticDocuments[i];
				if (ReferenceEquals(existing.Text, documentText) &&
					ReferenceEquals(existing.DocumentAssembly, documentAssembly) &&
					SameAssemblies(existing.Assemblies, assemblies))
					return existing;
			}
			_semanticDocuments.Add(built);
			if (_semanticDocuments.Count > MaxCachedSemanticDocuments)
				_semanticDocuments.RemoveRange(0, _semanticDocuments.Count - MaxCachedSemanticDocuments);
		}
		return built;
	}

	private static bool SameAssemblies(LoadedAssembly[] existing, IReadOnlyList<LoadedAssembly> current)
	{
		if (existing.Length != current.Count)
			return false;
		for (int i = 0; i < existing.Length; i++) {
			if (!ReferenceEquals(existing[i], current[i]))
				return false;
			if (!ReferenceEquals(existing[i].Module, current[i].Module))
				return false;
		}
		return true;
	}

	private IReadOnlyList<MetadataReference> BuildMetadataReferences(IReadOnlyList<LoadedAssembly> assemblies)
	{
		var byName = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
		foreach (var tpa in TrustedPlatformReferences.Value)
			byName.TryAdd(tpa.Name, tpa.Reference);

		foreach (var assembly in assemblies) {
			if (assembly is null)
				continue;
			try {
				string simpleName = GetAssemblySimpleName(assembly);
				if (!string.IsNullOrWhiteSpace(simpleName))
					byName[simpleName] = GetMetadataReferenceForAssembly(assembly);
			}
			catch {
				// Skip unreadable references; resolution falls back to the metadata heuristics.
			}
		}
		return byName.Values.ToList();
	}

	private MetadataReference GetMetadataReferenceForAssembly(LoadedAssembly assembly)
	{
		if (!assembly.HasInMemoryEdits) {
			lock (_referenceCacheLock) {
				if (_assemblyReferenceCache.TryGetValue(assembly, out var cached) &&
					ReferenceEquals(cached.Module, assembly.Module))
					return cached.Reference;
			}
			var fileReference = MetadataReference.CreateFromFile(assembly.Path);
			lock (_referenceCacheLock)
				_assemblyReferenceCache[assembly] = new CachedAssemblyReference(assembly.Module, fileReference);
			return fileReference;
		}
		var bytes = assembly.GetInMemoryModuleBytes();
		return bytes is { Length: > 0 }
			? MetadataReference.CreateFromImage(ImmutableArray.Create(bytes), filePath: assembly.Path)
			: MetadataReference.CreateFromFile(assembly.Path);
	}

	private static string GetAssemblySimpleName(LoadedAssembly assembly)
	{
		try {
			return assembly.Assembly?.Name?.String ?? assembly.Name;
		}
		catch {
			return assembly.Name;
		}
	}

	private static IReadOnlyList<TpaReference> LoadTrustedPlatformReferences()
	{
		var result = new List<TpaReference>();
		if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string tpa || tpa.Length == 0)
			return result;
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var rawPath in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
			string path = rawPath.Trim();
			if (path.Length == 0 || !File.Exists(path))
				continue;
			string name = Path.GetFileNameWithoutExtension(path);
			if (string.IsNullOrEmpty(name) || !seen.Add(name))
				continue;
			try {
				result.Add(new TpaReference(name, path, MetadataReference.CreateFromFile(path)));
			}
			catch {
				// Skip unreadable runtime assemblies.
			}
		}
		return result;
	}

	private static Dictionary<string, string> BuildTrustedPlatformPathMap()
	{
		var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in TrustedPlatformReferences.Value)
			map.TryAdd(entry.Name, entry.Path);
		return map;
	}

	private static string? TryGetTrustedPlatformPath(string? assemblySimpleName)
	{
		if (string.IsNullOrWhiteSpace(assemblySimpleName))
			return null;
		return TrustedPlatformPathsByName.Value.TryGetValue(assemblySimpleName, out var path) ? path : null;
	}

	private static int[] ComputeLineStarts(string text)
	{
		var starts = new List<int> { 0 };
		for (int i = 0; i < text.Length; i++) {
			char c = text[i];
			if (c == '\r') {
				if (i + 1 < text.Length && text[i + 1] == '\n')
					i++;
				starts.Add(i + 1);
			}
			else if (c == '\n') {
				starts.Add(i + 1);
			}
		}
		return starts.ToArray();
	}

	private static int LineColumnToOffset(int[] lineStarts, string text, int lineIndex, int columnIndex)
	{
		if (lineIndex < 0 || lineIndex >= lineStarts.Length)
			return -1;
		int start = lineStarts[lineIndex];
		int end = lineIndex + 1 < lineStarts.Length ? lineStarts[lineIndex + 1] : text.Length;
		while (end > start && (text[end - 1] == '\n' || text[end - 1] == '\r'))
			end--;
		int column = Math.Clamp(columnIndex, 0, end - start);
		return start + column;
	}

	private SymbolNavigationTarget? ResolveSymbolInSemanticDocument(
		SemanticDocument doc,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string[] rawLines,
		int lineIndex,
		int columnIndex,
		string clickedName,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		int offset = LineColumnToOffset(doc.LineStarts, doc.Text, lineIndex, columnIndex);
		if (offset < 0)
			return null;
		var root = doc.Tree.GetRoot();
		var token = FindSemanticToken(root, offset, doc.Text.Length);
		bool isConstructorInitializerKeyword =
			(token.IsKind(SyntaxKind.BaseKeyword) || token.IsKind(SyntaxKind.ThisKeyword)) &&
			token.Parent is ConstructorInitializerSyntax;
		if (!isConstructorInitializerKeyword &&
			(token.IsKind(SyntaxKind.None) || !token.IsKind(SyntaxKind.IdentifierToken)))
			return null;
		if (!string.Equals(token.ValueText, clickedName, StringComparison.Ordinal))
			return null;
		if (IsKeywordName(token.ValueText) && !isConstructorInitializerKeyword)
			return null;

		var declared = TryGetDeclaredSymbol(doc.Model, token);
		ISymbol? symbol = declared ?? ResolveReferencedSymbol(doc.Model, token);
		if (symbol is null)
			return null;
		symbol = NormalizeSemanticSymbol(symbol);
		if (symbol is null)
			return null;

		return ConvertSemanticSymbolToTarget(symbol, doc, contextAssembly, contextNode, contextType,
			rawLines, assemblies);
	}

	private static Microsoft.CodeAnalysis.SyntaxToken FindSemanticToken(SyntaxNode root, int offset, int textLength)
	{
		offset = Math.Clamp(offset, 0, textLength);
		var token = root.FindToken(offset);
		if (IsClickableSemanticToken(token))
			return token;
		if (offset > 0) {
			var previous = root.FindToken(offset - 1);
			if (IsClickableSemanticToken(previous))
				return previous;
		}
		return default;
	}

	private static bool IsClickableSemanticToken(Microsoft.CodeAnalysis.SyntaxToken token) =>
		(token.IsKind(SyntaxKind.IdentifierToken) &&
			token.Span.Length > 0) ||
		token.IsKind(SyntaxKind.BaseKeyword) ||
		token.IsKind(SyntaxKind.ThisKeyword);

	private static ISymbol? TryGetDeclaredSymbol(SemanticModel model, Microsoft.CodeAnalysis.SyntaxToken token)
	{
		var parent = token.Parent;
		if (parent is null)
			return null;
		try {
			return parent switch
			{
				VariableDeclaratorSyntax vd when vd.Identifier == token => model.GetDeclaredSymbol(vd),
				ParameterSyntax p when p.Identifier == token => model.GetDeclaredSymbol(p),
				SingleVariableDesignationSyntax svd when svd.Identifier == token => model.GetDeclaredSymbol(svd),
				ForEachStatementSyntax fe when fe.Identifier == token => model.GetDeclaredSymbol(fe),
				CatchDeclarationSyntax cd when cd.Identifier == token => model.GetDeclaredSymbol(cd),
				LocalFunctionStatementSyntax lf when lf.Identifier == token => model.GetDeclaredSymbol(lf),
				MethodDeclarationSyntax md when md.Identifier == token => model.GetDeclaredSymbol(md),
				ConstructorDeclarationSyntax cd when cd.Identifier == token => model.GetDeclaredSymbol(cd),
				DestructorDeclarationSyntax dd when dd.Identifier == token => model.GetDeclaredSymbol(dd),
				PropertyDeclarationSyntax pd when pd.Identifier == token => model.GetDeclaredSymbol(pd),
				EventDeclarationSyntax ed when ed.Identifier == token => model.GetDeclaredSymbol(ed),
				EnumMemberDeclarationSyntax em when em.Identifier == token => model.GetDeclaredSymbol(em),
				TypeDeclarationSyntax td when td.Identifier == token => model.GetDeclaredSymbol(td),
				DelegateDeclarationSyntax del when del.Identifier == token => model.GetDeclaredSymbol(del),
				TypeParameterSyntax tp when tp.Identifier == token => model.GetDeclaredSymbol(tp),
				FromClauseSyntax fc when fc.Identifier == token => model.GetDeclaredSymbol(fc),
				LetClauseSyntax lc when lc.Identifier == token => model.GetDeclaredSymbol(lc),
				JoinClauseSyntax jc when jc.Identifier == token => model.GetDeclaredSymbol(jc),
				JoinIntoClauseSyntax jic when jic.Identifier == token => model.GetDeclaredSymbol(jic),
				QueryContinuationSyntax qc when qc.Identifier == token => model.GetDeclaredSymbol(qc),
				_ => null,
			};
		}
		catch {
			return null;
		}
	}

	private static ISymbol? ResolveReferencedSymbol(SemanticModel model, Microsoft.CodeAnalysis.SyntaxToken token)
	{
		if (token.Parent is ConstructorInitializerSyntax initializer) {
			try {
				var constructor = GetBestSymbol(model, initializer) as IMethodSymbol;
				if (constructor is not null)
					return constructor;
				return ResolveConstructorInitializer(model, initializer);
			}
			catch {
				return null;
			}
		}
		if (token.Parent is not SimpleNameSyntax nameNode)
			return null;

		var objectCreation = FindTopLevelObjectCreationTypeName(nameNode);
		if (objectCreation is not null) {
			try {
				var typeSymbol = model.GetTypeInfo(objectCreation.Type).Type
					?? model.GetSymbolInfo(objectCreation.Type).Symbol as ITypeSymbol;
				if (typeSymbol is not null && typeSymbol.TypeKind != TypeKind.Error) {
					bool multipleConstructors = typeSymbol is INamedTypeSymbol nt && nt.InstanceConstructors.Length > 1;
					bool hasArguments = objectCreation.ArgumentList is { Arguments.Count: > 0 };
					if (multipleConstructors && hasArguments) {
						var ctor = model.GetSymbolInfo(objectCreation).Symbol as IMethodSymbol
							?? model.GetSymbolInfo(objectCreation).CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
						if (ctor is not null)
							return ctor;
					}
					return typeSymbol;
				}
			}
			catch {
				// fall through to normal name resolution
			}
		}

		SyntaxNode candidate = nameNode;
		var parent = nameNode.Parent;
		if (parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == nameNode) {
			candidate = memberAccess;
			if (memberAccess.Parent is InvocationExpressionSyntax invocation && invocation.Expression == memberAccess)
				candidate = invocation;
		}
		else if (parent is MemberBindingExpressionSyntax memberBinding && memberBinding.Name == nameNode) {
			candidate = memberBinding;
			if (memberBinding.Parent is InvocationExpressionSyntax invocation && invocation.Expression == memberBinding)
				candidate = invocation;
		}
		else if (parent is InvocationExpressionSyntax directInvocation && directInvocation.Expression == nameNode) {
			candidate = directInvocation;
		}

		try {
			var symbol = GetBestSymbol(model, candidate);
			if (symbol is null && !ReferenceEquals(candidate, nameNode))
				symbol = GetBestSymbol(model, nameNode);
			return symbol;
		}
		catch {
			return null;
		}
	}

	private static IMethodSymbol? ResolveConstructorInitializer(
		SemanticModel model,
		ConstructorInitializerSyntax initializer)
	{
		var constructorDeclaration = initializer.FirstAncestorOrSelf<ConstructorDeclarationSyntax>();
		if (constructorDeclaration is null)
			return null;
		var containingConstructor = model.GetDeclaredSymbol(constructorDeclaration) as IMethodSymbol;
		var containingType = containingConstructor?.ContainingType;
		if (containingType is null)
			return null;
		INamedTypeSymbol? targetType;
		if (initializer.IsKind(SyntaxKind.BaseConstructorInitializer))
			targetType = containingType.BaseType;
		else
			targetType = containingType;
		if (targetType is null)
			return null;
		var arguments = initializer.ArgumentList?.Arguments ?? default;
		IMethodSymbol? best = null;
		int bestScore = int.MinValue;
		foreach (var candidate in targetType.InstanceConstructors) {
			if (candidate.IsStatic)
				continue;
			int score = ScoreConstructorCandidate(model, candidate, arguments);
			if (score > bestScore) {
				best = candidate;
				bestScore = score;
			}
		}
		return bestScore == int.MinValue ? null : best;
	}

	private static int ScoreConstructorCandidate(
		SemanticModel model,
		IMethodSymbol constructor,
		SeparatedSyntaxList<ArgumentSyntax> arguments)
	{
		var parameters = constructor.Parameters;
		bool hasParams = parameters.Length > 0 && parameters[parameters.Length - 1].IsParams;
		int minimumArguments = parameters.Count(p => !p.IsOptional && !p.IsParams);
		if (arguments.Count < minimumArguments)
			return int.MinValue;
		if (!hasParams && arguments.Count > parameters.Length)
			return int.MinValue;
		int score = 0;
		for (int i = 0; i < arguments.Count; i++) {
			var argument = arguments[i];
			IParameterSymbol? parameter = null;
			if (argument.NameColon is { } nameColon) {
				string name = nameColon.Name.Identifier.ValueText;
				parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
			}
			else if (hasParams && i >= parameters.Length - 1) {
				var paramsParameter = parameters[parameters.Length - 1];
				var elementType = (paramsParameter.Type as IArrayTypeSymbol)?.ElementType ?? paramsParameter.Type;
				var argumentType = model.GetTypeInfo(argument.Expression).Type;
				int elementScore = ScoreArgumentConversion(argumentType, elementType);
				if (elementScore < 0)
					return int.MinValue;
				score += elementScore - 1;
				continue;
			}
			else if (i < parameters.Length) {
				parameter = parameters[i];
			}
			if (parameter is null)
				return int.MinValue;
			int conversionScore = ScoreArgumentConversion(model.GetTypeInfo(argument.Expression).Type, parameter.Type);
			if (conversionScore < 0)
				return int.MinValue;
			score += conversionScore;
		}
		if (hasParams)
			score -= 2;
		score -= parameters.Count(p => p.IsOptional) * 1;
		return score;
	}

	private static int ScoreArgumentConversion(ITypeSymbol? argumentType, ITypeSymbol parameterType)
	{
		if (argumentType is null || parameterType is null ||
			argumentType.TypeKind == TypeKind.Error || parameterType.TypeKind == TypeKind.Error)
			return 0;
		if (SymbolEqualityComparer.Default.Equals(argumentType, parameterType))
			return 10;
		if (parameterType is ITypeParameterSymbol)
			return 4;
		if (parameterType.SpecialType == SpecialType.System_Object)
			return 2;
		if (parameterType is INamedTypeSymbol parameterNamed &&
			parameterNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
			parameterNamed.TypeArguments.Length == 1) {
			var unwrapped = argumentType;
			if (unwrapped is INamedTypeSymbol argumentNamed &&
				argumentNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
				argumentNamed.TypeArguments.Length == 1)
				unwrapped = argumentNamed.TypeArguments[0];
			if (SymbolEqualityComparer.Default.Equals(unwrapped, parameterNamed.TypeArguments[0]))
				return 8;
		}
		if (argumentType is INamedTypeSymbol argumentClass && parameterType is INamedTypeSymbol parameterBase) {
			for (var current = argumentClass.BaseType; current is not null; current = current.BaseType) {
				if (SymbolEqualityComparer.Default.Equals(current, parameterBase))
					return 6;
			}
			foreach (var iface in argumentClass.AllInterfaces) {
				if (SymbolEqualityComparer.Default.Equals(iface, parameterBase))
					return 5;
			}
		}
		if (IsImplicitNumericConversion(argumentType.SpecialType, parameterType.SpecialType))
			return 3;
		return -1;
	}

	private static bool IsImplicitNumericConversion(SpecialType from, SpecialType to)
	{
		if (from == to)
			return true;
		if (from == SpecialType.System_Char && to is SpecialType.System_UInt16 or SpecialType.System_Int32 or
			SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
			SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single)
			return true;
		if (from is SpecialType.System_SByte or SpecialType.System_Byte &&
			to is SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or
			SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
			SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single)
			return true;
		if (from is SpecialType.System_Int16 or SpecialType.System_UInt16 &&
			to is SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or
			SpecialType.System_UInt64 or SpecialType.System_Decimal or SpecialType.System_Double or
			SpecialType.System_Single)
			return true;
		if (from is SpecialType.System_Int32 or SpecialType.System_UInt32 &&
			to is SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Decimal or
			SpecialType.System_Double or SpecialType.System_Single)
			return true;
		if (from is SpecialType.System_Int64 or SpecialType.System_UInt64 &&
			to is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single)
			return true;
		if (from == SpecialType.System_Single && to == SpecialType.System_Double)
			return true;
		return false;
	}

	private static ObjectCreationExpressionSyntax? FindTopLevelObjectCreationTypeName(SimpleNameSyntax nameNode)
	{
		bool insideTypeArgument = false;
		for (SyntaxNode? current = nameNode; current is not null; current = current.Parent) {
			if (current is TypeArgumentListSyntax)
				insideTypeArgument = true;
			if (current is ObjectCreationExpressionSyntax creation) {
				if (insideTypeArgument)
					return null;
				var rightmost = GetRightmostTypeName(creation.Type);
				return ReferenceEquals(rightmost, nameNode) ? creation : null;
			}
			if (current is StatementSyntax or MemberDeclarationSyntax or InvocationExpressionSyntax)
				break;
		}
		return null;
	}

	private static SimpleNameSyntax? GetRightmostTypeName(TypeSyntax? type) => type switch
	{
		SimpleNameSyntax simple => simple,
		QualifiedNameSyntax qualified => GetRightmostTypeName(qualified.Right),
		AliasQualifiedNameSyntax alias => GetRightmostTypeName(alias.Name),
		NullableTypeSyntax nullable => GetRightmostTypeName(nullable.ElementType),
		ArrayTypeSyntax array => GetRightmostTypeName(array.ElementType),
		RefTypeSyntax reference => GetRightmostTypeName(reference.Type),
		_ => null,
	};

	private static ISymbol? GetBestSymbol(SemanticModel model, SyntaxNode node)
	{
		var info = model.GetSymbolInfo(node);
		var symbol = info.Symbol;
		if (symbol is null && info.CandidateSymbols.Length == 1)
			symbol = info.CandidateSymbols[0];
		if (symbol is null && node is TypeSyntax)
			symbol = model.GetTypeInfo(node).Type;
		if (symbol is IErrorTypeSymbol)
			return null;
		return symbol;
	}

	private static ISymbol? NormalizeSemanticSymbol(ISymbol? symbol)
	{
		if (symbol is null)
			return null;
		int guard = 0;
		while (symbol is IAliasSymbol alias && guard++ < 8)
			symbol = alias.Target;
		if (symbol is IMethodSymbol method) {
			if (method.ReducedFrom is not null)
				method = method.ReducedFrom;
			symbol = method;
		}
		if (symbol is IErrorTypeSymbol or INamespaceSymbol)
			return null;
		return symbol;
	}

	private SymbolNavigationTarget? ConvertSemanticSymbolToTarget(
		ISymbol symbol,
		SemanticDocument doc,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string[] rawLines,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		int token = GetSemanticMetadataToken(symbol);
		if (token == 0)
			return ConvertSourceSymbolToTarget(symbol, doc, contextAssembly, contextNode, contextType, rawLines, assemblies);
		return ConvertMetadataSymbolToTarget(symbol, token, doc, assemblies);
	}

	private static int GetSemanticMetadataToken(ISymbol symbol)
	{
		try {
			switch (symbol) {
				case IMethodSymbol method: {
					var original = (method.ReducedFrom ?? method).OriginalDefinition;
					return original.MetadataToken != 0 ? original.MetadataToken : method.MetadataToken;
				}
				case INamedTypeSymbol type: {
					var original = type.OriginalDefinition;
					return original.MetadataToken != 0 ? original.MetadataToken : type.MetadataToken;
				}
				case IPropertySymbol property: {
					var original = property.OriginalDefinition;
					return original.MetadataToken != 0 ? original.MetadataToken : property.MetadataToken;
				}
				case IFieldSymbol field: {
					var original = field.OriginalDefinition;
					return original.MetadataToken != 0 ? original.MetadataToken : field.MetadataToken;
				}
				case IEventSymbol evt: {
					var original = evt.OriginalDefinition;
					return original.MetadataToken != 0 ? original.MetadataToken : evt.MetadataToken;
				}
				default:
					return symbol.MetadataToken;
			}
		}
		catch {
			return 0;
		}
	}

	private SymbolNavigationTarget? ConvertMetadataSymbolToTarget(
		ISymbol symbol,
		int token,
		SemanticDocument doc,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		var assemblySymbol = symbol.ContainingAssembly ?? symbol.ContainingType?.ContainingAssembly;
		if (assemblySymbol is null)
			return null;
		string? assemblyName = assemblySymbol.Name;
		string? referencePath = null;
		try {
			if (doc.Compilation.GetMetadataReference(assemblySymbol) is PortableExecutableReference pe)
				referencePath = pe.FilePath;
		}
		catch {
			// fall back to TPA path lookup
		}

		LoadedAssembly? loaded = null;
		if (!string.IsNullOrWhiteSpace(referencePath)) {
			loaded = assemblies.FirstOrDefault(a =>
				string.Equals(a.Path, referencePath, StringComparison.OrdinalIgnoreCase));
		}
		loaded ??= assemblies.FirstOrDefault(a =>
			string.Equals(GetAssemblySimpleName(a), assemblyName, StringComparison.OrdinalIgnoreCase));

		if (loaded is not null) {
			var target = TryTargetFromToken(loaded, token, symbol.Name);
			if (target is not null)
				return target;
			return null;
		}

		string? runtimePath = referencePath;
		if (string.IsNullOrWhiteSpace(runtimePath) || !File.Exists(runtimePath))
			runtimePath = TryFindAssemblyFileInSearchDirectories(assemblyName, doc, assemblies);
		if (string.IsNullOrWhiteSpace(runtimePath) || !File.Exists(runtimePath))
			runtimePath = TryGetTrustedPlatformPath(assemblyName);
		if (string.IsNullOrWhiteSpace(runtimePath) || !File.Exists(runtimePath))
			return null;
		return new SymbolNavigationTarget(
			Assembly: null,
			Node: null,
			SameDocument: false,
			CaretLine: 0,
			CaretColumn: 0,
			DisplayName: symbol.Name,
			TargetToken: token,
			RuntimeAssemblyPath: runtimePath,
			RuntimeAssemblyName: assemblyName);
	}


	private static string? TryFindAssemblyFileInSearchDirectories(
		string? assemblyName,
		SemanticDocument doc,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		if (string.IsNullOrWhiteSpace(assemblyName))
			return null;
		var fileName = assemblyName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
			assemblyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			? assemblyName
			: assemblyName + ".dll";
		var directories = new List<string>();
		void AddDirectory(string? dir)
		{
			if (string.IsNullOrWhiteSpace(dir))
				return;
			if (!directories.Contains(dir, StringComparer.OrdinalIgnoreCase))
				directories.Add(dir);
		}
		try
		{
			foreach (var dir in doc.DocumentAssembly.SearchDirectories)
				AddDirectory(dir);
		}
		catch { }
		try
		{
			var moduleDir = Path.GetDirectoryName(doc.DocumentAssembly.Path);
			AddDirectory(moduleDir);
		}
		catch { }
		foreach (var assembly in assemblies)
		{
			try { AddDirectory(Path.GetDirectoryName(assembly.Path)); } catch { }
		}
		foreach (var dir in directories)
		{
			try
			{
				var candidate = Path.Combine(dir, fileName);
				if (File.Exists(candidate))
					return candidate;
				if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
					continue;
				var exe = Path.ChangeExtension(candidate, ".exe");
				if (File.Exists(exe))
					return exe;
				// Platform-specific runtime directory layouts.
				var runtimeDir = Path.Combine(dir, "runtimes", "win-x64", "lib");
				if (Directory.Exists(runtimeDir))
				{
					var found = Directory.EnumerateFiles(runtimeDir, fileName, SearchOption.AllDirectories).FirstOrDefault();
					if (found is not null)
						return found;
				}
			}
			catch { }
		}
		return null;
	}

	private static SymbolNavigationTarget? TryTargetFromToken(LoadedAssembly assembly, int token, string? fallbackName)
	{
		if (token == 0)
			return null;
		var node = FindNodeByToken(assembly, token);
		if (node is null)
			return null;
		IMDTokenProvider? metadata = null;
		try {
			metadata = assembly.ResolveToken(token);
		}
		catch {
			// ignore malformed metadata
		}
		string display = node.DisplayName
			?? (metadata as IMemberDef)?.Name?.String
			?? metadata?.ToString()
			?? fallbackName
			?? "";
		return new SymbolNavigationTarget(assembly, node, false, 0, 0, display, TargetToken: token);
	}

	private SymbolNavigationTarget? ConvertSourceSymbolToTarget(
		ISymbol symbol,
		SemanticDocument doc,
		LoadedAssembly contextAssembly,
		AssemblyTreeNode? contextNode,
		TypeDef? contextType,
		string[] rawLines,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ITypeParameterSymbol or ILabelSymbol)
			return TargetFromSourceLocation(symbol, doc, doc.DocumentAssembly);
		if (symbol is IMethodSymbol localMethod &&
			localMethod.MethodKind is MethodKind.LocalFunction or MethodKind.AnonymousFunction)
			return TargetFromSourceLocation(symbol, doc, doc.DocumentAssembly);

		var location = FindSourceLocation(symbol, doc.Tree);
		if (location is not null) {
			int declarationLine = location.GetLineSpan().StartLinePosition.Line;
			if (TryFindPrecedingTokenComment(rawLines, declarationLine, out int declaredToken)) {
				var byToken = TryTargetFromToken(doc.DocumentAssembly, declaredToken, symbol.Name);
				if (byToken is not null)
					return byToken;
			}
		}

		var contextDocumentAssembly = contextNode?.Assembly ?? doc.DocumentAssembly;
		switch (symbol) {
			case INamedTypeSymbol typeSymbol: {
				var typeDef = FindMetadataTypeForRoslynType(typeSymbol, doc.DocumentAssembly, contextType);
				if (typeDef is not null) {
					var owner = FindOwnerAssembly(typeDef, doc.DocumentAssembly, contextDocumentAssembly, assemblies);
					if (owner is not null) {
						var node = FindTypeNode(owner, typeDef);
						if (node is not null)
							return new SymbolNavigationTarget(owner, node, false, 0, 0, node.DisplayName,
								unchecked((int)typeDef.MDToken.Raw));
					}
				}
				break;
			}
			case IMethodSymbol methodSymbol: {
				var declaringType = FindMetadataTypeForRoslynType(methodSymbol.ContainingType,
					doc.DocumentAssembly, contextType);
				if (declaringType is not null) {
					var methodDef = MatchMethodDef(declaringType, methodSymbol);
					if (methodDef is not null) {
						var owner = FindOwnerAssembly(declaringType, doc.DocumentAssembly, contextDocumentAssembly, assemblies);
						if (owner is not null) {
							var target = TryTargetFromToken(owner, unchecked((int)methodDef.MDToken.Raw), methodSymbol.Name);
							if (target is not null)
								return target;
						}
					}
				}
				break;
			}
			case IPropertySymbol propertySymbol: {
				var declaringType = FindMetadataTypeForRoslynType(propertySymbol.ContainingType,
					doc.DocumentAssembly, contextType);
				var propertyDef = declaringType?.Properties.FirstOrDefault(p =>
					string.Equals(p.Name?.String, propertySymbol.MetadataName, StringComparison.Ordinal));
				if (propertyDef is not null && declaringType is not null) {
					var owner = FindOwnerAssembly(declaringType, doc.DocumentAssembly, contextDocumentAssembly, assemblies);
					if (owner is not null) {
						var target = TryTargetFromToken(owner, unchecked((int)propertyDef.MDToken.Raw), propertySymbol.Name);
						if (target is not null)
							return target;
					}
				}
				break;
			}
			case IFieldSymbol fieldSymbol: {
				var declaringType = FindMetadataTypeForRoslynType(fieldSymbol.ContainingType,
					doc.DocumentAssembly, contextType);
				var fieldDef = declaringType?.Fields.FirstOrDefault(f =>
					string.Equals(f.Name?.String, fieldSymbol.MetadataName, StringComparison.Ordinal));
				if (fieldDef is not null && declaringType is not null) {
					var owner = FindOwnerAssembly(declaringType, doc.DocumentAssembly, contextDocumentAssembly, assemblies);
					if (owner is not null) {
						var target = TryTargetFromToken(owner, unchecked((int)fieldDef.MDToken.Raw), fieldSymbol.Name);
						if (target is not null)
							return target;
					}
				}
				break;
			}
			case IEventSymbol eventSymbol: {
				var declaringType = FindMetadataTypeForRoslynType(eventSymbol.ContainingType,
					doc.DocumentAssembly, contextType);
				var eventDef = declaringType?.Events.FirstOrDefault(e =>
					string.Equals(e.Name?.String, eventSymbol.MetadataName, StringComparison.Ordinal));
				if (eventDef is not null && declaringType is not null) {
					var owner = FindOwnerAssembly(declaringType, doc.DocumentAssembly, contextDocumentAssembly, assemblies);
					if (owner is not null) {
						var target = TryTargetFromToken(owner, unchecked((int)eventDef.MDToken.Raw), eventSymbol.Name);
						if (target is not null)
							return target;
					}
				}
				break;
			}
		}

		// Synthetic source declarations (for example test or edited snippets not present in the
		// loaded metadata) still navigate within the document to the chosen declaration.
		return TargetFromSourceLocation(symbol, doc, doc.DocumentAssembly);
	}

	private static LoadedAssembly? FindOwnerAssembly(
		TypeDef typeDef,
		LoadedAssembly documentAssembly,
		LoadedAssembly contextAssembly,
		IReadOnlyList<LoadedAssembly> assemblies)
	{
		try {
			foreach (var assembly in assemblies) {
				if (ReferenceEquals(assembly.Module, typeDef.Module))
					return assembly;
			}
		}
		catch {
			// ignore malformed metadata
		}
		if (ReferenceEquals(documentAssembly.Module, typeDef.Module))
			return documentAssembly;
		if (ReferenceEquals(contextAssembly.Module, typeDef.Module))
			return contextAssembly;
		return documentAssembly;
	}

	private static Location? FindSourceLocation(ISymbol symbol, SyntaxTree mainTree)
	{
		try {
			Location? first = null;
			foreach (var location in symbol.Locations) {
				if (!location.IsInSource)
					continue;
				if (ReferenceEquals(location.SourceTree, mainTree))
					return location;
				first ??= location;
			}
			return first;
		}
		catch {
			return null;
		}
	}

	private static SymbolNavigationTarget? TargetFromSourceLocation(
		ISymbol symbol,
		SemanticDocument doc,
		LoadedAssembly assembly)
	{
		var location = FindSourceLocation(symbol, doc.Tree);
		if (location is null)
			return null;
		var span = location.GetLineSpan();
		if (!span.IsValid)
			return null;
		return new SymbolNavigationTarget(
			assembly,
			Node: null,
			SameDocument: true,
			CaretLine: span.StartLinePosition.Line + 1,
			CaretColumn: span.StartLinePosition.Character + 1,
			DisplayName: symbol.Name);
	}

	private static bool TryFindPrecedingTokenComment(string[] rawLines, int declarationLine, out int token)
	{
		token = 0;
		if (rawLines.Length == 0 || declarationLine < 0)
			return false;
		int start = Math.Min(declarationLine - 1, rawLines.Length - 1);
		int limit = Math.Max(0, declarationLine - 48);
		for (int i = start; i >= limit; i--) {
			string line = rawLines[i];
			string trimmed = line.Trim();
			// Property/event declarations list their own token first and accessor tokens below it
			// as `// (get) Token: ...`; skip labeled accessor comments so the declaration token wins.
			if (TryParseTokenComment(line, out int parsed) &&
				!trimmed.StartsWith("// (", StringComparison.Ordinal)) {
				token = parsed;
				return true;
			}
			if (trimmed.Length == 0)
				continue;
			if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
				trimmed.StartsWith("#", StringComparison.Ordinal))
				continue;
			if (IsAttributeLikeLine(trimmed))
				continue;
			break;
		}
		token = 0;
		return false;
	}

	private static bool IsAttributeLikeLine(string trimmed)
	{
		if (trimmed.StartsWith("[", StringComparison.Ordinal))
			return true;
		if (trimmed.EndsWith("]", StringComparison.Ordinal))
			return true;
		if (trimmed.StartsWith(",", StringComparison.Ordinal) || trimmed.EndsWith(",", StringComparison.Ordinal))
			return true;
		return false;
	}

	private static bool TryParseTokenComment(string line, out int token)
	{
		token = 0;
		const string marker = "Token: 0x";
		int index = line.IndexOf(marker, StringComparison.Ordinal);
		if (index < 0)
			return false;
		int start = index + marker.Length;
		int length = 0;
		while (start + length < line.Length && length < 8 && IsHexDigit(line[start + length]))
			length++;
		if (length == 0)
			return false;
		if (!int.TryParse(line.AsSpan(start, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int parsed) ||
			parsed == 0)
			return false;
		token = parsed;
		return true;
	}

	private static bool IsHexDigit(char c) =>
		(c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

	private static TypeDef? FindMetadataTypeForRoslynType(
		INamedTypeSymbol? type,
		LoadedAssembly documentAssembly,
		TypeDef? contextType)
	{
		if (type is null)
			return null;
		var original = type.OriginalDefinition;
		if (contextType is not null && RoslynTypeMatchesDnlibType(original, contextType))
			return contextType;
		if (contextType is not null) {
			var nested = FindNestedType(contextType, original);
			if (nested is not null)
				return nested;
		}
		try {
			string fullName = NormalizeTypeNameString(GetRoslynMetadataFullName(original));
			var indexed = documentAssembly.FindTypeDefByNormalizedName(fullName);
			if (indexed is not null && RoslynTypeMatchesDnlibType(original, indexed))
				return indexed;
			string simpleName = StripArity(original.MetadataName);
			foreach (var candidate in documentAssembly.FindTypeDefsBySimpleNameWithoutArity(simpleName)) {
				if (RoslynTypeMatchesDnlibType(original, candidate))
					return candidate;
			}
		}
		catch {
			// ignore malformed metadata
		}
		return null;
	}

	private static TypeDef? FindNestedType(TypeDef parent, INamedTypeSymbol roslynType)
	{
		try {
			foreach (var nested in parent.NestedTypes) {
				if (RoslynTypeMatchesDnlibType(roslynType, nested))
					return nested;
				var deeper = FindNestedType(nested, roslynType);
				if (deeper is not null)
					return deeper;
			}
		}
		catch {
			// ignore malformed metadata
		}
		return null;
	}

	private static bool RoslynTypeMatchesDnlibType(INamedTypeSymbol roslynType, TypeDef dnlibType)
	{
		try {
			string roslynName = NormalizeTypeNameString(GetRoslynMetadataFullName(roslynType.OriginalDefinition));
			string dnlibName = NormalizeTypeFullName(dnlibType);
			return string.Equals(roslynName, dnlibName, StringComparison.Ordinal);
		}
		catch {
			return false;
		}
	}

	private static string GetRoslynMetadataFullName(INamedTypeSymbol type)
	{
		var original = type.OriginalDefinition;
		var parts = new Stack<string>();
		for (var current = original; current is not null; current = current.ContainingType)
			parts.Push(current.MetadataName);
		string typePart = string.Join("+", parts);
		var ns = original.ContainingNamespace;
		string nsName = ns is { IsGlobalNamespace: false } ? ns.ToDisplayString() : "";
		return string.IsNullOrEmpty(nsName) ? typePart : nsName + "." + typePart;
	}

	private static MethodDef? MatchMethodDef(TypeDef type, IMethodSymbol symbol)
	{
		try {
			string name = symbol.MethodKind switch
			{
				MethodKind.Constructor => ".ctor",
				MethodKind.StaticConstructor => ".cctor",
				MethodKind.Destructor => "Finalize",
				_ => symbol.MetadataName,
			};
			MethodDef? best = null;
			int bestScore = int.MinValue;
			foreach (var method in type.Methods) {
				if (!string.Equals(method.Name?.String, name, StringComparison.Ordinal))
					continue;
				if ((method.GenericParameters?.Count ?? 0) != symbol.Arity)
					continue;
				var parameters = method.Parameters.Where(p => !p.IsHiddenThisParameter).ToList();
				if (parameters.Count != symbol.Parameters.Length)
					continue;
				bool compatible = true;
				int score = 0;
				for (int i = 0; i < parameters.Count; i++) {
					int match = MatchParameterType(symbol.Parameters[i].Type, parameters[i].Type);
					if (match < 0) {
						compatible = false;
						break;
					}
					score += match;
				}
				if (!compatible)
					continue;
				if (score > bestScore) {
					best = method;
					bestScore = score;
				}
			}
			return best;
		}
		catch {
			return null;
		}
	}

	private static int MatchParameterType(ITypeSymbol roslynType, TypeSig? dnlibType)
	{
		if (roslynType is ITypeParameterSymbol || UnwrapByRef(dnlibType) is GenericVar or GenericMVar)
			return 0;
		try {
			string roslynName = NormalizeSignatureType(RoslynTypeSignatureName(roslynType));
			string dnlibName = NormalizeSignatureType(UnwrapByRef(dnlibType)?.FullName ?? "");
			if (roslynName.Length == 0 || dnlibName.Length == 0)
				return 0;
			if (string.Equals(roslynName, dnlibName, StringComparison.Ordinal))
				return 2;
			if (string.Equals(SimpleTypeName(roslynName), SimpleTypeName(dnlibName), StringComparison.Ordinal))
				return 1;
		}
		catch {
			// unknown signature form
		}
		return -1;
	}

	private static TypeSig? UnwrapByRef(TypeSig? type)
	{
		while (type is ByRefSig byRef)
			type = byRef.Next;
		return type;
	}

	private static string RoslynTypeSignatureName(ITypeSymbol type) => type switch
	{
		IArrayTypeSymbol array =>
			RoslynTypeSignatureName(array.ElementType) + "[" + new string(',', Math.Max(0, array.Rank - 1)) + "]",
		IPointerTypeSymbol pointer => RoslynTypeSignatureName(pointer.PointedAtType) + "*",
		ITypeParameterSymbol typeParameter => "!" + typeParameter.Name,
		INamedTypeSymbol named when named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
			named.TypeArguments.Length == 1 =>
			"System.Nullable`1<" + RoslynTypeSignatureName(named.TypeArguments[0]) + ">",
		INamedTypeSymbol named => BuildNamedTypeSignature(named),
		_ => type.Name,
	};

	private static string BuildNamedTypeSignature(INamedTypeSymbol type)
	{
		string name = GetRoslynMetadataFullName(type.OriginalDefinition);
		if (type.TypeArguments.Length == 0)
			return name;
		return name + "<" + string.Join(",", type.TypeArguments.Select(RoslynTypeSignatureName)) + ">";
	}

	private static string NormalizeSignatureType(string name) =>
		name.Replace(" ", "").Replace('+', '.').Replace('/', '.');

	private static string SimpleTypeName(string name)
	{
		int lt = name.IndexOf('<');
		if (lt >= 0)
			name = name.Substring(0, lt);
		int lastDot = name.LastIndexOf('.');
		if (lastDot >= 0)
			name = name.Substring(lastDot + 1);
		return name;
	}
}
