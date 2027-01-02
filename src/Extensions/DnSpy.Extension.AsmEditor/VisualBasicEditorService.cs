using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSS = Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Visual Basic source editing for loaded assemblies, ported from dnSpy.AsmEditor's Edit Code
/// compiler flow + dnSpy.Roslyn's VisualBasicLanguageCompiler: decompiles via the existing C#
/// decompiler + ICSharpCode.CodeConverter, compiles with Roslyn Visual Basic and merges the
/// result through the shared AsmEditor merge engine.
/// </summary>
public sealed class VisualBasicEditorService : IVisualBasicEditorService
{
	private const string DefaultFileName = "main.vb";
	private const string ContextFileName = "main.g.vb";
	private static readonly VisualBasicParseOptions SkeletonParseOptions = new(Microsoft.CodeAnalysis.VisualBasic.LanguageVersion.Latest);

	private readonly CSharpEditorService _csharp = new();

	public VisualBasicCompileOptions DefaultCompileOptions { get; set; } = VisualBasicCompileOptions.Default;

	public DecompilerPreferences DecompilerPreferences
	{
		get => _csharp.DecompilerPreferences;
		set => _csharp.DecompilerPreferences = value;
	}

	public CSharpSourceDocument CreateTypeSource(LoadedAssembly assembly, int typeToken, int? focusMemberToken = null, int memberLineOffset = 0)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var targetType = CSharpEditorService.ResolveType(assembly, typeToken, out var tokenMember);
		var decompiler = CreateDecompilerService();
		var result = decompiler.Decompile(assembly, typeToken, DecompilerLanguage.VisualBasic, targetType.Module);
		if (!result.Success || string.IsNullOrWhiteSpace(result.Text))
			throw new InvalidOperationException($"Failed to decompile type '{CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType)}' to Visual Basic: {result.Error ?? "empty output"}");
		var vbText = NormalizeGeneratedVb(result.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
		var focus = focusMemberToken.HasValue
			? (CSharpEditorService.TryResolveToken(assembly.Module, focusMemberToken.Value, out var explicitMember) ? explicitMember : tokenMember)
			: null;
		int targetToken = focus is not null ? unchecked((int)focus.MDToken.Raw) : typeToken;
		int targetLine;
		if (result.TokenLines is not null && result.TokenLines.TryGetValue(targetToken, out var mappedLine) && mappedLine > 0)
			targetLine = ClampLine(vbText, mappedLine);
		else
			targetLine = DetermineTargetLine(vbText, focus, targetType, targetToken, 1);
		if (focus is MethodDef focusMethod &&
			TryCreateMethodPartialSource(vbText, targetType, focusMethod, targetLine, out var methodSource, out var methodContext, out var methodLine, out var methodColumn))
		{
			if (memberLineOffset > 0)
			{
				methodLine = ClampLine(methodSource, methodLine + memberLineOffset);
				methodColumn = GetLeadingWhitespaceColumn(methodSource, methodLine);
			}
			return new CSharpSourceDocument(DefaultFileName, methodSource, methodLine, methodColumn, methodContext, ContextFileName);
		}
		if (memberLineOffset > 0 && focus is not null)
			targetLine = ClampLine(vbText, targetLine + memberLineOffset);
		return new CSharpSourceDocument(DefaultFileName, vbText, targetLine, GetLeadingWhitespaceColumn(vbText, targetLine));
	}

	public CSharpSourceDocument CreateNewTypeSource(string @namespace, string? suggestedName = null) =>
		CreateNewTypeSource(new NewTypeOptions { Namespace = @namespace ?? "", Name = suggestedName ?? "" });

	public CSharpSourceDocument CreateNewTypeSource(NewTypeOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var text = BuildNewTypeSource(options);
		var typeLine = FindLine(text, line => line.Contains(" Class ", StringComparison.Ordinal) || line.TrimStart().StartsWith("Class ", StringComparison.Ordinal) ||
			line.Contains(" Structure ", StringComparison.Ordinal) || line.Contains(" Interface ", StringComparison.Ordinal) ||
			line.Contains(" Enum ", StringComparison.Ordinal) || line.Contains(" Delegate ", StringComparison.Ordinal));
		int targetLine = text.Split('\n').Length > 1 ? typeLine + 1 : 1;
		targetLine = ClampLine(text, targetLine);
		return new CSharpSourceDocument(DefaultFileName, text, targetLine, 1);
	}

	public CSharpSourceDocument CreateAddMembersSource(LoadedAssembly assembly, int typeToken)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var targetType = CSharpEditorService.ResolveType(assembly, typeToken, out _);
		var decompiler = CreateDecompilerService();
		var result = decompiler.Decompile(assembly, typeToken, DecompilerLanguage.VisualBasic, targetType.Module);
		if (!result.Success || string.IsNullOrWhiteSpace(result.Text))
			throw new InvalidOperationException($"Failed to decompile type '{CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType)}' to Visual Basic: {result.Error ?? "empty output"}");
		var vbText = NormalizeGeneratedVb(result.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
		var root = VisualBasicSyntaxTree.ParseText(vbText, SkeletonParseOptions).GetRoot();
		var typeBlock = FindEditableTypeBlock(root, targetType);
		if (typeBlock is null || typeBlock.BlockStatement.DeclarationKeyword.IsKind(SyntaxKind.ModuleKeyword))
			return CreateTypeSource(assembly, typeToken, null, 0);
		var skeleton = BuildPartialTypeSource(root, typeBlock, memberText: null, out var targetLine, out var targetColumn);
		var context = MakeTypePartial(vbText, targetType) ?? vbText;
		return new CSharpSourceDocument(DefaultFileName, skeleton, targetLine, targetColumn, context, ContextFileName);
	}

	public CSharpSourceDocument CreateAssemblySource(LoadedAssembly assembly)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var decompiler = CreateDecompilerService();
		var result = decompiler.DecompileAssembly(assembly, assembly.Module, DecompilerLanguage.VisualBasic);
		if (!result.Success || string.IsNullOrWhiteSpace(result.Text))
			throw new InvalidOperationException($"Failed to decompile assembly attributes to Visual Basic: {result.Error ?? "empty output"}");
		var vb = ExtractVbAssemblyHeader(result.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
		return new CSharpSourceDocument(DefaultFileName, vb, 1, 1);
	}

	private static string ExtractVbAssemblyHeader(string fullSource)
	{
		var lines = fullSource.Split('\n');
		var kept = new List<string>();
		foreach (var raw in lines)
		{
			var trimmed = raw.Trim();
			if (trimmed.StartsWith("Imports ", StringComparison.Ordinal) ||
				trimmed.StartsWith("<Assembly:", StringComparison.Ordinal) ||
				trimmed.StartsWith("<Module:", StringComparison.Ordinal) ||
				trimmed.StartsWith("' Assembly", StringComparison.Ordinal) ||
				trimmed.StartsWith("' Module", StringComparison.Ordinal))
			{
				kept.Add(raw.TrimEnd());
				continue;
			}
			if (trimmed.Length == 0)
				continue;
			if (trimmed.StartsWith("Namespace ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Public ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Friend ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Private ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Module ", StringComparison.Ordinal) ||
				trimmed.StartsWith("Class ", StringComparison.Ordinal))
				break;
		}
		if (kept.Count == 0)
			return "' Assembly attributes\n";
		// Normalize VB attribute named arguments produced by the shared AST printer
		// (".Name = value" -> "Name:=value") and drop compiler-reserved module attributes
		// that Roslyn adds itself (matching the C# editor's RefSafetyRules handling).
		var normalized = new List<string>(kept.Count);
		foreach (var line in kept)
		{
			if (line.Contains("RefSafetyRules(", StringComparison.Ordinal))
				continue;
			var fixedLine = Regex.Replace(line, @"\.([A-Za-z_][A-Za-z0-9_]*)\s*=\s*", "$1:=");
			normalized.Add(fixedLine);
		}
		return string.Join("\n", normalized) + "\n";
	}

	private DecompilerService CreateDecompilerService()
	{
		var service = new DecompilerService();
		try
		{
			var src = DecompilerPreferences;
			if (src is not null)
			{
				foreach (var prop in typeof(DecompilerPreferences).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
				{
					if (!prop.CanRead || !prop.CanWrite)
						continue;
					try { prop.SetValue(service.Preferences, prop.GetValue(src)); }
					catch { }
				}
			}
			// Visual Basic has no async-iterator syntax; emit the state machine so decompiled
			// edit sources compile (same approach as ProjectExportPostProcessor's VB export).
			service.Preferences.AsyncEnumerator = false;
		}
		catch
		{
		}
		return service;
	}

	private static readonly HashSet<string> VbNullableValueTypes = new(StringComparer.OrdinalIgnoreCase)
	{
		"Boolean", "Byte", "SByte", "Short", "UShort", "Integer", "UInteger", "Long", "ULong",
		"Single", "Double", "Decimal", "Date", "Char", "IntPtr", "UIntPtr", "System.Boolean", "System.Byte",
		"System.SByte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64",
		"System.UInt64", "System.Single", "System.Double", "System.Decimal", "System.Date", "System.DateTime",
		"System.Char", "System.IntPtr", "System.UIntPtr", "System.Guid", "System.TimeSpan",
	};

	private static string NormalizeGeneratedVb(string vbText)
	{
		// VB has no nullable-reference-type '?' annotation (it is only valid for value types such
		// as Integer?/Date?). Decompiled C# annotations like String?/Object?/Foo? are stripped
		// while Nullable(Of T) value types keep their '?'.
		vbText = Regex.Replace(vbText, @"\b([A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\?", m =>
		{
			var name = m.Groups[1].Value;
			var last = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
			return VbNullableValueTypes.Contains(last) ? m.Value : name;
		});
		vbText = Regex.Replace(vbText, @"\)\?", ")");
		return vbText;
	}

	private static string EnsurePartial(string vbText, TypeDef targetType)
	{
		try
		{
			var simpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
			if (simpleName.Length == 0)
				return vbText;
			var lines = vbText.Split('\n');
			var changed = false;
			for (int i = 0; i < lines.Length; i++)
			{
				var line = lines[i];
				if (Regex.IsMatch(line, @"^\s*(?:(?:Public|Private|Protected|Friend|Shared|MustInherit|NotInheritable)\s+)*(?:Class|Structure)\s+" + Regex.Escape(simpleName) + @"\b", RegexOptions.IgnoreCase) &&
					!Regex.IsMatch(line, @"\bPartial\b", RegexOptions.IgnoreCase))
				{
					var idx = line.IndexOf("Class", StringComparison.OrdinalIgnoreCase);
					var structIdx = line.IndexOf("Structure", StringComparison.OrdinalIgnoreCase);
					if (idx < 0 || (structIdx >= 0 && structIdx < idx))
						idx = structIdx;
					if (idx >= 0)
					{
						lines[i] = line[..idx] + "Partial " + line[idx..];
						changed = true;
					}
				}
			}
			return changed ? string.Join('\n', lines) : vbText;
		}
		catch
		{
			return vbText;
		}
	}

	private static int DetermineTargetLine(string vbText, IMDTokenProvider? member, TypeDef type, int token, int fallbackLine)
	{
		try
		{
			var map = VisualBasicDecompiler.ParseTokenLines(vbText);
			if (map.TryGetValue(token, out var mapped) && mapped > 0)
				return ClampLine(vbText, mapped);
			if (member is IMemberDef mdef)
			{
				var name = DisplayFormatter.StripArity(mdef.Name?.String ?? "");
				if (name.Length > 0)
				{
					var tokenComments = VisualBasicDecompiler.ParseTokenLines(vbText);
					if (tokenComments.TryGetValue(unchecked((int)mdef.MDToken.Raw), out var memberLine) && memberLine > 0)
						return ClampLine(vbText, memberLine);
					var line = FindLine(vbText, l =>
					{
						var t = l.Trim();
						if (!t.Contains(name, StringComparison.OrdinalIgnoreCase))
							return false;
						if (mdef is MethodDef)
							return t.StartsWith("Sub ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Sub ", StringComparison.OrdinalIgnoreCase) ||
								t.StartsWith("Function ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Function ", StringComparison.OrdinalIgnoreCase) ||
								t.StartsWith("Operator ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Operator ", StringComparison.OrdinalIgnoreCase);
						if (mdef is PropertyDef)
							return t.StartsWith("Property ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Property ", StringComparison.OrdinalIgnoreCase);
						if (mdef is EventDef)
							return t.StartsWith("Event ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Event ", StringComparison.OrdinalIgnoreCase);
						return t.StartsWith("Dim ", StringComparison.OrdinalIgnoreCase) || t.Contains(" Dim ", StringComparison.OrdinalIgnoreCase) ||
							t.StartsWith("Private ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Public ", StringComparison.OrdinalIgnoreCase) ||
							t.StartsWith("Friend ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Protected ", StringComparison.OrdinalIgnoreCase);
					});
					if (line > 0)
						return ClampLine(vbText, line);
				}
			}
			var typeName = DisplayFormatter.StripArity(type.Name?.String ?? "");
			if (typeName.Length > 0)
			{
				var line = FindLine(vbText, l =>
					Regex.IsMatch(l, @"\b(?:Class|Structure|Module|Interface|Enum)\s+" + Regex.Escape(typeName) + @"\b", RegexOptions.IgnoreCase));
				if (line > 0)
					return ClampLine(vbText, line);
			}
		}
		catch
		{
		}
		return ClampLine(vbText, fallbackLine > 0 ? fallbackLine : 1);
	}

	private static TypeBlockSyntax? FindEditableTypeBlock(SyntaxNode root, TypeDef targetType)
	{
		if (targetType.DeclaringType is not null)
			return null;
		var simpleName = DisplayFormatter.StripArity(targetType.Name?.String ?? "");
		if (simpleName.Length == 0)
			return null;
		foreach (var typeBlock in root.DescendantNodes().OfType<TypeBlockSyntax>())
		{
			if (!string.Equals(typeBlock.BlockStatement.Identifier.ValueText, simpleName, StringComparison.OrdinalIgnoreCase))
				continue;
			if (typeBlock.Parent is CompilationUnitSyntax or NamespaceBlockSyntax)
				return typeBlock;
		}
		return null;
	}

	private static bool TryCreateMethodPartialSource(string text, TypeDef targetType, MethodDef method, int suggestedLine,
		out string methodSource, out string contextSource, out int targetLine, out int targetColumn)
	{
		methodSource = "";
		contextSource = "";
		targetLine = 1;
		targetColumn = 1;
		try
		{
			var root = VisualBasicSyntaxTree.ParseText(text, SkeletonParseOptions).GetRoot();
			var typeBlock = FindEditableTypeBlock(root, targetType);
			if (typeBlock is null || typeBlock.BlockStatement.DeclarationKeyword.IsKind(SyntaxKind.ModuleKeyword))
				return false;

			var lines = text.Split('\n');
			var lineNumber = Math.Clamp(suggestedLine, 1, lines.Length);
			var lineOffset = 0;
			for (var i = 0; i < lineNumber - 1; i++)
				lineOffset += lines[i].Length + 1;

			StatementSyntax? targetMember = null;
			foreach (var member in typeBlock.Members)
			{
				if (member.FullSpan.Start <= lineOffset && lineOffset < member.FullSpan.End)
				{
					targetMember = member;
					break;
				}
			}
			if (targetMember is null)
			{
				var name = DisplayFormatter.StripArity(method.Name?.String ?? "");
				if (method.IsConstructor)
				{
					targetMember = typeBlock.Members.OfType<ConstructorBlockSyntax>().FirstOrDefault();
				}
				else if (name.Length > 0)
				{
					targetMember = typeBlock.Members.FirstOrDefault(m =>
						string.Equals(GetMemberName(m), name, StringComparison.OrdinalIgnoreCase));
				}
			}
			if (targetMember is null)
				return false;

			var memberFull = text.Substring(targetMember.FullSpan.Start, targetMember.FullSpan.Length).Replace("\r\n", "\n").Replace('\r', '\n');
			var memberSpanText = text.Substring(targetMember.SpanStart, targetMember.Span.Length).Replace("\r\n", "\n").Replace('\r', '\n');
			var memberBody = TrimOuterBlankLines(memberFull);
			if (memberBody.Length == 0)
				return false;

			methodSource = BuildPartialTypeSource(root, typeBlock, memberBody, out targetLine, out targetColumn, memberSpanText);
			contextSource = BuildContextSourceWithMemberRemoved(text, typeBlock, targetMember);
			return !string.IsNullOrWhiteSpace(contextSource);
		}
		catch
		{
			return false;
		}
	}

	private static string GetMemberName(StatementSyntax member) => member switch
	{
		MethodBlockSyntax mb => mb.SubOrFunctionStatement.Identifier.ValueText,
		MethodStatementSyntax ms => ms.Identifier.ValueText,
		PropertyBlockSyntax pb => pb.PropertyStatement.Identifier.ValueText,
		PropertyStatementSyntax ps => ps.Identifier.ValueText,
		EventBlockSyntax eb => eb.EventStatement.Identifier.ValueText,
		EventStatementSyntax es => es.Identifier.ValueText,
		ConstructorBlockSyntax => ".ctor",
		_ => "",
	};

	private static string BuildPartialTypeSource(SyntaxNode root, TypeBlockSyntax typeBlock, string? memberText,
		out int targetLine, out int targetColumn, string? searchSnippet = null)
	{
		targetLine = 1;
		targetColumn = 1;
		var sb = new StringBuilder();
		if (root is CompilationUnitSyntax unit)
		{
			foreach (var optionStatement in unit.Options)
				sb.Append(optionStatement.ToFullString().TrimEnd()).Append('\n');
			foreach (var importStatement in unit.Imports)
				sb.Append(importStatement.ToFullString().TrimEnd()).Append('\n');
		}

		var namespaces = typeBlock.Ancestors().OfType<NamespaceBlockSyntax>().Reverse().ToList();
		var indent = "";
		foreach (var ns in namespaces)
		{
			sb.Append(indent).Append("Namespace ").Append(ns.NamespaceStatement.Name.ToString()).Append('\n');
			indent += "\t";
		}

		var headerLine = sb.ToString().Count(ch => ch == '\n') + 1;
		sb.Append(indent).Append(BuildPartialTypeHeader(typeBlock)).Append('\n');
		var keyword = typeBlock.BlockStatement.DeclarationKeyword.Text.Trim();

		var targetFirstLine = "";
		if (!string.IsNullOrWhiteSpace(memberText))
		{
			var normalizedMember = memberText.Replace("\r\n", "\n").Replace('\r', '\n');
			var memberLines = normalizedMember.Split('\n');
			var baseIndent = GetCommonIndent(memberLines);
			var snippet = (searchSnippet ?? memberText).Replace("\r\n", "\n").Split('\n')
				.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "";
			targetFirstLine = snippet.Length > 80 ? snippet[..80] : snippet;
			foreach (var line in memberLines)
			{
				if (string.IsNullOrWhiteSpace(line))
					sb.Append('\n');
				else
					sb.Append(indent).Append('\t').Append(RemoveIndent(line, baseIndent)).Append('\n');
			}
			sb.Append(indent).Append("End ").Append(keyword).Append('\n');
		}
		else
		{
			// Add Class Members: leave one empty line inside the partial type for the new member.
			sb.Append('\n');
			sb.Append(indent).Append("End ").Append(keyword).Append('\n');
		}
		for (var i = namespaces.Count - 1; i >= 0; i--)
			sb.Append(new string('\t', i)).Append("End Namespace").Append('\n');

		var built = sb.ToString();
		if (!string.IsNullOrWhiteSpace(memberText) && targetFirstLine.Length > 0)
		{
			var builtLines = built.Split('\n');
			for (var i = 0; i < builtLines.Length; i++)
			{
				var trimmed = builtLines[i].Trim();
				if (trimmed.Length == 0)
					continue;
				if (trimmed == targetFirstLine || trimmed.StartsWith(targetFirstLine, StringComparison.Ordinal) ||
					targetFirstLine.StartsWith(trimmed, StringComparison.Ordinal))
				{
					targetLine = i + 1;
					targetColumn = builtLines[i].Length - builtLines[i].TrimStart().Length + 1;
					return built;
				}
			}
		}
		else if (string.IsNullOrWhiteSpace(memberText))
		{
			targetLine = headerLine + 1;
			targetColumn = 1;
			return built;
		}
		var builtLinesFallback = built.Split('\n');
		for (var i = 0; i < builtLinesFallback.Length; i++)
		{
			if (builtLinesFallback[i].TrimStart().StartsWith("End " + keyword, StringComparison.OrdinalIgnoreCase))
			{
				targetLine = i + 1;
				targetColumn = builtLinesFallback[i].Length - builtLinesFallback[i].TrimStart().Length + 1;
				return built;
			}
		}
		return built;
	}

	private static string BuildPartialTypeHeader(TypeBlockSyntax typeBlock)
	{
		var statement = typeBlock.BlockStatement;
		var modifiers = statement.Modifiers
			.Where(m => !m.IsKind(SyntaxKind.PartialKeyword))
			.Select(m => m.Text)
			.ToList();
		modifiers.Add("Partial");
		var keyword = statement.DeclarationKeyword.Text;
		var typeParameters = statement.TypeParameterList?.ToString() ?? "";
		return string.Join(" ", modifiers) + " " + keyword + " " + statement.Identifier.Text + typeParameters;
	}

	private static string? MakeTypePartial(string text, TypeDef targetType)
	{
		try
		{
			var root = VisualBasicSyntaxTree.ParseText(text, SkeletonParseOptions).GetRoot();
			var typeBlock = FindEditableTypeBlock(root, targetType);
			if (typeBlock is null)
				return null;
			if (typeBlock.BlockStatement.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
				return text;
			var insertAt = typeBlock.BlockStatement.DeclarationKeyword.SpanStart;
			if (insertAt < 0 || insertAt > text.Length)
				return null;
			return text.Insert(insertAt, "Partial ");
		}
		catch
		{
			return null;
		}
	}

	private static string BuildContextSourceWithMemberRemoved(string text, TypeBlockSyntax typeBlock, StatementSyntax member)
	{
		var updated = text;
		var start = member.FullSpan.Start;
		var length = member.FullSpan.Length;
		if (start >= 0 && start + length <= updated.Length)
			updated = updated.Remove(start, length);
		if (!typeBlock.BlockStatement.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
		{
			var insertAt = typeBlock.BlockStatement.DeclarationKeyword.SpanStart;
			if (insertAt >= 0 && insertAt <= updated.Length)
				updated = updated.Insert(insertAt, "Partial ");
		}
		return updated;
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
		return line;
	}

	private static int FindLine(string text, Func<string, bool> predicate)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		for (int i = 0; i < lines.Length; i++)
			if (predicate(lines[i]))
				return i + 1;
		return -1;
	}

	private static int FindEmptyClassBodyLine(string text)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		int classLine = -1;
		for (int i = 0; i < lines.Length; i++)
		{
			if (Regex.IsMatch(lines[i], @"^\s*(?:Partial\s+)?(?:Public\s+|Private\s+|Protected\s+|Friend\s+|Shared\s+)*(?:Class|Structure)\s+", RegexOptions.IgnoreCase))
			{
				classLine = i;
				break;
			}
		}
		if (classLine < 0)
			return 1;
		return Math.Min(lines.Length, classLine + 2);
	}

	private static int ClampLine(string text, int line)
	{
		var count = Math.Max(1, text.Split('\n').Length);
		return Math.Clamp(line, 1, count);
	}

	private static int GetLeadingWhitespaceColumn(string text, int lineNumber)
	{
		var lines = text.Split('\n');
		if (lineNumber < 1 || lineNumber > lines.Length)
			return 1;
		var line = lines[lineNumber - 1];
		int i = 0;
		while (i < line.Length && char.IsWhiteSpace(line[i]))
			i++;
		return i + 1;
	}

	private static string BuildNewTypeSource(NewTypeOptions options)
	{
		var sb = new StringBuilder();
		var ns = (options.Namespace ?? "").Trim();
		void Line(string text, int indent = 0)
		{
			sb.Append('\t', indent).Append(text).Append('\n');
		}
		string accessibility = options.Accessibility switch
		{
			NewTypeAccessibility.Internal => "Friend ",
			NewTypeAccessibility.Protected => "Protected ",
			NewTypeAccessibility.ProtectedInternal => "Protected Friend ",
			NewTypeAccessibility.Private => "Private ",
			_ => "Public ",
		};
		string modifiers(bool allowStatic = true, bool allowAbstract = true, bool allowSealed = true)
		{
			var result = accessibility;
			if (allowStatic && options.IsStatic)
				result += "Shared ";
			if (allowAbstract && options.IsAbstract)
				result += "MustInherit ";
			if (allowSealed && options.IsSealed)
				result += "NotInheritable ";
			if (options.IsPartial)
				result += "Partial ";
			return result;
		}
		var name = string.IsNullOrWhiteSpace(options.Name) ? "NewClass" : options.Name.Trim();
		var indent = 0;
		if (ns.Length > 0)
		{
			Line("Namespace " + ns);
			indent = 1;
		}
		switch (options.Kind)
		{
		case NewTypeKind.Struct:
			Line(modifiers(allowStatic: false, allowAbstract: false, allowSealed: false) + "Structure " + name, indent);
			if (!string.IsNullOrWhiteSpace(options.BaseType))
				Line("Inherits " + options.BaseType.Trim(), indent + 1);
			Line("End Structure", indent);
			break;
		case NewTypeKind.Interface:
			Line(accessibility + (options.IsPartial ? "Partial " : "") + "Interface " + name, indent);
			Line("End Interface", indent);
			break;
		case NewTypeKind.Enum:
			Line(accessibility + "Enum " + name, indent);
			Line("Value1", indent + 1);
			Line("End Enum", indent);
			break;
		case NewTypeKind.Delegate:
			Line(accessibility + "Delegate Sub " + name + "()", indent);
			break;
		default:
			Line(modifiers() + "Class " + name, indent);
			if (!string.IsNullOrWhiteSpace(options.BaseType))
				Line("Inherits " + options.BaseType.Trim(), indent + 1);
			Line("End Class", indent);
			break;
		}
		if (ns.Length > 0)
			Line("End Namespace");
		return sb.ToString();
	}

	private static string ConvertCSharpAssemblyInfoToVb(string csharpSource)
	{
		try
		{
			var tree = CS.CSharpSyntaxTree.ParseText(csharpSource ?? "");
			var root = (CSS.CompilationUnitSyntax)tree.GetRoot();
			var imports = new List<string>();
			foreach (var u in root.Usings)
			{
				if (u.Alias is not null)
					continue;
				var ns = u.Name?.ToString() ?? "";
				if (ns.Length > 0)
					imports.Add("Imports " + ns);
			}
			var attrs = new List<string>();
			foreach (var list in root.AttributeLists)
			{
				var target = list.Target?.Identifier.ValueText.ToLowerInvariant() ?? "";
				if (target is not ("assembly" or "module"))
					continue;
				var vbTarget = target == "assembly" ? "Assembly" : "Module";
				var items = new List<string>();
				foreach (var attr in list.Attributes)
				{
					var name = attr.Name.ToString();
					if (attr.ArgumentList is { } argList)
					{
						var args = new List<string>();
						foreach (var arg in argList.Arguments)
						{
							var expr = FormatCSharpAttributeExpression(arg.Expression);
							if (arg.NameEquals is { } nameEq)
								args.Add(nameEq.Name.Identifier.ValueText + ":=" + expr);
							else if (arg.NameColon is { } nameColon)
								args.Add(nameColon.Name.Identifier.ValueText + ":=" + expr);
							else
								args.Add(expr);
						}
						items.Add(name + "(" + string.Join(", ", args) + ")");
					}
					else
					{
						items.Add(name);
					}
				}
				if (items.Count > 0)
					attrs.Add("<" + vbTarget + ": " + string.Join(", ", items) + ">");
			}
			var sb = new StringBuilder();
			foreach (var imp in imports)
				sb.AppendLine(imp);
			if (imports.Count > 0 && attrs.Count > 0)
				sb.AppendLine();
			foreach (var attr in attrs)
				sb.AppendLine(attr);
			if (sb.Length == 0)
				sb.AppendLine("' Assembly attributes");
			return sb.ToString();
		}
		catch
		{
			var sb = new StringBuilder();
			foreach (var raw in (csharpSource ?? "").Replace("\r\n", "\n").Split('\n'))
			{
				var line = raw.Trim();
				if (line.StartsWith("using ", StringComparison.Ordinal) && line.EndsWith(';'))
					sb.AppendLine("Imports " + line[6..^1].Trim());
				else if (line.StartsWith("[assembly:", StringComparison.Ordinal) && line.EndsWith(']'))
					sb.AppendLine("<Assembly: " + line[10..^1].Trim() + ">");
				else if (line.StartsWith("[module:", StringComparison.Ordinal) && line.EndsWith(']'))
					sb.AppendLine("<Module: " + line[8..^1].Trim() + ">");
				else if (line.StartsWith("//", StringComparison.Ordinal))
					sb.AppendLine("'" + line[2..]);
			}
			if (sb.Length == 0)
				sb.AppendLine("' Assembly attributes");
			return sb.ToString();
		}
	}

	private static string FormatCSharpAttributeExpression(CSS.ExpressionSyntax expr)
	{
		switch (expr)
		{
		case CSS.TypeOfExpressionSyntax typeOf:
			return "GetType(" + typeOf.Type.ToString() + ")";
		case CSS.LiteralExpressionSyntax literal:
			return literal.Token.Text;
		case CSS.PrefixUnaryExpressionSyntax unary:
			return unary.OperatorToken.Text + FormatCSharpAttributeExpression(unary.Operand);
		case CSS.ParenthesizedExpressionSyntax paren:
			return "(" + FormatCSharpAttributeExpression(paren.Expression) + ")";
		case CSS.MemberAccessExpressionSyntax ma:
			return FormatCSharpAttributeExpression(ma.Expression) + "." + ma.Name.ToString();
		case CSS.InvocationExpressionSyntax inv:
			{
				var args = inv.ArgumentList.Arguments.Select(a => FormatCSharpAttributeExpression(a.Expression));
				return FormatCSharpAttributeExpression(inv.Expression) + "(" + string.Join(", ", args) + ")";
			}
		case CSS.ArrayCreationExpressionSyntax arr:
			{
				var elems = arr.Initializer?.Expressions.Select(FormatCSharpAttributeExpression) ?? Enumerable.Empty<string>();
				return "{ " + string.Join(", ", elems) + " }";
			}
		case CSS.ImplicitArrayCreationExpressionSyntax iarr:
			return "{ " + string.Join(", ", iarr.Initializer.Expressions.Select(FormatCSharpAttributeExpression)) + " }";
		case CSS.CastExpressionSyntax cast:
			return "CType(" + FormatCSharpAttributeExpression(cast.Expression) + ", " + cast.Type.ToString() + ")";
		case CSS.IdentifierNameSyntax id:
			return id.Identifier.ValueText;
		case CSS.PredefinedTypeSyntax pre:
			return pre.ToString();
		default:
			return expr.ToString().Replace("typeof(", "GetType(", StringComparison.Ordinal);
		}
	}

	private sealed record CompilationInput(
		VisualBasicCompilation Compilation,
		IReadOnlyList<SyntaxTree> Trees,
		IReadOnlyList<CSharpSourceDocument> Documents,
		string AssemblyName,
		byte[] TargetBytes,
		string TargetAssemblyName,
		byte[]? StrongNameKey,
		string? EditedTopTypeFullName,
		VisualBasicCompileOptions Options,
		VisualBasicParseOptions ParseOptions);

	private CompilationInput BuildCompilation(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, int typeTokenForCompile, bool checkAddTypeConflicts, VisualBasicCompileOptions options, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		var parseOptions = CreateParseOptions(options);
		var trees = new List<SyntaxTree>(documents.Count * 2);
		for (int i = 0; i < documents.Count; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var document = documents[i];
			var fileName = string.IsNullOrWhiteSpace(document.FileName) ? DefaultFileName : EnsureVbExtension(document.FileName);
			var tree = VisualBasicSyntaxTree.ParseText(document.Text ?? "", parseOptions, path: fileName, encoding: Encoding.UTF8, cancellationToken: cancellationToken);
			trees.Add(tree);
			if (!string.IsNullOrWhiteSpace(document.ContextText))
			{
				var contextName = string.IsNullOrWhiteSpace(document.ContextFileName) ? ContextFileName : EnsureVbExtension(document.ContextFileName!);
				trees.Add(VisualBasicSyntaxTree.ParseText(document.ContextText!, parseOptions, path: contextName, encoding: Encoding.UTF8, cancellationToken: cancellationToken));
			}
		}
		var targetBytes = assembly.GetInMemoryModuleBytes() ?? CSharpEditorService.ReadFileBytesUncachedOrCached(assembly.Path);
		var targetAssemblyName = CSharpEditorService.GetTargetAssemblySimpleName(assembly, targetBytes);
		var strongNameKey = CSharpEditorService.GetTemporaryAssemblyPublicKey(targetBytes);
		string? editedTopTypeFullName = null;
		if (!checkAddTypeConflicts && typeTokenForCompile != 0)
		{
			var editedType = CSharpEditorService.ResolveType(assembly, typeTokenForCompile, out _);
			while (editedType.DeclaringType is not null)
				editedType = editedType.DeclaringType;
			editedTopTypeFullName = string.IsNullOrEmpty(editedType.Namespace?.String)
				? editedType.Name?.String
				: editedType.Namespace!.String + "." + editedType.Name?.String;
		}
		var assemblyName = "DnSpyEdit_" + CSharpEditorService.CreateStableAssemblyId(assembly.Path);
		var references = CSharpEditorService.CreateMetadataReferences(
			assembly, targetBytes, targetAssemblyName, assemblyName, strongNameKey, editedTopTypeFullName, options.AdditionalReferencePaths).ToList();
		if (!options.EmbedVbCoreRuntime)
		{
			foreach (var vbAsm in new[] { "Microsoft.VisualBasic", "Microsoft.VisualBasic.Core" })
			{
				if (references.OfType<PortableExecutableReference>().Any(r => string.Equals(Path.GetFileNameWithoutExtension(r.FilePath ?? ""), vbAsm, StringComparison.OrdinalIgnoreCase)))
					continue;
				var path = FindTpaAssembly(vbAsm);
				if (path is not null)
					references.Add(MetadataReference.CreateFromFile(path));
			}
		}
		var compilationOptions = CreateCompilationOptions(options, strongNameKey);
		var compilation = VisualBasicCompilation.Create(assemblyName, trees, references, compilationOptions);
		return new CompilationInput(compilation, trees, documents, assemblyName, targetBytes, targetAssemblyName, strongNameKey, editedTopTypeFullName, options, parseOptions);
	}

	private static string EnsureVbExtension(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return DefaultFileName;
		if (name.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
			return name;
		var ext = Path.GetExtension(name);
		return ext.Length > 0 ? name[..^ext.Length] + ".vb" : name + ".vb";
	}

	private static string? FindTpaAssembly(string simpleName)
	{
		try
		{
			if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
			{
				foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
				{
					if (string.Equals(Path.GetFileNameWithoutExtension(path), simpleName, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
						return path;
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static VisualBasicParseOptions CreateParseOptions(VisualBasicCompileOptions options)
	{
		var langVersion = Microsoft.CodeAnalysis.VisualBasic.LanguageVersion.Latest;
		if (!string.IsNullOrWhiteSpace(options.LanguageVersion) &&
			Enum.TryParse<Microsoft.CodeAnalysis.VisualBasic.LanguageVersion>(options.LanguageVersion.Trim(), ignoreCase: true, out var parsed) &&
			Enum.IsDefined(parsed))
			langVersion = parsed;
		var symbols = new List<KeyValuePair<string, object>>();
		foreach (var part in (options.PreprocessorSymbols ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var s = part.Trim();
			if (s.Length == 0)
				continue;
			var index = s.IndexOf('=');
			if (index < 0)
			{
				symbols.Add(new KeyValuePair<string, object>(s, true));
				continue;
			}
			var name = s[..index].Trim();
			var value = s[(index + 1)..].Trim();
			if (name.Length == 0)
				continue;
			if (bool.TryParse(value, out var boolValue))
				symbols.Add(new KeyValuePair<string, object>(name, boolValue));
			else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
				symbols.Add(new KeyValuePair<string, object>(name, intValue));
			else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue))
				symbols.Add(new KeyValuePair<string, object>(name, doubleValue));
			else
			{
				if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
					value = value[1..^1];
				symbols.Add(new KeyValuePair<string, object>(name, value));
			}
		}
		return new VisualBasicParseOptions(langVersion, preprocessorSymbols: symbols, documentationMode: DocumentationMode.Parse);
	}

	private static VisualBasicCompilationOptions CreateCompilationOptions(VisualBasicCompileOptions options, byte[]? strongNameKey)
	{
		var compOptions = new VisualBasicCompilationOptions(
			OutputKind.DynamicallyLinkedLibrary,
			optionStrict: options.OptionStrict ? OptionStrict.On : OptionStrict.Off,
			optionInfer: options.OptionInfer,
			optionExplicit: options.OptionExplicit,
			optionCompareText: !options.OptionCompareBinary,
			embedVbCoreRuntime: options.EmbedVbCoreRuntime,
			optimizationLevel: options.Optimize ? OptimizationLevel.Release : OptimizationLevel.Debug,
			checkOverflow: options.CheckOverflow,
			concurrentBuild: true,
			deterministic: false,
			generalDiagnosticOption: ReportDiagnostic.Default);
		if (strongNameKey is not null)
		{
			compOptions = compOptions
				.WithCryptoPublicKey(ImmutableArray.Create(strongNameKey))
				.WithDelaySign(true);
		}
		return compOptions;
	}

	public async Task<CSharpCompileResult> CompileAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		if (typeToken != 0)
			CSharpEditorService.ResolveType(assembly, typeToken, out _);
		return CompileCore(assembly, documents, checkAddTypeConflicts: typeToken == 0, cancellationToken, typeToken, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default);
	}

	public async Task<CSharpCompileResult> CompileAndApplyAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		var targetType = CSharpEditorService.ResolveType(assembly, typeToken, out _);
		var targetFullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(targetType);
		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: false, cancellationToken, typeToken, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;
		try
		{
			CSharpEditorService.ApplyCompiledModule(assembly, compileResult.AssemblyBytes, targetFullName, isAddTypes: false, documents, null);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CSharpEditorService.CreateFailureResult("VBED0002", $"Failed to merge compiled type '{targetFullName}': {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	public async Task<CSharpCompileResult> CompileAndAddTypesAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: true, cancellationToken, 0, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;
		try
		{
			CSharpEditorService.ApplyCompiledModule(assembly, compileResult.AssemblyBytes, null, isAddTypes: true, documents, null);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CSharpEditorService.CreateFailureResult("VBED0002", $"Failed to add compiled types: {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	public async Task<CSharpCompileResult> CompileAndApplyAssemblyAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(documents);
		var compileResult = CompileCore(assembly, documents, checkAddTypeConflicts: false, cancellationToken, 0, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default);
		if (!compileResult.Success || compileResult.AssemblyBytes is null)
			return compileResult;
		try
		{
			CSharpEditorService.ApplyCompiledAssemblyInfo(assembly, compileResult.AssemblyBytes);
			return compileResult;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return CSharpEditorService.CreateFailureResult("VBED0002", $"Failed to apply assembly attributes: {ex.Message}", documents, compileResult.Elapsed);
		}
	}

	private CSharpCompileResult CompileCore(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, bool checkAddTypeConflicts, CancellationToken cancellationToken, int typeTokenForCompile, VisualBasicCompileOptions options)
	{
		var sw = Stopwatch.StartNew();
		if (documents.Count == 0)
			return CSharpEditorService.CreateFailureResult("VBED0005", "No source documents were provided.", documents, sw.Elapsed);
		try
		{
			var input = BuildCompilation(assembly, documents, typeTokenForCompile, checkAddTypeConflicts, options, cancellationToken);
			using var peStream = new MemoryStream();
			cancellationToken.ThrowIfCancellationRequested();
			var emitResult = input.Compilation.Emit(peStream, cancellationToken: cancellationToken);
			var diagnostics = ConvertDiagnostics(emitResult.Diagnostics, documents);
			var hasErrors = diagnostics.Any(d => string.Equals(d.Severity, "Error", StringComparison.Ordinal));
			var success = emitResult.Success && !hasErrors && peStream.Length > 0;
			byte[]? bytes = success ? peStream.ToArray() : null;
			if (success && checkAddTypeConflicts)
			{
				var conflicts = CSharpEditorService.CheckAddTypeConflicts(assembly, bytes!, documents);
				if (conflicts.Count > 0)
				{
					sw.Stop();
					return new CSharpCompileResult(false, conflicts, null, null, sw.Elapsed);
				}
			}
			sw.Stop();
			return new CSharpCompileResult(success, diagnostics, bytes, null, sw.Elapsed);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			sw.Stop();
			var diagnostic = new CSharpDiagnosticInfo("Error", "VBED0000", ex.Message,
				documents.Count > 0 ? documents[0].FileName : DefaultFileName, 0, 0);
			return new CSharpCompileResult(false, [diagnostic], null, null, sw.Elapsed);
		}
	}

	private static List<CSharpDiagnosticInfo> ConvertDiagnostics(IEnumerable<Diagnostic> diagnostics, IReadOnlyList<CSharpSourceDocument> documents)
	{
		var fallbackFile = documents.Count > 0 ? documents[0].FileName : DefaultFileName;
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
			int line = 0, column = 0;
			if (diagnostic.Location.IsInSource)
			{
				line = lineSpan.StartLinePosition.Line + 1;
				column = lineSpan.StartLinePosition.Character + 1;
			}
			var helpUri = diagnostic.Descriptor.HelpLinkUri;
			if (string.IsNullOrWhiteSpace(helpUri) && diagnostic.Id.StartsWith("BC", StringComparison.OrdinalIgnoreCase))
				helpUri = "https://docs.microsoft.com/dotnet/visual-basic/misc/" + diagnostic.Id.ToLowerInvariant();
			result.Add(new CSharpDiagnosticInfo(severity, diagnostic.Id, diagnostic.GetMessage(CultureInfo.InvariantCulture), file, line, column,
				string.IsNullOrWhiteSpace(helpUri) ? null : helpUri));
		}
		return CSharpEditorService.SortDiagnostics(result);
	}

	// ---------------------------------------------------------------------
	// Roslyn VB IntelliSense (completion / signature help / quick info)
	// ---------------------------------------------------------------------

	private (CompilationInput Input, SyntaxTree ActiveTree, string Text)? BuildActiveDocument(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, VisualBasicCompileOptions options, CancellationToken cancellationToken)
	{
		if (documents.Count == 0)
			return null;
		var input = BuildCompilation(assembly, documents, typeToken, false, options, cancellationToken);
		return (input, input.Trees[0], documents[0].Text ?? "");
	}

	private static int GetOffset(string text, int line, int column)
	{
		line = Math.Max(1, line);
		column = Math.Max(1, column);
		int currentLine = 1;
		int index = 0;
		while (index < text.Length && currentLine < line)
		{
			if (text[index] == '\n')
				currentLine++;
			index++;
		}
		return Math.Clamp(index + column - 1, 0, text.Length);
	}

	public async Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		try
		{
			var built = BuildActiveDocument(assembly, typeToken, documents, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default, cancellationToken);
			if (built is null)
				return Array.Empty<CSharpCompletionItem>();
			var (input, tree, text) = built.Value;
			var position = GetOffset(text, line, column);
			var root = tree.GetRoot(cancellationToken);
			var semantic = input.Compilation.GetSemanticModel(tree);
			int prefixStart = position;
			while (prefixStart > 0 && IsIdentifierChar(text[prefixStart - 1]))
				prefixStart--;
			var prefix = text[prefixStart..position];
			INamespaceOrTypeSymbol? container = null;
			if (prefixStart > 0 && text[prefixStart - 1] == '.')
			{
				var dotPos = prefixStart - 1;
				var token = root.FindToken(Math.Max(0, dotPos));
				var memberAccess = token.Parent?.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>()
					.FirstOrDefault(m => m.OperatorToken.SpanStart <= dotPos && dotPos <= m.Name.SpanStart + 1);
				if (memberAccess is not null)
				{
					var typeInfo = semantic.GetTypeInfo(memberAccess.Expression, cancellationToken);
					container = typeInfo.Type as INamespaceOrTypeSymbol ?? typeInfo.Type?.OriginalDefinition as INamespaceOrTypeSymbol;
					if (container is null && semantic.GetSymbolInfo(memberAccess.Expression, cancellationToken).Symbol is INamespaceOrTypeSymbol nsOrType)
						container = nsOrType;
				}
			}
			// Visual Basic's LookupSymbols treats the name argument as an exact filter, so pass
			// null and apply prefix matching here for completion while typing.
			var symbols = semantic.LookupSymbols(position, container, name: null, includeReducedExtensionMethods: true);
			var results = new List<CSharpCompletionItem>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var symbol in symbols)
			{
				if (symbol is null || symbol.IsImplicitlyDeclared)
					continue;
				var name = GetCompletionName(symbol);
				if (string.IsNullOrEmpty(name) ||
					(prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
					!seen.Add(name))
					continue;
				var kind = symbol switch
				{
					IMethodSymbol => "Method",
					IPropertySymbol => "Property",
					IFieldSymbol => "Field",
					IEventSymbol => "Event",
					ILocalSymbol => "Local",
					IParameterSymbol => "Parameter",
					INamedTypeSymbol => "Class",
					INamespaceSymbol => "Namespace",
					_ => "Symbol",
				};
				results.Add(new CSharpCompletionItem(
					name,
					name,
					kind,
					symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
					prefixStart,
					prefix.Length,
					name.Length,
					name,
					symbol switch
					{
						IMethodSymbol m => m.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
						IPropertySymbol p => p.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
						_ => symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
					},
					symbol is IMethodSymbol ms ? ms.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) :
						symbol is IPropertySymbol ps ? ps.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) :
						symbol is IFieldSymbol fs ? fs.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) : null,
					GetXmlDocumentation(symbol)));
			}
			if (results.Count == 0 && prefix.Length > 0)
			{
				foreach (var kw in VisualBasicKeywords.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
					if (seen.Add(kw))
						results.Add(new CSharpCompletionItem(kw, kw, "Keyword", kw, prefixStart, prefix.Length, kw.Length, kw));
			}
			return results
				.OrderBy(r => r.DisplayText == prefix ? 0 : 1)
				.ThenBy(r => r.DisplayText, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return Array.Empty<CSharpCompletionItem>();
		}
	}

	private static readonly string[] VisualBasicKeywords =
	[
		"AddHandler", "AddressOf", "Alias", "And", "AndAlso", "As", "Boolean", "ByRef", "Byte", "ByVal", "Call",
		"Case", "Catch", "CBool", "CByte", "CChar", "CDate", "CDbl", "CDec", "Char", "CInt", "Class", "CLng",
		"CObj", "Const", "Continue", "CSByte", "CShort", "CSng", "CStr", "CType", "CUInt", "CULng", "CUShort",
		"Date", "Decimal", "Declare", "Default", "Delegate", "Dim", "DirectCast", "Do", "Double", "Each", "Else",
		"ElseIf", "End", "EndIf", "Enum", "Erase", "Error", "Event", "Exit", "False", "Finally", "For", "Friend",
		"Function", "Get", "GetType", "GetXmlNamespace", "Global", "GoSub", "GoTo", "Handles", "If", "Implements",
		"Imports", "In", "Inherits", "Integer", "Interface", "Is", "IsNot", "Let", "Lib", "Like", "Long", "Loop",
		"Me", "Mod", "Module", "MustInherit", "MustOverride", "MyBase", "MyClass", "Namespace", "Narrowing", "New",
		"Next", "Not", "Nothing", "NotInheritable", "NotOverridable", "Object", "Of", "On", "Operator", "Option",
		"Optional", "Or", "OrElse", "Out", "Overloads", "Overridable", "Overrides", "ParamArray", "Partial", "Private",
		"Property", "Protected", "Public", "RaiseEvent", "ReadOnly", "ReDim", "REM", "RemoveHandler", "Resume",
		"Return", "SByte", "Select", "Set", "Shadows", "Shared", "Short", "Single", "Static", "Step", "Stop",
		"String", "Structure", "Sub", "SyncLock", "Then", "Throw", "To", "True", "Try", "TryCast", "TypeOf",
		"UInteger", "ULong", "UShort", "Using", "Variant", "Wend", "When", "While", "Widening", "With", "WithEvents",
		"WriteOnly", "Xor",
	];

	private static bool IsIdentifierChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

	private static string GetCompletionName(ISymbol symbol) => symbol switch
	{
		INamedTypeSymbol type => type.Arity > 0 ? type.Name + "(Of " + new string(',', Math.Max(0, type.Arity - 1)) + ")" : type.Name,
		IMethodSymbol method => method.MethodKind == MethodKind.Constructor ? (method.ContainingType?.Name ?? "New") : method.Name,
		_ => symbol.Name,
	};

	private static string? GetXmlDocumentation(ISymbol symbol)
	{
		try
		{
			var doc = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: default);
			return string.IsNullOrWhiteSpace(doc) ? null : doc!.Trim();
		}
		catch
		{
			return null;
		}
	}

	public async Task<CSharpQuickInfo?> GetQuickInfoAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		try
		{
			var built = BuildActiveDocument(assembly, typeToken, documents, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default, cancellationToken);
			if (built is null)
				return null;
			var (input, tree, text) = built.Value;
			var position = GetOffset(text, line, column);
			if (position <= 0)
				return null;
			var root = tree.GetRoot(cancellationToken);
			var token = root.FindToken(Math.Min(position - 1, Math.Max(0, root.FullSpan.End - 1)));
			var semantic = input.Compilation.GetSemanticModel(tree);
			ISymbol? symbol = null;
			for (SyntaxNode? node = token.Parent; node is not null && symbol is null; node = node.Parent)
				symbol = semantic.GetSymbolInfo(node, cancellationToken).Symbol ?? semantic.GetDeclaredSymbol(node, cancellationToken);
			if (symbol is null)
				return null;
			var format = new SymbolDisplayFormat(
				globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
				typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
				genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
				memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeType,
				parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue,
				miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
			var textDisplay = symbol.ToDisplayString(format);
			var doc = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
			var kind = symbol switch
			{
				IMethodSymbol => "Method",
				IPropertySymbol => "Property",
				IFieldSymbol => "Field",
				INamedTypeSymbol => "Class",
				ILocalSymbol => "Local",
				IParameterSymbol => "Parameter",
				INamespaceSymbol => "Namespace",
				_ => "Symbol",
			};
			return new CSharpQuickInfo(textDisplay, string.IsNullOrWhiteSpace(doc) ? null : doc!.Trim(), kind, textDisplay);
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

	public async Task<CSharpSignatureHelp?> GetSignatureHelpAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, VisualBasicCompileOptions? options = null)
	{
		await Task.Yield();
		try
		{
			var built = BuildActiveDocument(assembly, typeToken, documents, options ?? DefaultCompileOptions ?? VisualBasicCompileOptions.Default, cancellationToken);
			if (built is null)
				return null;
			var (input, tree, text) = built.Value;
			var position = GetOffset(text, line, column);
			var root = tree.GetRoot(cancellationToken);
			var token = root.FindToken(Math.Max(0, position - 1));
			var invocation = token.Parent?.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
			if (invocation is null)
				return null;
			var argList = invocation.ArgumentList;
			int activeParameter = 0;
			foreach (var sep in argList.Arguments.GetSeparators())
				if (sep.SpanStart < position)
					activeParameter++;
			var semantic = input.Compilation.GetSemanticModel(tree);
			var symbolInfo = semantic.GetSymbolInfo(invocation, cancellationToken);
			var candidates = new List<ISymbol>();
			if (symbolInfo.Symbol is not null)
				candidates.Add(symbolInfo.Symbol);
			candidates.AddRange(symbolInfo.CandidateSymbols);
			var signatures = new List<CSharpSignatureItem>();
			foreach (var candidate in candidates)
			{
				ImmutableArray<IParameterSymbol> parameters = candidate switch
				{
					IMethodSymbol m => m.Parameters,
					IPropertySymbol p => p.Parameters,
					_ => ImmutableArray<IParameterSymbol>.Empty,
				};
				var ps = parameters.Select(p => new CSharpSignatureParameter(
					p.Name,
					p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
					p.IsOptional,
					p.HasExplicitDefaultValue ? p.ExplicitDefaultValue?.ToString() : null,
					GetXmlDocumentation(p))).ToList();
				signatures.Add(new CSharpSignatureItem(
					candidate.ToDisplayString(new SymbolDisplayFormat(
						globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
						typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
						genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
						memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType,
						parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue,
						miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes)),
					GetXmlDocumentation(candidate),
					ps,
					(candidate as IMethodSymbol)?.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
					candidate.ContainingType?.Name,
					candidate.Name));
			}
			if (signatures.Count == 0)
				return null;
			return new CSharpSignatureHelp(signatures, 0, Math.Clamp(activeParameter, 0, signatures[0].Parameters?.Count ?? 1));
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
}
