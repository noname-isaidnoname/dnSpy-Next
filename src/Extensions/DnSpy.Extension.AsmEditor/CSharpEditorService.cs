using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.AsmEditor.FastMetadata;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Decompiles loaded-assembly types to editable C#, compiles the edited documents with Roslyn and
/// merges the compiled metadata/IL back into the loaded dnlib module in place.
/// </summary>
public sealed partial class CSharpEditorService : ICSharpEditorService
{
	private const string DefaultSourceFileName = "main.cs";
	private const string MergeErrorId = "CSED0002";
	private const string DuplicateTypeErrorId = "CSED0001";
	private const string NoTypesErrorId = "CSED0004";

	private static readonly Lazy<IReadOnlyList<(string Name, Version Version, MetadataReference Reference, string Path)>> TrustedPlatformReferences =
		new(LoadTrustedPlatformReferences, LazyThreadSafetyMode.ExecutionAndPublication);

	private static readonly CSharpParseOptions ParseOptions = new(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest);

	private static readonly string[] CommonFrameworkReferenceNames =
	[
		"System.Runtime", "System.Private.CoreLib", "netstandard", "System.Collections", "System.Linq",
		"System.Threading", "System.Threading.Tasks", "System.Runtime.Extensions", "System.Console",
		"System.Text.RegularExpressions", "System.Collections.Concurrent", "System.Memory",
	];

	/// <summary>Options used when a compile/completion request does not pass explicit options.</summary>
	public CSharpCompileOptions DefaultCompileOptions { get; set; } = CSharpCompileOptions.Default;

	/// <summary>Decompiler preferences used when creating editable C# source.</summary>
	public DecompilerPreferences DecompilerPreferences { get; set; } = new();

	public CSharpSourceDocument CreateTypeSource(LoadedAssembly assembly, int typeToken, int? focusMemberToken = null, int memberLineOffset = 0)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		int lineOffset = Math.Max(0, memberLineOffset);
		var targetType = ResolveType(assembly, typeToken, out var tokenMember);
		IMDTokenProvider? focusMember = tokenMember;
		if (focusMemberToken.HasValue && TryResolveToken(assembly.Module, focusMemberToken.Value, out var explicitFocus) &&
			explicitFocus is MethodDef or FieldDef or PropertyDef or EventDef)
		{
			focusMember = explicitFocus;
		}

		var typeTokenRaw = unchecked((int)targetType.MDToken.Raw);
		string decompiledText;
		try
		{
			decompiledText = DecompileTypeCSharp(assembly, targetType);
		}
		catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
		{
			var typeName = CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType);
			throw new InvalidOperationException($"Failed to decompile type '{typeName}' (0x{typeTokenRaw:X8}): {ex.Message}", ex);
		}
		var text = SanitizeDecompilerArtifacts(NormalizeLineEndings(decompiledText));
		if (string.IsNullOrWhiteSpace(text))
		{
			var typeName = CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType);
			throw new InvalidOperationException($"Decompilation of type '{typeName}' (0x{typeTokenRaw:X8}) produced no source.");
		}
		var withTokens = DecompilerPreferences.ShowTokenAndRvaComments;

		var (targetLine, targetColumn) = focusMember is null
			? (1, 1)
			: FindMemberPosition(text, targetType, focusMember);
		int declarationStartRawLine = 0;
		if (lineOffset > 0 && focusMember is not null)
			declarationStartRawLine = FindMemberDeclarationStartLine(text, targetType, focusMember);

		// Edit Method (C#): show the baseline-style partial-class skeleton (usings + namespace +
		// partial type header + target method). The rest of the type is supplied as hidden
		// main.g.cs context during compilation so existing private members stay usable.
		if (focusMember is MethodDef focusMethod &&
			TryCreateMethodPartialSource(text, targetType, focusMethod, targetLine, out var methodSource, out var methodContext, out var methodLine, out var methodColumn))
		{
			if (withTokens)
			{
				var skeletonComments = DecompilerTokenComments.InjectCSharp(methodSource, assembly.Module, targetType);
				methodSource = skeletonComments.Text;
				methodLine = skeletonComments.MapLine(methodLine);
				methodContext = DecompilerTokenComments.InjectCSharp(methodContext, assembly.Module, targetType).Text;
			}
			if (lineOffset > 0)
			{
				methodLine = ClampLine(methodSource, methodLine + lineOffset);
				methodColumn = GetLeadingWhitespaceColumn(methodSource, methodLine);
			}
			return new CSharpSourceDocument(DefaultSourceFileName, methodSource, methodLine, methodColumn, methodContext, ContextFileName);
		}
		if (withTokens)
		{
			var application = DecompilerTokenComments.InjectCSharp(text, assembly.Module, targetType);
			text = application.Text;
			if (focusMember is not null)
			{
				targetLine = application.MapLine(targetLine);
				if (declarationStartRawLine > 0)
					declarationStartRawLine = application.MapLine(declarationStartRawLine);
			}
		}
		if (lineOffset > 0 && focusMember is not null)
		{
			int baseLine = declarationStartRawLine > 0 ? declarationStartRawLine : targetLine;
			int requestedLine = ClampLine(text, baseLine + lineOffset);
			return new CSharpSourceDocument(DefaultSourceFileName, text, requestedLine, GetLeadingWhitespaceColumn(text, requestedLine));
		}
		return new CSharpSourceDocument(DefaultSourceFileName, text, targetLine, targetColumn);
	}

	/// <summary>Returns the editable assembly-info C# source for Edit Assembly Attributes.</summary>
	public CSharpSourceDocument CreateAssemblySource(LoadedAssembly assembly)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		string text;
		try
		{
			var settings = DecompilerService.CreateSettings(DecompilerPreferences);
			var resolver = new UniversalAssemblyResolver(assembly.Path, false, targetFramework: null, runtimePack: null);
			foreach (var dir in assembly.SearchDirectories)
			{
				if (Directory.Exists(dir))
					resolver.AddSearchDirectory(dir);
			}
			var assemblyDirectory = Path.GetDirectoryName(assembly.Path);
			if (!string.IsNullOrEmpty(assemblyDirectory))
				resolver.AddSearchDirectory(assemblyDirectory);
			var bytes = assembly.GetInMemoryModuleBytes();
			using PEFile peFile = bytes is null
				? new PEFile(assembly.Path)
				: new PEFile(assembly.Path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
			var decompiler = new CSharpDecompiler(peFile, resolver, settings);
			text = decompiler.DecompileModuleAndAssemblyAttributesToString();
		}
		catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
		{
			throw new InvalidOperationException($"Failed to decompile assembly info: {ex.Message}", ex);
		}
		text = SanitizeDecompilerArtifacts(NormalizeLineEndings(text ?? ""));
		// RefSafetyRules is compiler-reserved and cannot be reapplied in source (CS8335).
		text = string.Join("\n", text.Split('\n').Where(line =>
			!line.Contains("RefSafetyRules", StringComparison.Ordinal)));
		// KeepAllAttributes semantics: the decompiler prints assembly/module attributes and
		// declarative security attributes. Explicitly include exported/type-forwarded types when
		// the decompiler output does not already contain them.
		try
		{
			var module = assembly.Module;
			var lines = new List<string>();
			var existing = text;
			foreach (var et in module.ExportedTypes)
			{
				var fullName = (et.FullName ?? "").Replace('/', '+').Trim();
				if (fullName.Length == 0)
					continue;
				if (existing.Contains("TypeForwardedTo", StringComparison.Ordinal) &&
					existing.Contains(fullName.Replace('+', '.'), StringComparison.Ordinal))
					continue;
				lines.Add($"[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(global::{fullName.Replace('+', '.')}))]");
			}
			if (lines.Count > 0)
			{
				var sb = new StringBuilder();
				if (!string.IsNullOrWhiteSpace(existing))
				{
					sb.AppendLine(existing.TrimEnd());
					sb.AppendLine();
				}
				else
				{
					sb.AppendLine("using System.Runtime.CompilerServices;");
					sb.AppendLine();
				}
				foreach (var line in lines)
					sb.AppendLine(line);
				text = sb.ToString();
			}
		}
		catch
		{
			// best effort for exported types
		}
		if (string.IsNullOrWhiteSpace(text))
			text = "// Assembly attributes" + Environment.NewLine;
		return new CSharpSourceDocument(DefaultSourceFileName, text, 1, 1);
	}

	/// <summary>Compiles assembly-info source and replaces assembly/module attributes, declsecs and exported types.</summary>
	public async Task<CSharpCompileResult> CompileAndApplyAssemblyAsync(
		LoadedAssembly assembly,
		IReadOnlyList<CSharpSourceDocument> documents,
		CancellationToken cancellationToken = default,
		CSharpCompileOptions? options = null)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: false, cancellationToken, 0, options ?? DefaultCompileOptions ?? CSharpCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;
		try
		{
			ApplyCompiledAssemblyInfo(assembly, compileResult.AssemblyBytes);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CreateFailureResult(MergeErrorId, $"Failed to apply assembly attributes: {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	internal static void ApplyCompiledAssemblyInfo(LoadedAssembly assembly, byte[] compiledBytes)
	{
		using var compiledModule = LoadCompiledModule(compiledBytes);
		var compiledAssembly = compiledModule.Assembly;
		var currentBytes = GetCurrentModuleBytes(assembly);
		using var clone = LoadCompiledModule(currentBytes);
		var cloneAssembly = clone.Assembly ?? throw new InvalidOperationException("The target module has no assembly manifest.");
		var importer = new Importer(clone, ImporterOptions.TryToUseExistingAssemblyRefs);

		// Module attributes. Preserve compiler-reserved RefSafetyRules from the original module.
		var preservedRefSafety = clone.CustomAttributes.Where(ca => string.Equals(ca.TypeFullName, "System.Runtime.CompilerServices.RefSafetyRulesAttribute", StringComparison.Ordinal)).ToList();
		clone.CustomAttributes.Clear();
		ImportCustomAttributes(clone, importer, compiledModule.CustomAttributes, clone.CustomAttributes);
		RemoveDuplicateCustomAttributes(clone.CustomAttributes, "System.Security.UnverifiableCodeAttribute");
		foreach (var ca in preservedRefSafety)
			clone.CustomAttributes.Add(ca);

		if (compiledAssembly is not null)
		{
			// Assembly attributes.
			cloneAssembly.CustomAttributes.Clear();
			ImportCustomAttributes(clone, importer, compiledAssembly.CustomAttributes, cloneAssembly.CustomAttributes);
			RemoveDuplicateCustomAttributes(cloneAssembly.CustomAttributes, "System.Security.UnverifiableCodeAttribute");
			// Assembly declarative security.
			cloneAssembly.DeclSecurities.Clear();
			foreach (var ds in compiledAssembly.DeclSecurities)
				ImportDeclSecurity(clone, importer, ds, cloneAssembly.DeclSecurities);
			RemoveDuplicateSecurityPermissionAttributes(cloneAssembly.DeclSecurities);
		}

		// Exported / type-forwarded types replace the target list.
		clone.ExportedTypes.Clear();
		var exportedMap = new Dictionary<dnlib.DotNet.ExportedType, dnlib.DotNet.ExportedType>();
		foreach (var et in compiledModule.ExportedTypes)
		{
			var copy = clone.UpdateRowId(new ExportedTypeUser(clone, et.TypeDefId, et.TypeNamespace, et.Name, et.Attributes, null));
			clone.ExportedTypes.Add(copy);
			exportedMap[et] = copy;
		}
		foreach (var kv in exportedMap)
		{
			var impl = kv.Key.Implementation;
			switch (impl)
			{
			case null:
				break;
			case AssemblyRef asmRef:
				kv.Value.Implementation = FindOrCreateAssemblyRef(clone, asmRef);
				break;
			case FileDef file:
				kv.Value.Implementation = clone.UpdateRowId(new FileDefUser(file.Name, file.Flags, file.HashValue ?? Array.Empty<byte>()));
				break;
			case dnlib.DotNet.ExportedType decl when exportedMap.TryGetValue(decl, out var mappedDecl):
				kv.Value.Implementation = mappedDecl;
				break;
			}
		}

		var editedBytes = SerializeModule(clone);
		// Validate by loading the serialized bytes before touching the live assembly.
		using (var check = LoadCompiledModule(editedBytes))
		{
			_ = check.Assembly;
		}
		assembly.ReplaceEditedModule(editedBytes);
	}

	private static void RemoveDuplicateCustomAttributes(IList<dnlib.DotNet.CustomAttribute> attributes, string fullName)
	{
		var found = false;
		for (var i = 0; i < attributes.Count; i++)
		{
			if (!string.Equals(attributes[i].TypeFullName, fullName, StringComparison.Ordinal))
				continue;
			if (!found)
			{
				found = true;
				continue;
			}
			attributes.RemoveAt(i);
			i--;
		}
	}

	private static void RemoveDuplicateSecurityPermissionAttributes(IList<DeclSecurity> declSecs)
	{
		foreach (var ds in declSecs)
		{
			if (ds.Action != SecurityAction.RequestMinimum)
				continue;
			var found = false;
			var list = ds.SecurityAttributes;
			for (var i = 0; i < list.Count; i++)
			{
				if (!string.Equals(list[i].TypeFullName, "System.Security.Permissions.SecurityPermissionAttribute", StringComparison.Ordinal))
					continue;
				if (!found)
				{
					found = true;
					continue;
				}
				list.RemoveAt(i);
				i--;
			}
		}
	}

	private static void ImportCustomAttributes(ModuleDef target, Importer importer, IList<dnlib.DotNet.CustomAttribute> source, IList<dnlib.DotNet.CustomAttribute> dst)
	{
		foreach (var ca in source)
		{
			try
			{
				ICustomAttributeType? ctor = null;
				if (ca.Constructor is MemberRef mr)
					ctor = target.UpdateRowId(importer.Import(mr)) as ICustomAttributeType;
				else if (ca.Constructor is MethodDef md)
					ctor = md.Module == target ? md : importer.Import(md) as ICustomAttributeType;
				else if (ca.Constructor is MethodSpec ms)
					ctor = target.UpdateRowId(importer.Import(ms)) as ICustomAttributeType;
				if (ctor is null)
					continue;
				var raw = ca.RawData;
				if (raw is { Length: > 0 })
				{
					dst.Add(new dnlib.DotNet.CustomAttribute(ctor, raw));
				}
				else
				{
					var args = new List<CAArgument>();
					foreach (var arg in ca.ConstructorArguments)
					{
						var argType = importer.Import(arg.Type);
						var value = ImportCaValue(target, importer, arg.Value);
						args.Add(new CAArgument(argType, value));
					}
					var named = new List<CANamedArgument>();
					foreach (var na in ca.NamedArguments)
					{
						var naType = importer.Import(na.Type);
						var value = ImportCaValue(target, importer, na.Argument is { } caArg ? caArg.Value : na.Value);
						named.Add(new CANamedArgument(na.IsField, naType, na.Name, new CAArgument(naType, value)));
					}
					dst.Add(new dnlib.DotNet.CustomAttribute(ctor, args, named));
				}
			}
			catch
			{
				// skip attributes that cannot be imported
			}
		}
	}

	private static object? ImportCaValue(ModuleDef target, Importer importer, object? value)
	{
		switch (value)
		{
		case null:
			return null;
		case TypeSig ts:
			return importer.Import(ts);
		case ITypeDefOrRef tdr:
			return importer.Import(tdr);
		case IList<CAArgument> list:
			var result = new List<CAArgument>(list.Count);
			foreach (var item in list)
			{
				var type = importer.Import(item.Type);
				result.Add(new CAArgument(type, ImportCaValue(target, importer, item.Value)));
			}
			return result;
		default:
			return value;
		}
	}

	private static void ImportDeclSecurity(ModuleDef target, Importer importer, DeclSecurity source, IList<DeclSecurity> dst)
	{
		try
		{
			var attrs = new List<SecurityAttribute>();
			foreach (var sa in source.SecurityAttributes)
			{
				if (sa.AttributeType is null)
					continue;
				var type = importer.Import(sa.AttributeType);
				if (type is null)
					continue;
				var copy = new SecurityAttribute(type);
				foreach (var na in sa.NamedArguments)
				{
					if (na.Type is null)
						continue;
					var sig = importer.Import(na.Type);
					if (sig is null)
						continue;
					object? value = na.Value;
					if (value is ITypeDefOrRef tdr)
						value = importer.Import(tdr);
					copy.NamedArguments.Add(new CANamedArgument(na.IsField, sig, na.Name, new CAArgument(sig, value)));
				}
				attrs.Add(copy);
			}
			var ds = target.UpdateRowId(new DeclSecurityUser(source.Action, attrs));
			dst.Add(ds);
		}
		catch
		{
			// skip malformed declaration
		}
	}

	private static AssemblyRef FindOrCreateAssemblyRef(ModuleDef target, IAssembly source)
	{
		var existing = target.GetAssemblyRefs().FirstOrDefault(r =>
			string.Equals(r.Name?.String, source.Name?.String, StringComparison.Ordinal) &&
			(r.Version?.ToString() ?? "") == (source.Version?.ToString() ?? ""));
		if (existing is not null)
			return existing;
		PublicKeyBase pk = source.PublicKeyOrToken is PublicKey publicKey ? publicKey.Token : source.PublicKeyOrToken ?? new PublicKeyToken();
		return target.UpdateRowId(new AssemblyRefUser(source.Name, source.Version, pk, source.Culture ?? ""));
	}

	private static int ClampLine(string text, int lineNumber)
	{
		int lineCount = Math.Max(1, text.Split('\n').Length);
		return Math.Clamp(lineNumber, 1, lineCount);
	}

	private static int GetLeadingWhitespaceColumn(string text, int lineNumber)
	{
		var lines = text.Split('\n');
		if (lineNumber < 1 || lineNumber > lines.Length)
			return 1;
		var line = lines[lineNumber - 1];
		int leading = 0;
		while (leading < line.Length && char.IsWhiteSpace(line[leading]))
			leading++;
		return leading + 1;
	}

	private static int FindMemberDeclarationStartLine(string text, TypeDef targetType, IMDTokenProvider member)
	{
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, ParseOptions);
			var root = tree.GetRoot();
			var targetSimpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
			var matchingTypes = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
				.Where(t => t.Identifier.ValueText == targetSimpleName)
				.ToList();
			if (matchingTypes.Count == 0)
				matchingTypes = root.DescendantNodes().OfType<TypeDeclarationSyntax>().ToList();
			foreach (var typeDeclaration in matchingTypes)
			{
				foreach (var syntaxMember in typeDeclaration.Members)
				{
					if (GetMemberIdentifierToken(syntaxMember, targetType, targetSimpleName, member) == default)
						continue;
					return tree.GetLineSpan(syntaxMember.Span).StartLinePosition.Line + 1;
				}
			}
		}
		catch
		{
			// fall back to the focused member position
		}
		return FindMemberPosition(text, targetType, member).Line;
	}

	private const string ContextFileName = "main.g.cs";

	/// <summary>Creates a partial class skeleton for Add Class Members (C#) with hidden context.</summary>
	public CSharpSourceDocument CreateAddMembersSource(LoadedAssembly assembly, int typeToken)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var targetType = ResolveType(assembly, typeToken, out _);
		var decompiledText = DecompileTypeCSharp(assembly, targetType);
		var text = SanitizeDecompilerArtifacts(NormalizeLineEndings(decompiledText));
		if (string.IsNullOrWhiteSpace(text))
			throw new InvalidOperationException($"Decompilation of type '{CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType)}' produced no source.");
		var root = CSharpSyntaxTree.ParseText(text, ParseOptions).GetRoot();
		var typeDecl = FindEditableTypeDeclaration(root, targetType);
		var withTokens = DecompilerPreferences.ShowTokenAndRvaComments;
		if (typeDecl is null)
		{
			var fallback = withTokens ? DecompilerTokenComments.InjectCSharp(text, assembly.Module, targetType).Text : text;
			var fallbackContext = MakeTypePartial(text, targetType) ?? text;
			if (withTokens)
				fallbackContext = DecompilerTokenComments.InjectCSharp(fallbackContext, assembly.Module, targetType).Text;
			return new CSharpSourceDocument(DefaultSourceFileName, fallback, 1, 1, fallbackContext, ContextFileName);
		}

		var skeleton = BuildPartialTypeSource(root, typeDecl, memberText: null, out var bodyLine);
		var context = MakeTypePartial(text, targetType) ?? text;
		if (withTokens)
		{
			var skeletonComments = DecompilerTokenComments.InjectCSharp(skeleton, assembly.Module, targetType);
			skeleton = skeletonComments.Text;
			bodyLine = skeletonComments.MapLine(bodyLine);
			context = DecompilerTokenComments.InjectCSharp(context, assembly.Module, targetType).Text;
		}
		return new CSharpSourceDocument(DefaultSourceFileName, skeleton, bodyLine, 1, context, ContextFileName);
	}

	private static TypeDeclarationSyntax? FindEditableTypeDeclaration(SyntaxNode root, TypeDef targetType)
	{
		var simpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
		return root.DescendantNodes().OfType<TypeDeclarationSyntax>()
			.Where(t => t.Identifier.ValueText == simpleName)
			.FirstOrDefault(t => t.Parent is CompilationUnitSyntax ||
				t.Parent is BaseNamespaceDeclarationSyntax ||
				t.Parent is TypeDeclarationSyntax)
			?? root.DescendantNodes().OfType<TypeDeclarationSyntax>().FirstOrDefault(t => t.Identifier.ValueText == simpleName);
	}

	private static bool TryCreateMethodPartialSource(
		string text,
		TypeDef targetType,
		MethodDef method,
		int suggestedLine,
		out string methodSource,
		out string contextSource,
		out int targetLine,
		out int targetColumn)
	{
		methodSource = "";
		contextSource = "";
		targetLine = 1;
		targetColumn = 1;
		try
		{
			var root = CSharpSyntaxTree.ParseText(text, ParseOptions).GetRoot();
			var typeDecl = FindEditableTypeDeclaration(root, targetType);
			if (typeDecl is null)
				return false;
			// Only top-level (or namespace-nested) types are wrapped in a partial declaration.
			if (typeDecl.Parent is not (CompilationUnitSyntax or BaseNamespaceDeclarationSyntax))
				return false;

			// Locate the member that contains the target member line (this naturally handles
			// methods, constructors, operators, destructors, etc.).
			var linePosition = Math.Clamp(suggestedLine, 1, int.MaxValue);
			MemberDeclarationSyntax? targetMember = null;
			var lines = text.Split('\n');
			var lineOffset = 0;
			for (var i = 0; i < Math.Min(linePosition - 1, lines.Length); i++)
				lineOffset += lines[i].Length + 1;
			foreach (var member in typeDecl.Members)
			{
				if (member.FullSpan.Start <= lineOffset && lineOffset < member.FullSpan.End)
				{
					targetMember = member;
					break;
				}
			}
			if (targetMember is null)
			{
				var simpleName = DisplayFormatter.StripArity(method.Name?.String ?? "");
				targetMember = typeDecl.Members.FirstOrDefault(m =>
					(m is MethodDeclarationSyntax md && md.Identifier.ValueText == simpleName) ||
					(m is ConstructorDeclarationSyntax cd && method.IsConstructor));
			}
			if (targetMember is null)
				return false;

			var memberFull = text.Substring(targetMember.FullSpan.Start, targetMember.FullSpan.Length).Replace("\r\n", "\n");
			var memberSpanText = text.Substring(targetMember.SpanStart, targetMember.Span.Length).Replace("\r\n", "\n");
			var memberBody = TrimOuterBlankLines(memberFull);
			if (memberBody.Length == 0)
				return false;

			methodSource = BuildPartialTypeSource(root, typeDecl, memberBody, out targetLine, out targetColumn, memberSpanText);
			contextSource = BuildContextSourceWithMemberRemoved(text, typeDecl, targetMember);
			if (string.IsNullOrWhiteSpace(contextSource))
				return false;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static string BuildPartialTypeSource(
		SyntaxNode root,
		TypeDeclarationSyntax typeDecl,
		string? memberText,
		out int targetLine)
	{
		return BuildPartialTypeSource(root, typeDecl, memberText, out targetLine, out _, memberText);
	}

	private static string BuildPartialTypeSource(
		SyntaxNode root,
		TypeDeclarationSyntax typeDecl,
		string? memberText,
		out int targetLine,
		out int targetColumn,
		string? searchSnippet = null)
	{
		targetLine = 1;
		targetColumn = 1;
		var sb = new StringBuilder();
		if (root is CompilationUnitSyntax unit)
		{
			foreach (var ext in unit.Externs)
				sb.Append(ext.ToFullString().TrimEnd()).Append('\n');
			foreach (var u in unit.Usings)
				sb.Append(u.ToFullString().TrimEnd()).Append('\n');
		}

		var namespaces = typeDecl.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().ToList();
		var closingBraces = 0;
		foreach (var ns in namespaces)
		{
			var name = ns.Name.ToString();
			if (ns is FileScopedNamespaceDeclarationSyntax)
			{
				sb.Append("namespace ").Append(name).Append(";\n");
			}
			else
			{
				sb.Append("namespace ").Append(name).Append('\n').Append("{\n");
				closingBraces++;
			}
		}

		var indent = new string('\t', closingBraces);
		var header = BuildPartialTypeHeader(typeDecl);
		sb.Append(indent).Append(header).Append('\n');
		sb.Append(indent).Append("{\n");

		var targetFirstLine = "";
		if (!string.IsNullOrWhiteSpace(memberText))
		{
			var normalizedMember = memberText.Replace("\r\n", "\n");
			var memberLines = normalizedMember.Split('\n');
			var memberIndent = indent + "\t";
			var baseIndent = GetCommonIndent(memberLines);
			var snippet = (searchSnippet ?? memberText).Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
			targetFirstLine = snippet.Length > 80 ? snippet[..80] : snippet;
			foreach (var line in memberLines)
			{
				if (string.IsNullOrWhiteSpace(line))
					sb.Append('\n');
				else
					sb.Append(memberIndent).Append(RemoveIndent(line, baseIndent)).Append('\n');
			}
		}
		sb.Append(indent).Append("}\n");
		for (var i = 0; i < closingBraces; i++)
			sb.Append(new string('\t', closingBraces - 1 - i)).Append("}\n");

		var built = sb.ToString();
		// Compute the line of the target member's first line (or the empty body for Add Members).
		if (!string.IsNullOrWhiteSpace(memberText) && targetFirstLine.Length > 0)
		{
			var lines = built.Split('\n');
			var search = targetFirstLine;
			var searchTrim = search.Trim();
			for (var i = 0; i < lines.Length; i++)
			{
				var trimmed = lines[i].Trim();
				if (trimmed.Length == 0)
					continue;
				if (trimmed == searchTrim || trimmed.StartsWith(searchTrim, StringComparison.Ordinal) || searchTrim.StartsWith(trimmed, StringComparison.Ordinal))
				{
					targetLine = i + 1;
					targetColumn = lines[i].Length - lines[i].TrimStart().Length + 1;
					return built;
				}
			}
		}
		// No member text (Add Class Members): place the caret on the empty line inside the braces.
		var builtLines = built.Split('\n');
		var headerEnd = Array.FindIndex(builtLines, l => string.Equals(l.Trim(), "{", StringComparison.Ordinal));
		targetLine = headerEnd >= 0 ? headerEnd + 2 : 1;
		targetColumn = 1;
		return built;
	}

	private static string TrimOuterBlankLines(string text)
	{
		var lines = text.Split('\n');
		var start = 0;
		while (start < lines.Length && string.IsNullOrWhiteSpace(lines[start]))
			start++;
		var end = lines.Length;
		while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
			end--;
		return start >= end ? "" : string.Join("\n", lines[start..end]);
	}

	private static string GetCommonIndent(string[] lines)
	{
		string? common = null;
		foreach (var line in lines)
		{
			if (string.IsNullOrWhiteSpace(line))
				continue;
			var indentLength = 0;
			while (indentLength < line.Length && (line[indentLength] == ' ' || line[indentLength] == '\t'))
				indentLength++;
			var current = line[..indentLength];
			if (common is null)
			{
				common = current;
				continue;
			}
			var shared = 0;
			while (shared < common.Length && shared < current.Length && common[shared] == current[shared])
				shared++;
			common = common[..shared];
			if (common.Length == 0)
				break;
		}
		return common ?? "";
	}

	private static string RemoveIndent(string line, string baseIndent)
	{
		if (baseIndent.Length > 0 && line.StartsWith(baseIndent, StringComparison.Ordinal))
			return line[baseIndent.Length..];
		// Lines indented less than the common base (for example a column-zero
		// preprocessor directive) keep their own indentation intact.
		return line;
	}

	private static string BuildPartialTypeHeader(TypeDeclarationSyntax typeDecl)
	{
		var modifiers = typeDecl.Modifiers
			.Where(m => !m.IsKind(SyntaxKind.PartialKeyword))
			.Select(m => m.Text)
			.ToList();
		modifiers.Add("partial");
		var keyword = typeDecl.Keyword.Text;
		if (typeDecl is RecordDeclarationSyntax record && !record.ClassOrStructKeyword.IsKind(SyntaxKind.None))
			keyword += " " + record.ClassOrStructKeyword.Text;
		var typeParams = typeDecl.TypeParameterList?.ToString() ?? "";
		return string.Join(" ", modifiers) + " " + keyword + " " + typeDecl.Identifier.Text + typeParams;
	}

	private static string? MakeTypePartial(string text, TypeDef targetType)
	{
		try
		{
			var root = CSharpSyntaxTree.ParseText(text, ParseOptions).GetRoot();
			var typeDecl = FindEditableTypeDeclaration(root, targetType);
			if (typeDecl is null)
				return null;
			if (typeDecl.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
				return text;
			return text.Insert(typeDecl.Keyword.SpanStart, "partial ");
		}
		catch
		{
			return null;
		}
	}

	private static string BuildContextSourceWithMemberRemoved(string text, TypeDeclarationSyntax typeDecl, MemberDeclarationSyntax member)
	{
		var updated = text;
		// Remove the member's full span first (offsets are based on the original text), then insert
		// the partial modifier before the type keyword (which precedes the member).
		var start = member.FullSpan.Start;
		var length = member.FullSpan.Length;
		if (start >= 0 && start + length <= updated.Length)
			updated = updated.Remove(start, length);
		if (!typeDecl.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
		{
			var insertAt = typeDecl.Keyword.SpanStart;
			if (insertAt <= updated.Length)
				updated = updated.Insert(insertAt, "partial ");
		}
		return updated;
	}

	private static (int Line, int Column) FindPositionOfText(string haystack, string needle)
	{
		var idx = haystack.IndexOf(needle, StringComparison.Ordinal);
		if (idx < 0)
			return (1, 1);
		var line = 1;
		var lastNl = -1;
		for (var i = 0; i < idx; i++)
		{
			if (haystack[i] == '\n')
			{
				line++;
				lastNl = i;
			}
		}
		return (line, idx - lastNl);
	}

	private static readonly string[] ReadOnlySingleElementListPrefixes =
	[
		"new global::<>z__ReadOnlySingleElementList<",
		"new <>z__ReadOnlySingleElementList<",
	];

	/// <summary>
	/// Rewrites a few compiler-generated collection-expression helper types that ICSharpCode.Decompiler
	/// occasionally leaves in source (they are not valid C#, e.g. <c>new &lt;&gt;z__ReadOnlySingleElementList&lt;T&gt;(x)</c>).
	/// This keeps large classes such as dnSpy.StringSearcher.StringReferencesService editable.
	/// </summary>
	internal static string SanitizeDecompilerArtifacts(string text)
	{
		text = RewriteSingleElementLists(text);
		text = RewriteGenericHelperType(text, "global::<>z__ReadOnlyArray<", "{0}[]");
		text = RewriteGenericHelperType(text, "<>z__ReadOnlyArray<", "{0}[]");
		text = RewriteGenericHelperType(text, "global::<>z__ReadOnlySingleElementList<", "System.Collections.Generic.IReadOnlyList<{0}>");
		text = RewriteGenericHelperType(text, "<>z__ReadOnlySingleElementList<", "System.Collections.Generic.IReadOnlyList<{0}>");
		return text;
	}

	private static string RewriteSingleElementLists(string text)
	{
		foreach (var prefix in ReadOnlySingleElementListPrefixes)
		{
			var searchFrom = 0;
			while (true)
			{
				var idx = text.IndexOf(prefix, searchFrom, StringComparison.Ordinal);
				if (idx < 0)
					break;
				var genericOpen = idx + prefix.Length - 1;
				var genericClose = FindMatchingDelimiter(text, genericOpen, '<', '>');
				if (genericClose < 0 || genericClose + 1 >= text.Length || text[genericClose + 1] != '(')
				{
					searchFrom = idx + prefix.Length;
					continue;
				}
				var argOpen = genericClose + 1;
				var argClose = FindMatchingDelimiter(text, argOpen, '(', ')');
				if (argClose < 0)
				{
					searchFrom = idx + prefix.Length;
					continue;
				}
				var typeArg = text.Substring(genericOpen + 1, genericClose - genericOpen - 1).Trim();
				var argText = text.Substring(argOpen + 1, argClose - argOpen - 1).Trim();
				var replacement = argText.Length == 0
					? $"System.Array.Empty<{typeArg}>()"
					: $"new {typeArg}[] {{ {argText} }}";
				text = text[..idx] + replacement + text[(argClose + 1)..];
				searchFrom = idx + replacement.Length;
			}
		}
		return text;
	}

	private static string RewriteGenericHelperType(string text, string helperPrefix, string template)
	{
		var searchFrom = 0;
		while (true)
		{
			var idx = text.IndexOf(helperPrefix, searchFrom, StringComparison.Ordinal);
			if (idx < 0)
				break;
			var open = idx + helperPrefix.Length - 1;
			var close = FindMatchingDelimiter(text, open, '<', '>');
			if (close < 0)
			{
				searchFrom = idx + helperPrefix.Length;
				continue;
			}
			var typeArg = text.Substring(open + 1, close - open - 1).Trim();
			var replacement = template.Replace("{0}", typeArg);
			text = text[..idx] + replacement + text[(close + 1)..];
			searchFrom = idx + replacement.Length;
		}
		return text;
	}

	internal static int FindMatchingDelimiter(string text, int openIndex, char open, char close)
	{
		if (openIndex < 0 || openIndex >= text.Length || text[openIndex] != open)
			return -1;
		var depth = 0;
		for (var i = openIndex; i < text.Length; i++)
		{
			var c = text[i];
			if (c == '"' || c == '\'')
			{
				// Skip string/char literal (supports escaped and verbatim quotes roughly).
				var verbatim = c == '"' && i > 0 && text[i - 1] == '@';
				i++;
				while (i < text.Length)
				{
					if (verbatim)
					{
						if (text[i] == '"' && i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
						if (text[i] == '"') break;
					}
					else
					{
						if (text[i] == '\\') { i++; }
						else if (text[i] == c) break;
					}
					i++;
				}
				continue;
			}
			if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
			{
				while (i < text.Length && text[i] != '\n') i++;
				continue;
			}
			if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
			{
				i += 2;
				while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
				i++;
				continue;
			}
			if (c == open)
				depth++;
			else if (c == close)
			{
				depth--;
				if (depth == 0)
					return i;
			}
		}
		return -1;
	}

	public CSharpSourceDocument CreateNewTypeSource(string @namespace, string? suggestedName = null) =>
		CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = @namespace ?? "",
			Name = suggestedName ?? "",
		});

	public CSharpSourceDocument CreateNewTypeSource(NewTypeOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var typeName = SanitizeIdentifier(options.Name);
		var ns = (options.Namespace ?? "").Trim();
		var baseType = (options.BaseType ?? "").Trim();
		var lines = new List<string>
		{
			"using System;",
			"using System.Collections.Generic;",
			"using System.Linq;",
			"using System.Threading;",
			"using System.Threading.Tasks;",
			"",
		};
		var indent = ns.Length > 0 ? "\t" : "";
		if (ns.Length > 0)
		{
			lines.Add("namespace " + ns);
			lines.Add("{");
		}

		int headerLineIndex;
		switch (options.Kind)
		{
			case NewTypeKind.Struct:
			{
				var header = indent + GetAccessibility(options.Accessibility) + (options.IsPartial ? "partial " : "") + "struct " + typeName + GetBaseTypeSuffix(baseType);
				headerLineIndex = lines.Count;
				lines.Add(header);
				lines.Add(indent + "{");
				lines.Add(indent + "}");
				break;
			}
			case NewTypeKind.Interface:
			{
				var header = indent + GetAccessibility(options.Accessibility) + (options.IsPartial ? "partial " : "") + "interface " + typeName;
				headerLineIndex = lines.Count;
				lines.Add(header);
				lines.Add(indent + "{");
				lines.Add(indent + "}");
				break;
			}
			case NewTypeKind.Enum:
			{
				var header = indent + GetAccessibility(options.Accessibility) + "enum " + typeName;
				headerLineIndex = lines.Count;
				lines.Add(header);
				lines.Add(indent + "{");
				lines.Add(indent + "\tValue1,");
				lines.Add(indent + "}");
				break;
			}
			case NewTypeKind.Delegate:
			{
				var header = indent + GetAccessibility(options.Accessibility) + "delegate void " + typeName + "();";
				headerLineIndex = lines.Count;
				lines.Add(header);
				break;
			}
			default:
			{
				var header = indent + GetClassModifiers(options) + "class " + typeName + GetBaseTypeSuffix(baseType);
				headerLineIndex = lines.Count;
				lines.Add(header);
				lines.Add(indent + "{");
				lines.Add(indent + "}");
				break;
			}
		}

		if (ns.Length > 0)
			lines.Add("}");

		var text = string.Join("\n", lines) + "\n";
		var leadingWhitespace = lines[headerLineIndex].Length - lines[headerLineIndex].TrimStart().Length;
		return new CSharpSourceDocument(DefaultSourceFileName, text, headerLineIndex + 1, leadingWhitespace + 1);
	}

	private static string GetAccessibility(NewTypeAccessibility accessibility) => accessibility switch
	{
		NewTypeAccessibility.Public => "public ",
		NewTypeAccessibility.Internal => "internal ",
		NewTypeAccessibility.Protected => "protected ",
		NewTypeAccessibility.ProtectedInternal => "protected internal ",
		NewTypeAccessibility.Private => "private ",
		_ => "public ",
	};

	private static string GetClassModifiers(NewTypeOptions options)
	{
		var sb = new StringBuilder();
		sb.Append(GetAccessibility(options.Accessibility));
		if (options.IsStatic)
			sb.Append("static ");
		if (options.IsAbstract)
			sb.Append("abstract ");
		if (options.IsSealed)
			sb.Append("sealed ");
		if (options.IsPartial)
			sb.Append("partial ");
		return sb.ToString();
	}

	private static string GetBaseTypeSuffix(string baseType) =>
		string.IsNullOrEmpty(baseType) ? "" : " : " + baseType;

	private static (string Text, int InsertedLine) InsertTypeTokenComment(string text, TypeDef targetType)
	{
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, ParseOptions);
			var root = tree.GetRoot();
			var simpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
			var decl = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
				.FirstOrDefault(t => t.Identifier.ValueText == simpleName)
				?? root.DescendantNodes().OfType<TypeDeclarationSyntax>().FirstOrDefault();
			int line;
			if (decl is not null)
			{
				line = tree.GetLineSpan(decl.Span).StartLinePosition.Line;
			}
			else
			{
				var lines0 = text.Split('\n');
				line = Array.FindIndex(lines0, l => !string.IsNullOrWhiteSpace(l) && l.Contains(" " + targetType.Name?.String, StringComparison.Ordinal));
				if (line < 0)
					return (text, -1);
			}
			var lines = text.Split('\n');
			if (line < 0 || line >= lines.Length)
				return (text, -1);
			var lineText = lines[line];
			var indentLen = 0;
			while (indentLen < lineText.Length && (lineText[indentLen] == ' ' || lineText[indentLen] == '\t'))
				indentLen++;
			var indent = lineText[..indentLen];
			var token = unchecked((int)targetType.MDToken.Raw);
			var comment = $"{indent}// Token: 0x{token:X8} RID: {token & 0x00FFFFFF}";
			var updated = new List<string>(lines.Length + 1);
			for (int i = 0; i < line; i++)
				updated.Add(lines[i]);
			updated.Add(comment);
			for (int i = line; i < lines.Length; i++)
				updated.Add(lines[i]);
			return (string.Join("\n", updated), line);
		}
		catch
		{
			return (text, -1);
		}
	}

	public async Task<CSharpCompileResult> CompileAsync(
		LoadedAssembly assembly,
		int typeToken,
		IReadOnlyList<CSharpSourceDocument> documents,
		CancellationToken cancellationToken = default,
		CSharpCompileOptions? options = null)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();
		if (typeToken != 0)
			ResolveType(assembly, typeToken, out _);
		return CompileCore(assembly, documents, checkAddTypeConflicts: typeToken == 0, cancellationToken, typeToken, options ?? DefaultCompileOptions ?? CSharpCompileOptions.Default);
	}

	public async Task<CSharpCompileResult> CompileAndApplyAsync(
		LoadedAssembly assembly,
		int typeToken,
		IReadOnlyList<CSharpSourceDocument> documents,
		CancellationToken cancellationToken = default,
		CSharpCompileOptions? options = null)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);

		var targetType = ResolveType(assembly, typeToken, out _);
		var targetFullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType);
		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: false, cancellationToken, typeToken, options ?? DefaultCompileOptions ?? CSharpCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;

		try
		{
			ApplyCompiledModule(assembly, compileResult.AssemblyBytes, targetFullName, isAddTypes: false, documents, targetType: null);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CreateFailureResult(MergeErrorId, $"Failed to merge compiled type '{targetFullName}': {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	public async Task<CSharpCompileResult> CompileAndAddTypesAsync(
		LoadedAssembly assembly,
		IReadOnlyList<CSharpSourceDocument> documents,
		CancellationToken cancellationToken = default,
		CSharpCompileOptions? options = null)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);

		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: true, cancellationToken, 0, options ?? DefaultCompileOptions ?? CSharpCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;

		try
		{
			ApplyCompiledModule(assembly, compileResult.AssemblyBytes, targetTypeFullName: null, isAddTypes: true, documents, targetType: null);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CreateFailureResult(MergeErrorId, $"Failed to add compiled types: {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	internal static void ApplyCompiledModule(
		LoadedAssembly assembly,
		byte[] compiledBytes,
		string? targetTypeFullName,
		bool isAddTypes,
		IReadOnlyList<CSharpSourceDocument> documents,
		TypeDef? targetType)
	{
		using var sourceModule = LoadCompiledModule(compiledBytes);

		// First merge into a clone of the current module and serialize the clone. This validates the
		// complete merge and metadata write before the live module is touched.
		var currentBytes = GetCurrentModuleBytes(assembly);
		using (var clone = LoadCompiledModule(currentBytes))
		{
			var cloneEngine = new CSharpEditorMergeEngine(clone, sourceModule);
			if (isAddTypes)
				cloneEngine.MergeAddTypes();
			else
				cloneEngine.MergeTypeEdit(targetTypeFullName!);
			ValidateWritable(clone);
		}

		// Now perform the identical merge on the live loaded module, serialize it and reload the
		// live model from those exact bytes. dnlib's PreserveTokens writer assigns rows for newly
		// added members in TypeDef order; reloading guarantees the module object model (and thus
		// explorer tokens and decompiler lookups) matches the serialized edited image.
		var engine = new CSharpEditorMergeEngine(assembly.Module, sourceModule);
		if (isAddTypes)
			engine.MergeAddTypes();
		else
			engine.MergeTypeEdit(targetTypeFullName!);
		var editedBytes = SerializeModule(assembly.Module);
		assembly.ReplaceEditedModule(editedBytes);
	}

	internal static ModuleDefMD LoadCompiledModule(byte[] bytes)
	{
		var options = new ModuleCreationOptions
		{
			TryToLoadPdbFromDisk = false,
		};
		return ModuleDefMD.Load(bytes, options);
	}

	internal static byte[] GetCurrentModuleBytes(LoadedAssembly assembly)
	{
		var inMemory = assembly.GetInMemoryModuleBytes();
		if (inMemory is not null)
			return inMemory;
		return File.ReadAllBytes(assembly.Path);
	}

	private static void ValidateWritable(ModuleDef module)
	{
		_ = SerializeModule(module);
	}

	internal static byte[] SerializeModule(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new InvalidOperationException("Merged module serialized to zero bytes.");
		return stream.ToArray();
	}

	private static Microsoft.CodeAnalysis.CSharp.LanguageVersion ParseLanguageVersion(string? value)
	{
		if (!string.IsNullOrWhiteSpace(value) &&
			Enum.TryParse<Microsoft.CodeAnalysis.CSharp.LanguageVersion>(value.Trim(), ignoreCase: true, out var parsed) &&
			Enum.IsDefined(parsed))
		{
			return parsed;
		}
		return Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest;
	}

	private static IReadOnlyList<string> ParsePreprocessorSymbols(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
			return Array.Empty<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var result = new List<string>();
		foreach (var part in value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (part.Length > 0 && seen.Add(part))
				result.Add(part);
		}
		return result;
	}

	private static NullableContextOptions MapNullableContext(CSharpNullableContext value) => value switch
	{
		CSharpNullableContext.Disable => NullableContextOptions.Disable,
		CSharpNullableContext.Warnings => NullableContextOptions.Warnings,
		CSharpNullableContext.Annotations => NullableContextOptions.Annotations,
		CSharpNullableContext.Enable => NullableContextOptions.Enable,
		_ => NullableContextOptions.Enable,
	};

	private static CSharpParseOptions CreateParseOptions(CSharpCompileOptions options) =>
		new(ParseLanguageVersion(options.LanguageVersion),
			documentationMode: DocumentationMode.Parse,
			preprocessorSymbols: ParsePreprocessorSymbols(options.PreprocessorSymbols));

	private static DocumentationProvider? GetDocumentationProvider(string? assemblyPath) =>
		XmlFileDocumentationProvider.TryCreate(assemblyPath);

	private static CSharpCompilationOptions CreateCompilationOptions(CSharpCompileOptions options, byte[]? strongNameKey)
	{
		var compilationOptions = new CSharpCompilationOptions(
			OutputKind.DynamicallyLinkedLibrary,
			allowUnsafe: options.AllowUnsafe,
			optimizationLevel: options.Optimize ? OptimizationLevel.Release : OptimizationLevel.Debug,
			checkOverflow: options.CheckOverflow,
			generalDiagnosticOption: ReportDiagnostic.Default,
			concurrentBuild: true,
			deterministic: false,
			nullableContextOptions: MapNullableContext(options.NullableContext));
		if (strongNameKey is not null)
		{
			// Delay-sign the temporary compilation with a fixed public key. Patched reference
			// snapshots get [InternalsVisibleTo("DnSpyEdit_..., PublicKey=<key>")], matching how
			// dnSpy's AsmEditor Compiler grants access to internal types while editing.
			compilationOptions = compilationOptions
				.WithCryptoPublicKey(System.Collections.Immutable.ImmutableArray.Create(strongNameKey))
				.WithDelaySign(true);
		}
		return compilationOptions;
	}

	private CSharpCompileResult CompileCore(
		LoadedAssembly assembly,
		IReadOnlyList<CSharpSourceDocument> documents,
		bool checkAddTypeConflicts,
		CancellationToken cancellationToken,
		int typeTokenForCompile = 0,
		CSharpCompileOptions? options = null)
	{
		options ??= DefaultCompileOptions ?? CSharpCompileOptions.Default;
		var parseOptions = CreateParseOptions(options);
		var sw = Stopwatch.StartNew();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		cancellationToken.ThrowIfCancellationRequested();
		if (documents.Count == 0)
			return CreateFailureResult("CSED0005", "No source documents were provided.", documents, sw.Elapsed);

		var profiling = Environment.GetEnvironmentVariable("DNSPY_COMPILE_PROFILE") == "1";
		var profileSw = new Stopwatch();
		try
		{
			if (profiling) profileSw.Restart();
			var syntaxTrees = new List<SyntaxTree>(documents.Count);
			foreach (var document in documents)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var fileName = string.IsNullOrWhiteSpace(document.FileName) ? DefaultSourceFileName : document.FileName;
				var text = document.Text ?? "";
				syntaxTrees.Add(CSharpSyntaxTree.ParseText(text, parseOptions, path: fileName, encoding: Encoding.UTF8, cancellationToken: cancellationToken));
				if (!string.IsNullOrWhiteSpace(document.ContextText))
				{
					var contextFileName = string.IsNullOrWhiteSpace(document.ContextFileName) ? "main.g.cs" : document.ContextFileName;
					syntaxTrees.Add(CSharpSyntaxTree.ParseText(document.ContextText, parseOptions, path: contextFileName, encoding: Encoding.UTF8, cancellationToken: cancellationToken));
				}
			}
			var tParse = profileSw.ElapsedMilliseconds;

			var targetBytes = assembly.GetInMemoryModuleBytes() ?? ReadFileBytesUncachedOrCached(assembly.Path);
			var targetAssemblyName = GetTargetAssemblySimpleName(assembly, targetBytes);
			var strongNameKey = GetTemporaryAssemblyPublicKey(targetBytes);
			string? editedTopTypeFullName = null;
			if (!checkAddTypeConflicts && typeTokenForCompile != 0)
			{
				var editedType = ResolveType(assembly, typeTokenForCompile, out _);
				while (editedType.DeclaringType is not null)
					editedType = editedType.DeclaringType;
				editedTopTypeFullName = string.IsNullOrEmpty(editedType.Namespace?.String)
					? editedType.Name?.String
					: editedType.Namespace!.String + "." + editedType.Name?.String;
			}
			// Stable name per assembly path: lets Roslyn/reference caches reuse the patched target
			// snapshot and [InternalsVisibleTo] friend references across warm compiles.
			var assemblyName = "DnSpyEdit_" + CreateStableAssemblyId(assembly.Path);
			var references = CreateMetadataReferences(
				assembly, targetBytes, targetAssemblyName, assemblyName, strongNameKey,
				editedTopTypeFullName, options.AdditionalReferencePaths);
			var tRefs = profileSw.ElapsedMilliseconds;

			var compilationOptions = CreateCompilationOptions(options, strongNameKey);

			// Cache identical compilations (same target snapshot, assembly identity, options and source text).
			// Opening Edit Code pre-compiles the unmodified source in the background; clicking
			// Compile without edits then returns the cached result, while an edited source runs a
			// warmed Roslyn compile. Target content is part of the key so in-memory edits invalidate.
			var compileCacheKey = BuildCompileCacheKey(assemblyName, targetBytes, editedTopTypeFullName, checkAddTypeConflicts, documents, options);
			if (CompileResultCache.TryGetValue(compileCacheKey, out var cachedResult))
			{
				sw.Stop();
				return cachedResult with { Elapsed = sw.Elapsed };
			}

			if (profiling) profileSw.Restart();
			var compilation = CSharpCompilation.Create(assemblyName, syntaxTrees, references, compilationOptions);
			var tCreate = profileSw.ElapsedMilliseconds;
			if (profiling) profileSw.Restart();
			cancellationToken.ThrowIfCancellationRequested();
			using var peStream = new MemoryStream();
			var emitResult = compilation.Emit(peStream, cancellationToken: cancellationToken);
			var tEmit = profileSw.ElapsedMilliseconds;
			if (profiling)
				Console.Error.WriteLine($"[compile-profile] parse={tParse}ms refs={tRefs - tParse}ms create={tCreate}ms emit={tEmit}ms refsCount={references.Count} source={documents.Sum(d => d.Text?.Length ?? 0)} chars");
			cancellationToken.ThrowIfCancellationRequested();

			var diagnostics = ConvertDiagnostics(emitResult.Diagnostics, documents);
			var hasErrors = diagnostics.Any(d => string.Equals(d.Severity, "Error", StringComparison.Ordinal));
			var success = emitResult.Success && !hasErrors && peStream.Length > 0;
			byte[]? assemblyBytes = success ? peStream.ToArray() : null;

			if (success && checkAddTypeConflicts)
			{
				var conflictDiagnostics = CheckAddTypeConflicts(assembly, assemblyBytes!, documents);
				if (conflictDiagnostics.Count > 0)
				{
					sw.Stop();
					return new CSharpCompileResult(false, conflictDiagnostics, null, null, sw.Elapsed);
				}
			}

			sw.Stop();
			var result = new CSharpCompileResult(success, diagnostics, assemblyBytes, null, sw.Elapsed);
			if (CompileResultCache.Count > 16)
				CompileResultCache.Clear();
			CompileResultCache[compileCacheKey] = result;
			return result;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			sw.Stop();
			var diagnostic = new CSharpDiagnosticInfo(
				"Error",
				"CSED0000",
				ex.Message,
				documents.Count > 0 ? documents[0].FileName : DefaultSourceFileName,
				0,
				0);
			return new CSharpCompileResult(false, [diagnostic], null, null, sw.Elapsed);
		}
	}

	internal static List<CSharpDiagnosticInfo> CheckAddTypeConflicts(
		LoadedAssembly assembly,
		byte[] compiledBytes,
		IReadOnlyList<CSharpSourceDocument> documents)
	{
		var existingNames = new HashSet<string>(StringComparer.Ordinal);
		foreach (var type in assembly.Module.GetTypes())
			existingNames.Add(CSharpEditorMetadataHelpers.GetTypeDefFullName(type));

		var fallbackFile = documents.Count > 0 ? documents[0].FileName : DefaultSourceFileName;
		var conflicts = new List<CSharpDiagnosticInfo>();
		var userTypeCount = 0;
		using var compiledModule = LoadCompiledModule(compiledBytes);
		foreach (var type in compiledModule.Types)
		{
			if (CSharpEditorMetadataHelpers.IsGlobalModuleType(type))
				continue;
			if (CSharpEditorMetadataHelpers.IsCompilerInjectedTopLevelType(type))
				continue;
			userTypeCount++;
			var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
			if (existingNames.Contains(fullName))
			{
				conflicts.Add(new CSharpDiagnosticInfo(
					"Error",
					DuplicateTypeErrorId,
					$"Type '{fullName}' already exists in assembly '{assembly.Name}'.",
					fallbackFile,
					1,
					1));
			}
		}
		if (conflicts.Count == 0 && userTypeCount == 0)
		{
			conflicts.Add(new CSharpDiagnosticInfo(
				"Error",
				NoTypesErrorId,
				"No new types were declared in the source documents.",
				fallbackFile,
				1,
				1));
		}
		return SortDiagnostics(conflicts);
	}

	private static List<CSharpDiagnosticInfo> ConvertDiagnostics(
		IEnumerable<Diagnostic> diagnostics,
		IReadOnlyList<CSharpSourceDocument> documents)
	{
		var fallbackFile = documents.Count > 0 ? documents[0].FileName : DefaultSourceFileName;
		var result = new List<CSharpDiagnosticInfo>();
		foreach (var diagnostic in diagnostics)
		{
			if (diagnostic.Severity == DiagnosticSeverity.Hidden)
				continue;
			var severity = diagnostic.Severity switch
			{
				DiagnosticSeverity.Error => "Error",
				DiagnosticSeverity.Warning => "Warning",
				_ => "Info",
			};
			var lineSpan = diagnostic.Location.GetLineSpan();
			var file = lineSpan.Path;
			if (string.IsNullOrEmpty(file))
				file = fallbackFile;
			var line = 0;
			var column = 0;
			if (diagnostic.Location.IsInSource)
			{
				line = lineSpan.StartLinePosition.Line + 1;
				column = lineSpan.StartLinePosition.Character + 1;
			}
			var helpUri = diagnostic.Descriptor.HelpLinkUri;
			if (string.IsNullOrWhiteSpace(helpUri) &&
				diagnostic.Id.Length == 6 &&
				diagnostic.Id.StartsWith("CS", StringComparison.OrdinalIgnoreCase) &&
				int.TryParse(diagnostic.Id.AsSpan(2), System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out var codeNumber))
			{
				helpUri = $"https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/cs{codeNumber:0000}";
			}
			result.Add(new CSharpDiagnosticInfo(
				severity,
				diagnostic.Id,
				diagnostic.GetMessage(CultureInfo.InvariantCulture),
				file,
				line,
				column,
				string.IsNullOrWhiteSpace(helpUri) ? null : helpUri));
		}
		return SortDiagnostics(result);
	}

	internal static List<CSharpDiagnosticInfo> SortDiagnostics(IEnumerable<CSharpDiagnosticInfo> diagnostics)
	{
		return diagnostics
			.OrderBy(d => string.Equals(d.Severity, "Error", StringComparison.Ordinal) ? 0 : 1)
			.ThenBy(d => d.File, StringComparer.Ordinal)
			.ThenBy(d => d.Line)
			.ThenBy(d => d.Column)
			.ThenBy(d => d.Id, StringComparer.Ordinal)
			.ToList();
	}

	internal static CSharpCompileResult CreateFailureResult(
		string id,
		string message,
		IReadOnlyList<CSharpSourceDocument>? documents,
		TimeSpan elapsed)
	{
		var file = documents is { Count: > 0 } ? documents[0].FileName : DefaultSourceFileName;
		var diagnostic = new CSharpDiagnosticInfo("Error", id, message, file, 0, 0);
		return new CSharpCompileResult(false, [diagnostic], null, null, elapsed);
	}

	// Fixed 160-byte public key blob (matching the key dnSpy's AsmEditor compiler uses for its
	// delay-signed temporary compilation). Only the public key is needed because the temporary
	// assembly is delay-signed; its IL is merged into the target module and never executed as-is.
	private static readonly byte[] TemporaryAssemblyPublicKey =
	[
		0x00, 0x24, 0x00, 0x00, 0x04, 0x80, 0x00, 0x00, 0x94, 0x00, 0x00, 0x00, 0x06, 0x02, 0x00, 0x00,
		0x00, 0x24, 0x00, 0x00, 0x52, 0x53, 0x41, 0x31, 0x00, 0x04, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
		0x9D, 0xE2, 0xB3, 0x41, 0x2F, 0xA8, 0x0C, 0x88, 0x40, 0x78, 0x7D, 0xBA, 0x09, 0xDB, 0x02, 0x5D,
		0xFA, 0x33, 0x08, 0xF2, 0xE6, 0x68, 0xC4, 0x87, 0x1C, 0x62, 0xF3, 0xCA, 0xDF, 0x74, 0xC5, 0x4B,
		0x05, 0x97, 0x73, 0xE1, 0x3B, 0x1B, 0x79, 0x52, 0x86, 0x89, 0x85, 0xD6, 0x58, 0xD3, 0xC6, 0x9E,
		0x35, 0x7E, 0xF5, 0x41, 0xF8, 0x1C, 0xE2, 0x18, 0x23, 0xB9, 0xDA, 0xDB, 0x32, 0x1F, 0xB2, 0xF3,
		0x27, 0x3C, 0xE5, 0x76, 0x4E, 0x49, 0x4C, 0x05, 0xD7, 0x91, 0xBA, 0x1E, 0x3F, 0x12, 0xCF, 0x99,
		0xFC, 0xA1, 0x55, 0x4A, 0x67, 0x4B, 0xB9, 0xD8, 0x4A, 0x77, 0x1D, 0x1E, 0x2A, 0x16, 0x89, 0x3B,
		0x55, 0x7C, 0x66, 0xCD, 0x00, 0x44, 0x5A, 0x7B, 0xB3, 0xB7, 0xAE, 0x4C, 0xC2, 0xBE, 0x4E, 0x1D,
		0x5F, 0x28, 0x48, 0x34, 0x5A, 0x63, 0xD3, 0xB3, 0xF7, 0xEA, 0xDD, 0x01, 0xF4, 0x60, 0xF4, 0xBF,
	];

	internal static string GetTargetAssemblySimpleName(LoadedAssembly assembly, byte[] targetBytes)
	{
		var name = GetAssemblySimpleName(assembly);
		if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, Path.GetFileNameWithoutExtension(assembly.Path), StringComparison.OrdinalIgnoreCase))
			return name;
		return TryReadAssemblyName(targetBytes) ?? name;
	}

	internal static byte[]? GetTemporaryAssemblyPublicKey(byte[] targetBytes)
	{
		try
		{
			using var module = ModuleDefMD.Load(targetBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			var assembly = module.Assembly;
			if (assembly is null)
				return null;
			var publicKey = assembly.PublicKey?.Data;
			return publicKey is { Length: > 0 } ? TemporaryAssemblyPublicKey : null;
		}
		catch
		{
			return null;
		}
	}

	private static string GetInternalsVisibleToValue(string compilationAssemblyName, byte[]? strongNameKey)
	{
		if (strongNameKey is null || strongNameKey.Length == 0)
			return compilationAssemblyName;
		return compilationAssemblyName + ", PublicKey=" + Convert.ToHexString(strongNameKey).ToLowerInvariant();
	}

	private static dnlib.DotNet.CustomAttribute CreateInternalsVisibleToAttribute(ModuleDef module, string ivtValue)
	{
		var corlib = module.CorLibTypes.AssemblyRef;
		var typeRef = new TypeRefUser(module, "System.Runtime.CompilerServices", "InternalsVisibleToAttribute", corlib);
		var ctorSig = MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String);
		var ctor = new MemberRefUser(module, ".ctor", ctorSig, typeRef);
		return new dnlib.DotNet.CustomAttribute(ctor, new[] { new CAArgument(module.CorLibTypes.String, new UTF8String(ivtValue)) });
	}

	/// <summary>
	/// Import mapper that redirects references to types of the edited type hierarchy to TypeRefs
	/// scoped to the temporary compilation assembly (which defines the edited source types).
	/// </summary>
	private sealed class EditedTypeRedirectMapper : ImportMapper
	{
		private readonly Dictionary<TypeDef, ITypeDefOrRef> _map;

		public EditedTypeRedirectMapper(Dictionary<TypeDef, ITypeDefOrRef> map) => _map = map;

		public override ITypeDefOrRef? Map(ITypeDefOrRef source) =>
			source is TypeDef typeDef && _map.TryGetValue(typeDef, out var replacement) ? replacement : null;
	}

	/// <summary>
	/// Prepares the target assembly snapshot used as a Roslyn metadata reference:
	/// 1. Adds [InternalsVisibleTo] for the temporary compilation assembly so internal types/members
	///    of the edited assembly are accessible while compiling.
	/// 2. Removes the edited top-level type (and its nested types) from the reference snapshot and
	///    redirects metadata references to the temporary compilation assembly. Without this, Roslyn
	///    sees two distinct types with the same name (source vs reference) and reports CS0121
	///    (ambiguous call) and CS1503 (cannot convert T [source] to T [reference]) in large classes
	///    that reference their own type in signatures or call their own methods.
	/// </summary>
	private static byte[]? TryPatchTargetSnapshot(
		byte[] moduleBytes,
		string ivtValue,
		string? editedTopTypeFullName,
		string compilationAssemblyName,
		byte[]? strongNameKey)
	{
		var prof = Environment.GetEnvironmentVariable("DNSPY_COMPILE_PROFILE") == "1";
		var sw = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			using var module = ModuleDefMD.Load(moduleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			if (module.Assembly is null)
				return null;
			var tLoad = sw.ElapsedMilliseconds;
			module.Assembly.CustomAttributes.Add(CreateInternalsVisibleToAttribute(module, ivtValue));

			if (!string.IsNullOrEmpty(editedTopTypeFullName))
			{
				TypeDef? editedTop = null;
				foreach (var type in module.Types)
				{
					var ns = type.Namespace?.String ?? "";
					var fullName = ns.Length == 0 ? type.Name?.String : ns + "." + type.Name?.String;
					if (string.Equals(fullName, editedTopTypeFullName, StringComparison.Ordinal))
					{
						editedTop = type;
						break;
					}
				}
				if (editedTop is not null)
					HideEditedTypeFromReferenceSnapshot(module, editedTop, compilationAssemblyName, strongNameKey);
			}
			var tHide = sw.ElapsedMilliseconds;

			using var stream = new MemoryStream();
			var options = new ModuleWriterOptions(module)
			{
				Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
				NoWin32Resources = true,
			};
			// Reference snapshots are only consumed by Roslyn for metadata, so skip IL bodies,
			// resources, field RVA data and debug symbols. Combined with the normal metadata writer
			// this avoids PreserveTokensMetadata slowness on large assemblies.
			options.MetadataOptions.Flags |= MetadataFlags.NoMethodBodies | MetadataFlags.NoDotNetResources | MetadataFlags.NoFieldData;
			module.Write(stream, options);
			if (prof) Console.Error.WriteLine($"[target-patch-profile] bytes={moduleBytes.Length} load={tLoad}ms hide={tHide - tLoad}ms write={sw.ElapsedMilliseconds - tHide}ms out={stream.Length}");
			return stream.ToArray();
		}
		catch
		{
			return null;
		}
	}

	private static void HideEditedTypeFromReferenceSnapshot(
		ModuleDef module,
		TypeDef editedTop,
		string compilationAssemblyName,
		byte[]? strongNameKey)
	{
		// TypeRefs that point at the temporary compilation assembly resolve to the source types
		// being compiled by Roslyn.
		AssemblyRefUser tempAssemblyRef;
		if (strongNameKey is { Length: > 0 })
		{
			tempAssemblyRef = new AssemblyRefUser(compilationAssemblyName, new Version(0, 0, 0, 0), new PublicKey(strongNameKey))
			{
				Attributes = AssemblyAttributes.PublicKey,
			};
		}
		else
		{
			tempAssemblyRef = new AssemblyRefUser(compilationAssemblyName, new Version(0, 0, 0, 0), new PublicKeyToken())
			{
				Attributes = AssemblyAttributes.None,
			};
		}

		var redirects = new Dictionary<TypeDef, ITypeDefOrRef>();
		var originalNamespace = editedTop.Namespace ?? UTF8String.Empty;
		var originalName = editedTop.Name ?? UTF8String.Empty;
		var topRef = new TypeRefUser(module, originalNamespace, originalName, tempAssemblyRef);
		redirects[editedTop] = topRef;

		void AddNested(TypeDef parent, IResolutionScope parentRef)
		{
			foreach (var nested in parent.NestedTypes)
			{
				var nestedRef = new TypeRefUser(module, nested.Namespace ?? UTF8String.Empty, nested.Name ?? UTF8String.Empty, parentRef);
				redirects[nested] = nestedRef;
				AddNested(nested, nestedRef);
			}
		}
		AddNested(editedTop, topRef);

		// Redirect metadata signatures in the reference snapshot to the temporary assembly's types.
		var mapper = new EditedTypeRedirectMapper(redirects);
		var importer = new Importer(module, (ImporterOptions)0, default, mapper);
		foreach (var type in module.GetTypes())
		{
			if (type.BaseType is not null)
				type.BaseType = importer.Import(type.BaseType);
			foreach (var iface in type.Interfaces)
			{
				if (iface.Interface is not null)
					iface.Interface = importer.Import(iface.Interface);
			}
			foreach (var gp in type.GenericParameters)
			{
				foreach (var constraint in gp.GenericParamConstraints)
				{
					if (constraint.Constraint is not null)
						constraint.Constraint = importer.Import(constraint.Constraint);
				}
			}
			foreach (var field in type.Fields)
			{
				if (field.FieldSig is not null)
					field.FieldSig = importer.Import(field.FieldSig);
			}
			foreach (var method in type.Methods)
			{
				if (method.MethodSig is not null)
					method.MethodSig = importer.Import(method.MethodSig);
			}
			foreach (var property in type.Properties)
			{
				if (property.PropertySig is not null)
					property.PropertySig = importer.Import(property.PropertySig);
			}
			foreach (var evt in type.Events)
			{
				if (evt.EventType is not null)
					evt.EventType = importer.Import(evt.EventType);
			}
		}

		// Remove the edited type's public identity from the reference metadata. Keeping a renamed,
		// non-public shell preserves existing TypeDef RIDs so the rest of the snapshot metadata and
		// tokens stay valid.
		foreach (var type in redirects.Keys)
		{
			type.Name = "dummy_" + Guid.NewGuid().ToString("N");
			type.Namespace = UTF8String.Empty;
			if (type.DeclaringType is null)
				type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NotPublic;
			else
				type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NestedPrivate;
		}
	}

	private static byte[]? TryPatchModuleForInternalAccess(byte[] moduleBytes, string ivtValue)
	{
		try
		{
			using var module = ModuleDefMD.Load(moduleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			if (module.Assembly is null)
				return null;
			module.Assembly.CustomAttributes.Add(CreateInternalsVisibleToAttribute(module, ivtValue));
			using var stream = new MemoryStream();
			var options = new ModuleWriterOptions(module)
			{
				Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
				NoWin32Resources = true,
			};
			options.MetadataOptions.Flags |= MetadataFlags.NoMethodBodies | MetadataFlags.NoDotNetResources | MetadataFlags.NoFieldData;
			module.Write(stream, options);
			return stream.ToArray();
		}
		catch
		{
			return null;
		}
	}

	private static string BuildCompileCacheKey(
		string assemblyName,
		byte[] targetBytes,
		string? editedTopTypeFullName,
		bool checkAddTypeConflicts,
		IReadOnlyList<CSharpSourceDocument> documents,
		CSharpCompileOptions options)
	{
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		void AddString(string? value)
		{
			var bytes = Encoding.UTF8.GetBytes(value ?? "");
			hash.AppendData(BitConverter.GetBytes(bytes.Length));
			hash.AppendData(bytes);
		}
		AddString(assemblyName);
		hash.AppendData(SHA256.HashData(targetBytes));
		AddString(editedTopTypeFullName);
		AddString(checkAddTypeConflicts ? "add" : "edit");
		AddString(options.LanguageVersion);
		AddString(options.PreprocessorSymbols);
		AddString(options.AllowUnsafe ? "unsafe" : "safe");
		AddString(options.CheckOverflow ? "checked" : "unchecked");
		AddString(options.Optimize ? "release" : "debug");
		AddString(options.NullableContext.ToString());
		if (options.AdditionalReferencePaths is { Count: > 0 } extraRefs)
		{
			AddString("extrarefs");
			AddString(extraRefs.Count.ToString(CultureInfo.InvariantCulture));
			foreach (var path in extraRefs)
				AddString(path);
		}
		AddString(documents.Count.ToString(CultureInfo.InvariantCulture));
		foreach (var document in documents)
		{
			AddString(document.FileName);
			AddString(document.Text);
			AddString(document.ContextFileName);
			AddString(document.ContextText);
		}
		return Convert.ToHexString(hash.GetHashAndReset());
	}

	internal static string CreateStableAssemblyId(string assemblyPath)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes("DnSpyEdit|" + Path.GetFullPath(assemblyPath)));
		return new Guid(hash.AsSpan(0, 16)).ToString("N");
	}

	private static readonly ConcurrentDictionary<string, (long Ticks, long Length, byte[] Bytes)> FileBytesCache = new(StringComparer.Ordinal);
	private static readonly ConcurrentDictionary<string, MetadataReference> ReferenceCache = new(StringComparer.Ordinal);
	private static readonly ConcurrentDictionary<string, CSharpCompileResult> CompileResultCache = new(StringComparer.Ordinal);

	internal static byte[] ReadFileBytesUncachedOrCached(string path)
	{
		try
		{
			var info = new FileInfo(path);
			if (!info.Exists)
				return File.ReadAllBytes(path);
			var ticks = info.LastWriteTimeUtc.Ticks;
			var length = info.Length;
			if (FileBytesCache.TryGetValue(path, out var cached) && cached.Ticks == ticks && cached.Length == length)
				return cached.Bytes;
			var bytes = File.ReadAllBytes(path);
			if (FileBytesCache.Count > 256)
				FileBytesCache.Clear();
			FileBytesCache[path] = (ticks, length, bytes);
			return bytes;
		}
		catch
		{
			return File.ReadAllBytes(path);
		}
	}

	private static IReadOnlyList<(string Name, Version Version)> ReadAssemblyReferences(byte[] moduleBytes)
	{
		try
		{
			using var pe = new PEReader(new MemoryStream(moduleBytes, writable: false));
			if (!pe.HasMetadata)
				return Array.Empty<(string, Version)>();
			var reader = pe.GetMetadataReader();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var result = new List<(string Name, Version Version)>();
			foreach (var handle in reader.AssemblyReferences)
			{
				var reference = reader.GetAssemblyReference(handle);
				var name = reader.GetString(reference.Name);
				if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
					continue;
				result.Add((name, reference.Version));
			}
			return result;
		}
		catch
		{
			return Array.Empty<(string Name, Version Version)>();
		}
	}

	private static Version GetModuleAssemblyVersion(byte[] moduleBytes)
	{
		try
		{
			using var pe = new PEReader(new MemoryStream(moduleBytes, writable: false));
			if (!pe.HasMetadata)
				return new Version(0, 0, 0, 0);
			var reader = pe.GetMetadataReader();
			return reader.IsAssembly ? reader.GetAssemblyDefinition().Version : new Version(0, 0, 0, 0);
		}
		catch
		{
			return new Version(0, 0, 0, 0);
		}
	}

	private static Version ReadFileAssemblyVersion(string path)
	{
		try
		{
			using var stream = File.OpenRead(path);
			using var pe = new PEReader(stream);
			if (!pe.HasMetadata)
				return new Version(0, 0, 0, 0);
			var reader = pe.GetMetadataReader();
			return reader.IsAssembly ? reader.GetAssemblyDefinition().Version : new Version(0, 0, 0, 0);
		}
		catch
		{
			return new Version(0, 0, 0, 0);
		}
	}

	private static string? GetCustomAttributeTypeName(MetadataReader reader, System.Reflection.Metadata.CustomAttribute attribute)
	{
		var ctor = attribute.Constructor;
		switch (ctor.Kind)
		{
			case HandleKind.MemberReference:
			{
				var memberRef = reader.GetMemberReference((MemberReferenceHandle)ctor);
				if (memberRef.Parent.Kind == HandleKind.TypeReference)
				{
					var typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
					return reader.GetString(typeRef.Namespace) + "." + reader.GetString(typeRef.Name);
				}
				if (memberRef.Parent.Kind == HandleKind.TypeDefinition)
				{
					var typeDef = reader.GetTypeDefinition((TypeDefinitionHandle)memberRef.Parent);
					return reader.GetString(typeDef.Namespace) + "." + reader.GetString(typeDef.Name);
				}
				return null;
			}
			case HandleKind.MethodDefinition:
			{
				var methodDef = reader.GetMethodDefinition((MethodDefinitionHandle)ctor);
				var typeDef = reader.GetTypeDefinition(methodDef.GetDeclaringType());
				return reader.GetString(typeDef.Namespace) + "." + reader.GetString(typeDef.Name);
			}
			default:
				return null;
		}
	}

	private static bool ModuleHasInternalAccessTo(byte[] moduleBytes, string targetAssemblyName)
	{
		try
		{
			using var pe = new PEReader(new MemoryStream(moduleBytes, writable: false));
			if (!pe.HasMetadata)
				return false;
			var reader = pe.GetMetadataReader();
			if (!reader.IsAssembly)
				return false;
			foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
			{
				var attribute = reader.GetCustomAttribute(handle);
				var typeName = GetCustomAttributeTypeName(reader, attribute);
				if (typeName is not ("System.Runtime.CompilerServices.InternalsVisibleToAttribute" or
					"System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute"))
					continue;
				var blob = reader.GetBlobReader(attribute.Value);
				if (blob.Length < 4)
					continue;
				try
				{
					blob.ReadUInt16(); // prolog
					var value = blob.ReadSerializedString();
					if (string.IsNullOrEmpty(value))
						continue;
					var comma = value.IndexOf(',');
					var referencedName = (comma >= 0 ? value[..comma] : value).Trim();
					if (string.Equals(referencedName, targetAssemblyName, StringComparison.OrdinalIgnoreCase))
						return true;
				}
				catch
				{
					// ignore malformed attribute blobs
				}
			}
			return false;
		}
		catch
		{
			return false;
		}
	}

	internal static IReadOnlyList<MetadataReference> CreateMetadataReferences(
		LoadedAssembly assembly,
		byte[] targetBytes,
		string targetAssemblyName,
		string compilationAssemblyName,
		byte[]? strongNameKey,
		string? editedTopTypeFullName,
		IReadOnlyList<string>? additionalReferencePaths = null)
	{
		var byName = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
		var versions = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
		// Do not seed every TPA assembly (170+ references make Roslyn's cold metadata setup much
		// slower). Resolve framework references on demand from the target's dependency closure and
		// add a small set of common namespaces afterwards; this mirrors baseline AsmEditor rather
		// than compiling against the entire shared framework.
		var tpaByName = new Dictionary<string, (Version Version, MetadataReference Reference, string Path)>(StringComparer.OrdinalIgnoreCase);
		foreach (var tpa in TrustedPlatformReferences.Value)
		{
			if (!tpaByName.ContainsKey(tpa.Name))
				tpaByName.Add(tpa.Name, (tpa.Version, tpa.Reference, tpa.Path));
		}

		// Snapshot references are patched with [InternalsVisibleTo] so C# source compiled as a
		// separate temporary assembly can access internal types/members of the edited assembly
		// (and of friend assemblies that already grant internal access to the edited assembly).
		// Without this, editing classes such as dnSpy.Decompiler.DecompilerBase fails with CS0122.
		var profiling = Environment.GetEnvironmentVariable("DNSPY_COMPILE_PROFILE") == "1";
		var refProfile = System.Diagnostics.Stopwatch.StartNew();
		var ivtValue = GetInternalsVisibleToValue(compilationAssemblyName, strongNameKey);
		var targetHash = Convert.ToHexString(SHA256.HashData(targetBytes));
		var targetCacheKey = $"target|{targetHash}|{ivtValue}|{editedTopTypeFullName}|{compilationAssemblyName}";
		// Netmodules have no assembly manifest and Roslyn rejects them as metadata references
		// (CS1509). Add-type compilations on a netmodule don't need a self reference, so skip it.
		if (assembly.Module.Assembly is not null)
		{
			MetadataReference targetReference;
			Version targetVersion;
			if (!ReferenceCache.TryGetValue(targetCacheKey, out targetReference!))
			{
				byte[] patchedTarget;
				try
				{
					// Ported baseline raw metadata patcher: adds IVT and removes/redirects the edited
					// type in milliseconds instead of rewriting a full dnlib module model.
					patchedTarget = FastModuleSnapshotPatcher.PrepareTargetReference(
						targetBytes, ivtValue, editedTopTypeFullName, compilationAssemblyName, strongNameKey);
				}
				catch (Exception ex) when (ex is not OutOfMemoryException)
				{
					patchedTarget = TryPatchTargetSnapshot(
						targetBytes, ivtValue, editedTopTypeFullName, compilationAssemblyName, strongNameKey) ??
						TryPatchModuleForInternalAccess(targetBytes, ivtValue) ?? targetBytes;
				}
				targetVersion = GetModuleAssemblyVersion(patchedTarget);
				targetReference = MetadataReference.CreateFromImage(patchedTarget, documentation: GetDocumentationProvider(assembly.Path));
				if (ReferenceCache.Count > 2048)
					ReferenceCache.Clear();
				ReferenceCache[targetCacheKey] = targetReference;
			}
			else
			{
				targetVersion = GetModuleAssemblyVersion(targetBytes);
			}
			byName[targetAssemblyName] = targetReference;
			versions[targetAssemblyName] = targetVersion;
		}
		if (profiling) Console.Error.WriteLine($"[refs-profile] targetPatch={refProfile.ElapsedMilliseconds}ms cached={!ReferenceCache.ContainsKey("x")}");
		refProfile.Restart();

		var searchDirectories = new List<string>();
		void AddDirectory(string? directory)
		{
			if (string.IsNullOrWhiteSpace(directory))
				return;
			try
			{
				var full = Path.GetFullPath(directory);
				if (Directory.Exists(full) && !searchDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
					searchDirectories.Add(full);
			}
			catch
			{
				// ignore invalid search directory
			}
		}
		AddDirectory(assembly.Directory);
		foreach (var directory in assembly.SearchDirectories)
			AddDirectory(directory);

		string? ResolvePath(string name)
		{
			foreach (var directory in searchDirectories)
			{
				var dll = Path.Combine(directory, name + ".dll");
				if (File.Exists(dll))
					return dll;
				var exe = Path.Combine(directory, name + ".exe");
				if (File.Exists(exe))
					return exe;
			}
			return null;
		}

		var queue = new Queue<string>();
		void AddResolvedReference(string name, Version? requiredVersion = null)
		{
			if (string.IsNullOrWhiteSpace(name) ||
				string.Equals(name, targetAssemblyName, StringComparison.OrdinalIgnoreCase))
				return;
			var alreadyPresent = byName.ContainsKey(name);
			var path = ResolvePath(name);
			var fromTpa = false;
			if (path is null && tpaByName.TryGetValue(name, out var tpaInfo))
			{
				// Framework reference: if already present (e.g. a target-directory version) leave
				// it alone unless a newer version is explicitly required by a dependency.
				if (!alreadyPresent)
				{
					byName[name] = tpaInfo.Reference;
					versions[name] = tpaInfo.Version;
					return;
				}
				if (requiredVersion is null || versions[name] >= requiredVersion)
					return;
				path = tpaInfo.Path;
				fromTpa = true;
			}
			if (alreadyPresent)
			{
				// A platform/T PA reference can be older than what the target's dependency graph
				// requires (for example, .NET 11 runtime TPA ships a 4.0.0.0 WindowsBase facade while
				// the target directory has the 11.0.0.0 WindowsDesktop WindowsBase). Prefer the
				// target directory's assembly whenever the existing reference is too old.
				if (requiredVersion is null || versions[name] >= requiredVersion || path is null)
					return;
				var candidateVersion = fromTpa && tpaByName.TryGetValue(name, out var tpaCandidate) ? tpaCandidate.Version : ReadFileAssemblyVersion(path);
				if (candidateVersion < requiredVersion)
					return;
			}
			if (path is null || !File.Exists(path))
				return;
			if (fromTpa && tpaByName.TryGetValue(name, out var tpaExisting))
			{
				byName[name] = tpaExisting.Reference;
				versions[name] = tpaExisting.Version;
				return;
			}
			MetadataReference reference;
			long ticks = 0, length = 0;
			try
			{
				var info = new FileInfo(path);
				if (info.Exists)
				{
					ticks = info.LastWriteTimeUtc.Ticks;
					length = info.Length;
				}
				var bytes = ReadFileBytesUncachedOrCached(path);
				var assemblyVersion = GetModuleAssemblyVersion(bytes);
				var hasInternalAccess = ModuleHasInternalAccessTo(bytes, targetAssemblyName);
				var cacheKey = (hasInternalAccess ? "ivt|" + ivtValue + "|" : "file|") + path + "|" + ticks + "|" + length;
				if (!ReferenceCache.TryGetValue(cacheKey, out reference!))
				{
					if (hasInternalAccess)
					{
						var friendSw = System.Diagnostics.Stopwatch.StartNew();
						byte[]? patched = null;
						try
						{
							patched = FastModuleSnapshotPatcher.AddInternalsVisibleTo(bytes, ivtValue);
						}
						catch
						{
							patched = TryPatchModuleForInternalAccess(bytes, ivtValue);
						}
						if (profiling) Console.Error.WriteLine($"[refs-profile] friendPatch {name} bytes={bytes.Length} took={friendSw.ElapsedMilliseconds}ms");
						reference = patched is not null
							? MetadataReference.CreateFromImage(patched, documentation: GetDocumentationProvider(path))
							: MetadataReference.CreateFromFile(path, documentation: GetDocumentationProvider(path));
					}
					else
					{
						reference = MetadataReference.CreateFromFile(path, documentation: GetDocumentationProvider(path));
					}
					if (ReferenceCache.Count > 2048)
						ReferenceCache.Clear();
					ReferenceCache[cacheKey] = reference;
				}
				byName[name] = reference;
				versions[name] = assemblyVersion;
				queue.Enqueue(path);
			}
			catch
			{
				return;
			}
		}

		// Start with the direct AssemblyRefs of the edited module.
		foreach (var reference in assembly.Module.GetAssemblyRefs())
		{
			var name = reference.Name?.String;
			if (!string.IsNullOrWhiteSpace(name))
				AddResolvedReference(name!, reference.Version);
		}

		// Pull in the transitive closure of dependencies. Roslyn needs them when a referenced type
		// exposes base types/interfaces from another dependency (CS0012), and version-aware
		// replacement fixes CS1705 / missing-type errors against older TPA facades.
		var visitedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		while (queue.Count > 0)
		{
			var path = queue.Dequeue();
			if (!visitedPaths.Add(path))
				continue;
			byte[] bytes;
			try
			{
				bytes = ReadFileBytesUncachedOrCached(path);
			}
			catch
			{
				continue;
			}
			foreach (var child in ReadAssemblyReferences(bytes))
				AddResolvedReference(child.Name, child.Version);
		}

		// A small set of common framework assemblies for new source code (Add Class / Add Members)
		// that uses LINQ, tasks, regular expressions, etc. even if the edited assembly never
		// referenced them. Avoids passing all 170+ TPA references on every compile.
		foreach (var commonName in CommonFrameworkReferenceNames)
		{
			if (byName.ContainsKey(commonName) || !tpaByName.TryGetValue(commonName, out var common))
				continue;
			byName[commonName] = common.Reference;
			versions[commonName] = common.Version;
		}
		if (additionalReferencePaths is not null)
		{
			foreach (var rawPath in additionalReferencePaths)
			{
				if (string.IsNullOrWhiteSpace(rawPath))
					continue;
				var path = rawPath.Trim();
				if (!File.Exists(path))
					throw new FileNotFoundException($"Assembly reference not found: {path}", path);
				var simpleName = Path.GetFileNameWithoutExtension(path);
				try
				{
					var asmName = System.Reflection.AssemblyName.GetAssemblyName(path).Name;
					if (!string.IsNullOrWhiteSpace(asmName))
						simpleName = asmName;
				}
				catch
				{
					// keep filename-based name
				}
				if (string.IsNullOrWhiteSpace(simpleName) || byName.ContainsKey(simpleName))
					continue;
				byName[simpleName] = MetadataReference.CreateFromFile(path, documentation: GetDocumentationProvider(path));
				versions[simpleName] = ReadFileAssemblyVersion(path);
			}
		}
		if (profiling) Console.Error.WriteLine($"[refs-profile] resolution={refProfile.ElapsedMilliseconds}ms totalRefs={byName.Count}");
		return byName.Values.ToList();
	}

	private static IReadOnlyList<(string Name, Version Version, MetadataReference Reference, string Path)> LoadTrustedPlatformReferences()
	{
		var result = new List<(string Name, Version Version, MetadataReference Reference, string Path)>();
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
		if (string.IsNullOrEmpty(tpa))
			return result;
		foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			if (!File.Exists(path))
				continue;
			var name = Path.GetFileNameWithoutExtension(path);
			if (!seen.Add(name))
				continue;
			try
			{
				Version version;
				try
				{
					version = System.Reflection.AssemblyName.GetAssemblyName(path).Version ?? new Version(0, 0, 0, 0);
				}
				catch
				{
					version = new Version(0, 0, 0, 0);
				}
				result.Add((name, version, MetadataReference.CreateFromFile(path, documentation: GetDocumentationProvider(path)), path));
			}
			catch
			{
				// skip unreadable runtime assemblies
			}
		}
		return result;
	}

	private static string GetAssemblySimpleName(LoadedAssembly assembly)
	{
		if (!string.IsNullOrWhiteSpace(assembly.Assembly?.Name?.String))
			return assembly.Assembly!.Name!.String;
		var bytes = assembly.GetInMemoryModuleBytes();
		if (bytes is not null)
		{
			var name = TryReadAssemblyName(bytes);
			if (!string.IsNullOrEmpty(name))
				return name;
		}
		try
		{
			using var stream = File.OpenRead(assembly.Path);
			using var pe = new PEReader(stream);
			if (pe.HasMetadata)
			{
				var reader = pe.GetMetadataReader();
				if (reader.IsAssembly)
					return reader.GetString(reader.GetAssemblyDefinition().Name);
			}
		}
		catch
		{
			// fall through
		}
		return Path.GetFileNameWithoutExtension(assembly.Path);
	}

	private static string? TryReadAssemblyName(byte[] bytes)
	{
		try
		{
			using var pe = new PEReader(new MemoryStream(bytes, writable: false));
			if (!pe.HasMetadata)
				return null;
			var reader = pe.GetMetadataReader();
			return reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) : null;
		}
		catch
		{
			return null;
		}
	}

	private string DecompileTypeCSharp(LoadedAssembly assembly, TypeDef targetType)
	{
		var settings = DecompilerService.CreateSettings(DecompilerPreferences);
		var resolver = new UniversalAssemblyResolver(assembly.Path, false, targetFramework: null, runtimePack: null);
		foreach (var dir in assembly.SearchDirectories)
		{
			if (Directory.Exists(dir))
				resolver.AddSearchDirectory(dir);
		}
		var assemblyDirectory = Path.GetDirectoryName(assembly.Path);
		if (!string.IsNullOrEmpty(assemblyDirectory))
			resolver.AddSearchDirectory(assemblyDirectory);

		var bytes = assembly.GetInMemoryModuleBytes();
		using PEFile peFile = bytes is null
			? new PEFile(assembly.Path)
			: new PEFile(assembly.Path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
		var decompiler = new CSharpDecompiler(peFile, resolver, settings);
		var fullTypeName = new FullTypeName(targetType.ReflectionFullName);
		return decompiler.DecompileTypeAsString(fullTypeName);
	}

	internal static TypeDef ResolveType(LoadedAssembly assembly, int typeToken, out IMDTokenProvider? tokenMember)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		tokenMember = null;
		if (!TryResolveToken(assembly.Module, typeToken, out var resolved))
			throw new ArgumentException($"Invalid metadata token 0x{typeToken:X8}.", nameof(typeToken));

		TypeDef? type = resolved switch
		{
			TypeDef td => td,
			MethodDef md => MapMember(md, out tokenMember),
			FieldDef fd => MapMember(fd, out tokenMember),
			PropertyDef pd => MapMember(pd, out tokenMember),
			EventDef ed => MapMember(ed, out tokenMember),
			_ => null,
		};
		if (type is null)
			throw new ArgumentException($"Token 0x{typeToken:X8} does not refer to a type or member.", nameof(typeToken));
		if (type.MDToken.Raw == 0 && type.Rid == 0)
			throw new InvalidOperationException($"Type '{CSharpEditorMetadataHelpers.GetTypeDefFullName(type)}' could not be resolved.");
		return type;

		static TypeDef? MapMember(IMemberDef member, out IMDTokenProvider? memberToken)
		{
			memberToken = member;
			return member.DeclaringType;
		}
	}

	internal static bool TryResolveToken(ModuleDef module, int token, out IMDTokenProvider provider)
	{
		provider = null!;
		if (token == 0)
			return false;
		try
		{
			var resolved = module.ResolveToken(token);
			if (resolved is IMDTokenProvider tokenProvider && tokenProvider.MDToken.Raw == unchecked((uint)token))
			{
				provider = tokenProvider;
				return true;
			}
		}
		catch
		{
			// invalid token or token newly added in memory
		}
		// Newly added in-memory definitions are not in the loaded metadata tables yet; find them
		// by their assigned row id.
		foreach (var type in module.GetTypes())
		{
			if (type.MDToken.Raw == unchecked((uint)token))
			{
				provider = type;
				return true;
			}
			foreach (var field in type.Fields)
			{
				if (field.MDToken.Raw == unchecked((uint)token))
				{
					provider = field;
					return true;
				}
			}
			foreach (var method in type.Methods)
			{
				if (method.MDToken.Raw == unchecked((uint)token))
				{
					provider = method;
					return true;
				}
				foreach (var param in method.ParamDefs)
				{
					if (param.MDToken.Raw == unchecked((uint)token))
					{
						provider = param;
						return true;
					}
				}
			}
			foreach (var property in type.Properties)
			{
				if (property.MDToken.Raw == unchecked((uint)token))
				{
					provider = property;
					return true;
				}
			}
			foreach (var evt in type.Events)
			{
				if (evt.MDToken.Raw == unchecked((uint)token))
				{
					provider = evt;
					return true;
				}
			}
		}
		return false;
	}

	private static (int Line, int Column) FindMemberPosition(string text, TypeDef targetType, IMDTokenProvider member)
	{
		try
		{
			var tree = CSharpSyntaxTree.ParseText(text, ParseOptions);
			var root = tree.GetRoot();
			var targetSimpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
			var typeDeclarations = root.DescendantNodes().OfType<TypeDeclarationSyntax>().ToList();
			var matchingTypes = typeDeclarations.Where(t => t.Identifier.ValueText == targetSimpleName).ToList();
			if (matchingTypes.Count == 0)
				matchingTypes = typeDeclarations;
			foreach (var typeDeclaration in matchingTypes)
			{
				foreach (var syntaxMember in typeDeclaration.Members)
				{
					var token = GetMemberIdentifierToken(syntaxMember, targetType, targetSimpleName, member);
					if (token == default)
						continue;
					var linePosition = tree.GetLineSpan(token.Span).StartLinePosition;
					var lineNumber = linePosition.Line + 1;
					var lines = text.Split('\n');
					var column = 1;
					if (linePosition.Line >= 0 && linePosition.Line < lines.Length)
					{
						var line = lines[linePosition.Line];
						var leading = 0;
						while (leading < line.Length && char.IsWhiteSpace(line[leading]))
							leading++;
						column = leading + 1;
					}
					return (lineNumber, column);
				}
			}
		}
		catch
		{
			// fall back to textual search
		}

		return FindMemberPositionTextual(text, targetType, targetSimpleName: DisplayFormatter.StripArity(targetType.Name?.String ?? ""), member);
	}

	private static SyntaxToken GetMemberIdentifierToken(
		MemberDeclarationSyntax syntaxMember,
		TypeDef targetType,
		string targetSimpleName,
		IMDTokenProvider member)
	{
		switch (member)
		{
			case MethodDef method:
			{
				var metadataName = method.Name?.String ?? "";
				if (metadataName is ".ctor" or ".cctor")
				{
					if (syntaxMember is ConstructorDeclarationSyntax ctor)
					{
						var isStatic = ctor.Modifiers.Any(SyntaxKind.StaticKeyword);
						if (metadataName == ".cctor" ? isStatic : !isStatic)
							return ctor.Identifier;
					}
					return default;
				}
				var simpleName = DisplayFormatter.StripArity(metadataName);
				var dot = simpleName.LastIndexOf('.');
				if (dot >= 0)
					simpleName = simpleName[(dot + 1)..];
				if (syntaxMember is MethodDeclarationSyntax methodDecl && methodDecl.Identifier.ValueText == simpleName)
					return methodDecl.Identifier;
				return default;
			}
			case PropertyDef property:
			{
				var name = property.Name?.String ?? "";
				if (syntaxMember is PropertyDeclarationSyntax propertyDecl && propertyDecl.Identifier.ValueText == name)
					return propertyDecl.Identifier;
				if (syntaxMember is IndexerDeclarationSyntax && name == "Item")
					return ((IndexerDeclarationSyntax)syntaxMember).ThisKeyword;
				return default;
			}
			case EventDef evt:
			{
				var name = evt.Name?.String ?? "";
				if (syntaxMember is EventDeclarationSyntax eventDecl && eventDecl.Identifier.ValueText == name)
					return eventDecl.Identifier;
				if (syntaxMember is EventFieldDeclarationSyntax eventField)
				{
					foreach (var variable in eventField.Declaration.Variables)
					{
						if (variable.Identifier.ValueText == name)
							return variable.Identifier;
					}
				}
				return default;
			}
			case FieldDef field:
			{
				var name = field.Name?.String ?? "";
				if (syntaxMember is FieldDeclarationSyntax fieldDecl)
				{
					foreach (var variable in fieldDecl.Declaration.Variables)
					{
						if (variable.Identifier.ValueText == name)
							return variable.Identifier;
					}
				}
				return default;
			}
			default:
				return default;
		}
	}

	private static (int Line, int Column) FindMemberPositionTextual(string text, TypeDef targetType, string targetSimpleName, IMDTokenProvider member)
	{
		string? needle;
		var isMethod = false;
		switch (member)
		{
			case MethodDef method:
				isMethod = true;
				var metadataName = method.Name?.String ?? "";
				if (metadataName is ".ctor" or ".cctor")
					needle = targetSimpleName;
				else
				{
					needle = DisplayFormatter.StripArity(metadataName);
					var dot = needle.LastIndexOf('.');
					if (dot >= 0)
						needle = needle[(dot + 1)..];
				}
				break;
			case PropertyDef property:
				needle = property.Name?.String;
				break;
			case EventDef evt:
				needle = evt.Name?.String;
				break;
			case FieldDef field:
				needle = field.Name?.String;
				break;
			default:
				needle = null;
				break;
		}
		if (string.IsNullOrEmpty(needle))
			return (1, 1);

		var lines = text.Split('\n');
		var startLine = 0;
		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains("class " + targetSimpleName, StringComparison.Ordinal) ||
				lines[i].Contains("struct " + targetSimpleName, StringComparison.Ordinal) ||
				lines[i].Contains("interface " + targetSimpleName, StringComparison.Ordinal) ||
				lines[i].Contains("record " + targetSimpleName, StringComparison.Ordinal))
			{
				startLine = i + 1;
				break;
			}
		}
		var pattern = new Regex(@"(?<![\w@])@?" + Regex.Escape(needle) + @"(?!\w)", RegexOptions.CultureInvariant);
		for (var i = startLine; i < lines.Length; i++)
		{
			var line = lines[i];
			if (!pattern.IsMatch(line))
				continue;
			if (isMethod && !line.Contains('('))
				continue;
			var leading = 0;
			while (leading < line.Length && char.IsWhiteSpace(line[leading]))
				leading++;
			return (i + 1, leading + 1);
		}
		return (1, 1);
	}

	private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

	private static string SanitizeIdentifier(string? suggestedName)
	{
		var value = (suggestedName ?? "").Trim();
		if (value.Length == 0)
			return "NewClass";
		if (IsValidIdentifier(value))
			return value;

		var sb = new StringBuilder();
		foreach (var ch in value)
		{
			if (char.IsLetterOrDigit(ch) || ch == '_')
				sb.Append(ch);
		}
		if (sb.Length == 0)
			return "NewClass";
		if (char.IsDigit(sb[0]))
			sb.Insert(0, '_');
		var candidate = sb.ToString();
		if (!IsValidIdentifier(candidate))
			candidate = "_" + candidate;
		return IsValidIdentifier(candidate) ? candidate : "NewClass";
	}

	private static bool IsValidIdentifier(string value)
	{
		if (string.IsNullOrEmpty(value))
			return false;
		if (!SyntaxFacts.IsValidIdentifier(value))
			return false;
		return SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None;
	}
}
