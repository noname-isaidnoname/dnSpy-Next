using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace DnSpy.Extension.Debugger;

/// <summary>Inputs for generating a real Roslyn Edit-and-Continue delta for one source file.</summary>
public sealed record RoslynEncSourceEditRequest(
	string ModulePath,
	string OriginalSource,
	string EditedSource,
	string SourcePath,
	string? ModuleFileName = null,
	OutputKind? OutputKind = null,
	OptimizationLevel OptimizationLevel = OptimizationLevel.Debug,
	IReadOnlyList<string>? ReferencePaths = null);

/// <summary>Result of generating a Roslyn EnC delta: either a <see cref="DebugManagedEdit"/> with real delta blobs or a concrete error.</summary>
public sealed record RoslynEncDeltaResult(
	bool Success,
	DebugManagedEdit? Edit,
	string? Error);

/// <summary>Result of splicing an edited method body into an existing source file.</summary>
public sealed record RoslynEncSpliceResult(
	bool Success,
	string? EditedSource,
	string? Error);

/// <summary>
/// Real Roslyn Edit-and-Continue delta generator (Compilation.EmitDifference + EmitBaseline).
/// Supports the common case of method-body edits in a single source file: existing type, member
/// signature and method tokens are preserved. Signature changes, added/removed members, new types,
/// usings or other non-body edits are rejected with a diagnostic instead of producing a fake delta.
/// The baseline metadata comes from the debuggee module on disk so the delta MVID matches the
/// running module (CoreCLR rejects deltas whose MVID differs from the loaded baseline).
/// </summary>
public static class RoslynEnCDeltaBuilder
{
	/// <summary>
	/// Replaces only the body of <paramref name="methodName"/> (with matching parameter count
	/// and optional containing type) in <paramref name="originalSource"/> with the body parsed
	/// from <paramref name="editedMethodCSharp"/> (for example the decompiler output of a method
	/// whose IL was edited in the workspace). Signatures and trivia stay from the original source.
	/// </summary>
	public static RoslynEncSpliceResult SpliceEditedMethodBody(
		string originalSource,
		string editedMethodCSharp,
		string sourcePath,
		string methodName,
		int parameterCount,
		string? containingTypeName = null)
	{
		if (string.IsNullOrWhiteSpace(originalSource))
			return new RoslynEncSpliceResult(false, null, "Original source is empty.");
		if (string.IsNullOrWhiteSpace(editedMethodCSharp))
			return new RoslynEncSpliceResult(false, null, "Edited method decompilation is empty.");
		if (string.IsNullOrWhiteSpace(methodName))
			return new RoslynEncSpliceResult(false, null, "The edited method name is empty.");
		try
		{
			var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
			var originalTree = CSharpSyntaxTree.ParseText(SourceText.From(originalSource, Encoding.UTF8), parseOptions, sourcePath);
			// Decompiled method output is a single member; wrap it in a synthetic type so it parses.
			string wrapped = "class __EnCMethodContainer\n{\n" + editedMethodCSharp + "\n}";
			var editedTree = CSharpSyntaxTree.ParseText(SourceText.From(wrapped, Encoding.UTF8), parseOptions, sourcePath);
			var editedMethod = editedTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
			if (editedMethod is null)
				return new RoslynEncSpliceResult(false, null, "Decompiled edited method did not contain a method declaration.");
			if (editedMethod.Body is null && editedMethod.ExpressionBody is null)
				return new RoslynEncSpliceResult(false, null, "Decompiled edited method has no body.");

			var originalRoot = originalTree.GetRoot();
			var candidates = originalRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
				.Where(m => string.Equals(m.Identifier.Text, methodName, StringComparison.Ordinal) &&
					m.ParameterList.Parameters.Count == parameterCount &&
					(OriginalMethodMatchesType(m, containingTypeName)))
				.ToList();
			if (candidates.Count == 0)
				return new RoslynEncSpliceResult(false, null,
					$"Source file '{sourcePath}' has no method '{methodName}' with {parameterCount} parameter(s).");
			if (candidates.Count > 1)
			{
				candidates = candidates.Where(m =>
					containingTypeName is not null &&
					m.Ancestors().OfType<TypeDeclarationSyntax>().Any(t =>
						string.Equals(t.Identifier.Text, containingTypeName, StringComparison.Ordinal) ||
						containingTypeName.EndsWith("." + t.Identifier.Text, StringComparison.Ordinal))).ToList();
				if (candidates.Count != 1)
					return new RoslynEncSpliceResult(false, null,
						$"Source file '{sourcePath}' has multiple methods named '{methodName}' with {parameterCount} parameter(s).");
			}

			var oldMethod = candidates[0];
			MethodDeclarationSyntax replacement;
			if (editedMethod.Body is not null)
			{
				replacement = oldMethod
					.WithBody(editedMethod.Body)
					.WithExpressionBody(null)
					.WithSemicolonToken(default);
			}
			else
			{
				replacement = oldMethod
					.WithBody(null)
					.WithExpressionBody(editedMethod.ExpressionBody)
					.WithSemicolonToken(editedMethod.SemicolonToken);
			}
			var newRoot = originalRoot.ReplaceNode(oldMethod, replacement);
			return new RoslynEncSpliceResult(true, newRoot.ToFullString(), null);
		}
		catch (Exception ex)
		{
			return new RoslynEncSpliceResult(false, null, $"Splicing the edited method body failed: {ex.Message}");
		}
	}

	private static bool OriginalMethodMatchesType(MethodDeclarationSyntax method, string? containingTypeName)
	{
		if (string.IsNullOrWhiteSpace(containingTypeName))
			return true;
		string? simple = containingTypeName;
		int dot = simple.LastIndexOf('.');
		if (dot >= 0)
			simple = simple[(dot + 1)..];
		return method.Ancestors().OfType<TypeDeclarationSyntax>().Any(t =>
			string.Equals(t.Identifier.Text, simple, StringComparison.Ordinal));
	}

	public static RoslynEncDeltaResult BuildDelta(RoslynEncSourceEditRequest request, CancellationToken cancellationToken = default)
	{
		if (request is null)
			return new RoslynEncDeltaResult(false, null, "No EnC request was supplied.");
		if (string.IsNullOrWhiteSpace(request.ModulePath) || !File.Exists(request.ModulePath))
			return new RoslynEncDeltaResult(false, null, $"EnC baseline module '{request.ModulePath}' was not found on disk.");
		if (string.IsNullOrEmpty(request.SourcePath))
			return new RoslynEncDeltaResult(false, null, "EnC requires the source file path of the edited method.");
		if (string.Equals(request.OriginalSource, request.EditedSource, StringComparison.Ordinal))
			return new RoslynEncDeltaResult(false, null, "No source edit was provided for Edit and Continue.");

		try
		{
			OutputKind outputKind = request.OutputKind ?? DetectOutputKind(request.ModulePath);
			var references = CreateReferences(request.ModulePath, request.ReferencePaths);
			if (references.Count == 0)
				return new RoslynEncDeltaResult(false, null, "EnC could not resolve any metadata references for the baseline compilation.");

			var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
			SyntaxTree Parse(string text) => CSharpSyntaxTree.ParseText(
				SourceText.From(text, Encoding.UTF8),
				parseOptions,
				request.SourcePath);
			var options = new CSharpCompilationOptions(
				outputKind,
				optimizationLevel: request.OptimizationLevel,
				allowUnsafe: true,
				deterministic: true,
				concurrentBuild: false);

			string assemblyName = Path.GetFileNameWithoutExtension(request.ModulePath);
			var originalTree = Parse(request.OriginalSource);
			var editedTree = Parse(request.EditedSource);
			var originalCompilation = CSharpCompilation.Create(assemblyName, new[] { originalTree }, references, options);
			var editedCompilation = CSharpCompilation.Create(assemblyName, new[] { editedTree }, references, options);

			string? diagnostics = GetCompilationErrors(originalCompilation, "baseline");
			if (diagnostics is not null)
				return new RoslynEncDeltaResult(false, null, diagnostics);
			diagnostics = GetCompilationErrors(editedCompilation, "edited");
			if (diagnostics is not null)
				return new RoslynEncDeltaResult(false, null, diagnostics);

			var oldRoot = originalTree.GetRoot(cancellationToken);
			var newRoot = editedTree.GetRoot(cancellationToken);
			if (!string.Equals(NormalizeForStructureComparison(oldRoot), NormalizeForStructureComparison(newRoot), StringComparison.Ordinal))
			{
				return new RoslynEncDeltaResult(false, null,
					"Edit and Continue currently supports method-body edits only; changes to signatures, types, fields, usings, attributes or new members are unsupported.");
			}

			var oldModel = originalCompilation.GetSemanticModel(originalTree);
			var newModel = editedCompilation.GetSemanticModel(editedTree);
			var oldMethods = CollectMethods(oldRoot, oldModel, out var oldErrors);
			var newMethods = CollectMethods(newRoot, newModel, out var newErrors);
			if (oldErrors is not null || newErrors is not null)
				return new RoslynEncDeltaResult(false, null, oldErrors ?? newErrors);

			var semanticEdits = new List<SemanticEdit>();
			foreach (var pair in newMethods)
			{
				if (!oldMethods.TryGetValue(pair.Key, out var oldMethod))
					return new RoslynEncDeltaResult(false, null,
						$"Edit and Continue cannot add method '{pair.Value.Symbol.ToDisplayString()}' (new methods/types are unsupported in this single-method body edit path).");
				if (!MethodSignatureEquivalent(oldMethod.Syntax, pair.Value.Syntax))
					return new RoslynEncDeltaResult(false, null,
						$"Edit and Continue cannot change the signature of '{pair.Value.Symbol.ToDisplayString()}'.");
				if (!BodyEquivalent(oldMethod.Syntax, pair.Value.Syntax))
				{
					var edit = new SemanticEdit(SemanticEditKind.Update, oldMethod.Symbol, pair.Value.Symbol);
					semanticEdits.Add(edit);
				}
			}
			foreach (var oldPair in oldMethods)
			{
				if (!newMethods.ContainsKey(oldPair.Key))
					return new RoslynEncDeltaResult(false, null,
						$"Edit and Continue cannot remove method '{oldPair.Value.Symbol.ToDisplayString()}'.");
			}
			if (semanticEdits.Count == 0)
				return new RoslynEncDeltaResult(false, null, "No method body changes were found for Edit and Continue.");

			ModuleMetadata moduleMetadata;
			MemoryStream? baselinePeStream = null;
			MemoryStream? baselinePdbStream = null;
			try
			{
				// Prefer the real debuggee module metadata: CoreCLR's metadata delta apply checks
				// that the delta MVID matches the loaded module's MVID.
				if (File.Exists(request.ModulePath))
				{
					moduleMetadata = ModuleMetadata.CreateFromFile(request.ModulePath);
				}
				else
				{
					baselinePeStream = new MemoryStream();
					baselinePdbStream = new MemoryStream();
					var baselineEmit = originalCompilation.Emit(
						baselinePeStream,
						baselinePdbStream,
						options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
						cancellationToken: cancellationToken);
					if (!baselineEmit.Success)
						return new RoslynEncDeltaResult(false, null,
							"EnC baseline emit failed: " + FormatDiagnostics(baselineEmit.Diagnostics));
					moduleMetadata = ModuleMetadata.CreateFromImage(baselinePeStream.ToArray());
				}

				var baseline = EmitBaseline.CreateInitialBaseline(
					originalCompilation,
					moduleMetadata,
					debugInformationProvider: _ => default,
					localSignatureProvider: _ => default,
					hasPortableDebugInformation: true);

				using var metadataStream = new MemoryStream();
				using var ilStream = new MemoryStream();
				using var pdbStream = new MemoryStream();
				var updatedMethods = new List<MethodDefinitionHandle>();
#pragma warning disable CS0618 // EmitDifferenceResult.UpdatedMethods supersedes the collection overload; the collection overload is used for broad Roslyn compatibility.
				EmitDifferenceResult diff = editedCompilation.EmitDifference(
					baseline,
					semanticEdits,
					metadataStream,
					ilStream,
					pdbStream,
					updatedMethods,
					cancellationToken);
#pragma warning restore CS0618
				if (!diff.Success)
					return new RoslynEncDeltaResult(false, null,
						"Roslyn EmitDifference failed: " + FormatDiagnostics(diff.Diagnostics));
				if (metadataStream.Length == 0 || ilStream.Length == 0 || pdbStream.Length == 0)
					return new RoslynEncDeltaResult(false, null,
						$"Roslyn EmitDifference produced an incomplete delta (metadata={metadataStream.Length}, il={ilStream.Length}, pdb={pdbStream.Length}).");

				string moduleFileName = !string.IsNullOrWhiteSpace(request.ModuleFileName)
					? Path.GetFileName(request.ModuleFileName!)
					: Path.GetFileName(request.ModulePath);
				var managedEdit = new DebugManagedEdit(
					MethodToken: 0,
					Module: moduleFileName,
					MetadataDelta: metadataStream.ToArray(),
					IlDelta: ilStream.ToArray(),
					PdbDelta: pdbStream.ToArray());
				return new RoslynEncDeltaResult(true, managedEdit, null);
			}
			finally
			{
				baselinePeStream?.Dispose();
				baselinePdbStream?.Dispose();
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new RoslynEncDeltaResult(false, null, $"Roslyn EnC delta generation failed: {ex.Message}");
		}
	}

	private static string? GetCompilationErrors(CSharpCompilation compilation, string stage)
	{
		var errors = compilation.GetDiagnostics()
			.Where(d => d.Severity == DiagnosticSeverity.Error)
			.ToList();
		if (errors.Count == 0)
			return null;
		return $"EnC {stage} compilation failed: " + string.Join("; ", errors.Take(8).Select(d => d.ToString()));
	}

	private static string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics) =>
		string.Join("; ", diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(8).Select(d => d.ToString()));

	private static List<MetadataReference> CreateReferences(string modulePath, IReadOnlyList<string>? referencePaths)
	{
		var result = new List<MetadataReference>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		void Add(string path)
		{
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
				return;
			string full = Path.GetFullPath(path);
			if (seen.Add(full))
				result.Add(MetadataReference.CreateFromFile(full));
		}
		if (referencePaths is { Count: > 0 })
		{
			foreach (string path in referencePaths)
				Add(path);
			if (result.Count > 0)
				return result;
		}

		var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
		var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string path in tpa)
		{
			string name = Path.GetFileNameWithoutExtension(path);
			if (!string.IsNullOrEmpty(name))
				byName.TryAdd(name, path);
		}
		byName.TryAdd("System.Private.CoreLib", typeof(object).Assembly.Location);
		Add(typeof(object).Assembly.Location);

		// Reference the assemblies the debuggee module itself references, resolved from the
		// runtime's trusted platform list, plus the System.* set used by typical console apps.
		var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "System.Runtime", "System.Console", "System.Private.CoreLib" };
		try
		{
			using var stream = File.OpenRead(modulePath);
			using var pe = new PEReader(stream);
			if (pe.HasMetadata)
			{
				var reader = pe.GetMetadataReader();
				foreach (var handle in reader.AssemblyReferences)
				{
					var reference = reader.GetAssemblyReference(handle);
					string name = reader.GetString(reference.Name);
					if (!string.IsNullOrEmpty(name))
						wanted.Add(name);
				}
			}
		}
		catch
		{
			// Metadata reading failures fall back to the standard System.* reference set.
		}
		foreach (string name in wanted)
		{
			if (byName.TryGetValue(name, out string? path))
				Add(path);
		}
		foreach (string path in tpa)
		{
			string fileName = Path.GetFileName(path);
			if (fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
				fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
				fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase))
				Add(path);
		}
		return result;
	}

	private static OutputKind DetectOutputKind(string modulePath)
	{
		try
		{
			using var stream = File.OpenRead(modulePath);
			using var pe = new PEReader(stream);
			if (pe.HasMetadata && pe.PEHeaders.CorHeader is { } header)
				return header.EntryPointTokenOrRelativeVirtualAddress != 0
					? OutputKind.ConsoleApplication
					: OutputKind.DynamicallyLinkedLibrary;
		}
		catch
		{
			// Fall back to a library if the PE header cannot be read.
		}
		return OutputKind.DynamicallyLinkedLibrary;
	}

	private static string NormalizeForStructureComparison(SyntaxNode root)
	{
		var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>().ToList();
		var normalized = root.ReplaceNodes(methods, (_, rewritten) =>
			rewritten.WithBody(SyntaxFactory.Block()).WithExpressionBody(null).WithSemicolonToken(default));
		return normalized.ToFullString().Replace("\r\n", "\n", StringComparison.Ordinal);
	}

	private static Dictionary<string, (IMethodSymbol Symbol, MethodDeclarationSyntax Syntax)> CollectMethods(
		SyntaxNode root,
		SemanticModel model,
		out string? error)
	{
		error = null;
		var result = new Dictionary<string, (IMethodSymbol Symbol, MethodDeclarationSyntax Syntax)>(StringComparer.Ordinal);
		foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
		{
			var symbol = model.GetDeclaredSymbol(method) as IMethodSymbol;
			if (symbol is null)
			{
				error = $"EnC could not resolve the method symbol for '{method.Identifier.Text}'.";
				return result;
			}
			string key = MethodKey(symbol);
			if (!result.TryAdd(key, (symbol, method)))
			{
				error = $"EnC found duplicate method key '{key}'.";
				return result;
			}
		}
		return result;
	}

	private static string MethodKey(IMethodSymbol method)
	{
		string type = method.ContainingType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "";
		string parameters = string.Join(",", method.Parameters.Select(p =>
			p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
		return $"{type}::{method.Name}`{method.Arity}({parameters})";
	}

	private static bool MethodSignatureEquivalent(MethodDeclarationSyntax oldMethod, MethodDeclarationSyntax newMethod)
	{
		if (!string.Equals(oldMethod.Identifier.Text, newMethod.Identifier.Text, StringComparison.Ordinal))
			return false;
		if (!string.Equals(oldMethod.ReturnType.ToString(), newMethod.ReturnType.ToString(), StringComparison.Ordinal))
			return false;
		if (!string.Equals(oldMethod.ParameterList.ToString(), newMethod.ParameterList.ToString(), StringComparison.Ordinal))
			return false;
		if (!string.Equals(oldMethod.TypeParameterList?.ToString() ?? "", newMethod.TypeParameterList?.ToString() ?? "", StringComparison.Ordinal))
			return false;
		if (!string.Equals(oldMethod.ConstraintClauses.ToString(), newMethod.ConstraintClauses.ToString(), StringComparison.Ordinal))
			return false;
		if (!string.Equals(oldMethod.Modifiers.ToString(), newMethod.Modifiers.ToString(), StringComparison.Ordinal))
			return false;
		return true;
	}

	private static bool BodyEquivalent(MethodDeclarationSyntax oldMethod, MethodDeclarationSyntax newMethod)
	{
		if (oldMethod.Body is null || newMethod.Body is null)
		{
			if (!(oldMethod.Body is null && newMethod.Body is null))
				return false;
		}
		else if (!oldMethod.Body.IsEquivalentTo(newMethod.Body, topLevel: false))
		{
			return false;
		}
		if (oldMethod.ExpressionBody is null || newMethod.ExpressionBody is null)
		{
			if (!(oldMethod.ExpressionBody is null && newMethod.ExpressionBody is null))
				return false;
		}
		else if (!oldMethod.ExpressionBody.IsEquivalentTo(newMethod.ExpressionBody, topLevel: false))
		{
			return false;
		}
		return true;
	}
}
