using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace DnSpy.Core;

/// <summary>
/// Splits decompiled C# type files into baseline-style main/designer sources using Roslyn syntax
/// trees. Mirrors baseline dnSpy MSBuild exporter classifications:
/// WinForms (InitializeComponent/Dispose + referenced fields -> .Designer.cs),
/// Settings (Default/setting properties + accessors/fields -> .Designer.cs) and
/// XAML (strip generated InitializeComponent/Connect/_CreateDelegate/entry point/bool fields and
/// IComponentConnector/IStyleConnector; main file becomes &lt;Type&gt;.xaml.cs).
/// </summary>
internal static class DesignerFileSplitter
{
	private sealed class SplitPlan
	{
		public HashSet<string> FieldNames { get; } = new(StringComparer.Ordinal);
		public HashSet<string> PropertyNames { get; } = new(StringComparer.Ordinal);
		public bool RemoveInitializeComponent { get; set; }
		public bool RemoveWinFormsDispose { get; set; }
		public bool RemoveConnectMethods { get; set; }
		public bool RemoveCreateDelegate { get; set; }
		public string? EntryPointName { get; set; }
		public int EntryPointParameterCount { get; set; }
		public bool RemoveXamlInterfaces { get; set; }
		public bool HasMoveMembers =>
			FieldNames.Count > 0 || PropertyNames.Count > 0 || RemoveInitializeComponent ||
			RemoveWinFormsDispose || RemoveConnectMethods || RemoveCreateDelegate || EntryPointName is not null;

		public bool ShouldRemoveMethod(MethodDeclarationSyntax method)
		{
			var name = method.Identifier.ValueText;
			int paramCount = method.ParameterList.Parameters.Count;
			if (RemoveInitializeComponent && name == "InitializeComponent" && paramCount == 0)
				return true;
			if (RemoveWinFormsDispose && name == "Dispose" && paramCount == 1 &&
				IsParameterType(method.ParameterList.Parameters[0], "bool", "Boolean"))
				return true;
			if (RemoveConnectMethods && name == "Connect" && paramCount == 2 &&
				IsParameterType(method.ParameterList.Parameters[0], "int", "Int32") &&
				IsParameterType(method.ParameterList.Parameters[1], "object", "Object"))
				return true;
			if (RemoveCreateDelegate && name == "_CreateDelegate" && paramCount == 2)
				return true;
			if (EntryPointName is not null && name == EntryPointName && paramCount == EntryPointParameterCount)
				return true;
			return false;
		}

		public bool ShouldRemoveMethod(string name, IReadOnlyList<string> parameterTypeNames)
		{
			int paramCount = parameterTypeNames.Count;
			if (RemoveInitializeComponent && name == "InitializeComponent" && paramCount == 0)
				return true;
			if (RemoveWinFormsDispose && name == "Dispose" && paramCount == 1 &&
				IsNamedParameterType(parameterTypeNames[0], "Boolean", "bool"))
				return true;
			if (RemoveConnectMethods && name == "Connect" && paramCount == 2 &&
				IsNamedParameterType(parameterTypeNames[0], "Integer", "Int32", "int") &&
				IsNamedParameterType(parameterTypeNames[1], "Object", "object"))
				return true;
			if (RemoveCreateDelegate && name == "_CreateDelegate" && paramCount == 2)
				return true;
			if (EntryPointName is not null && name == EntryPointName && paramCount == EntryPointParameterCount)
				return true;
			return false;
		}

		private static bool IsNamedParameterType(string typeText, params string[] names)
		{
			var normalized = (typeText ?? string.Empty).Trim();
			if (normalized.StartsWith("Global.", StringComparison.OrdinalIgnoreCase))
				normalized = normalized["Global.".Length..];
			if (normalized.StartsWith("System.", StringComparison.OrdinalIgnoreCase))
				normalized = normalized["System.".Length..];
			var dot = normalized.LastIndexOf('.');
			if (dot >= 0)
				normalized = normalized[(dot + 1)..];
			if (normalized.EndsWith("?", StringComparison.Ordinal))
				normalized = normalized[..^1];
			return names.Any(n => string.Equals(normalized, n, StringComparison.OrdinalIgnoreCase));
		}

		private static bool IsParameterType(ParameterSyntax parameter, string keyword, string typeName)
		{
			if (parameter.Type is null)
				return false;
			var text = parameter.Type.ToString();
			if (text.EndsWith("::" + typeName, StringComparison.Ordinal) || text.EndsWith("." + typeName, StringComparison.Ordinal))
				return true;
			if (text == keyword || text == typeName)
				return true;
			if (parameter.Type is PredefinedTypeSyntax predefined)
				return predefined.Keyword.ValueText == keyword;
			if (parameter.Type is IdentifierNameSyntax identifier)
				return identifier.Identifier.ValueText == typeName;
			return false;
		}
	}

	public static bool TrySplitWinForms(string source, TypeDef type, out string mainText, out string designerText, out string? error)
	{
		var plan = BuildWinFormsPlan(type);
		if (!plan.HasMoveMembers)
		{
			mainText = source;
			designerText = string.Empty;
			error = null;
			return false;
		}
		return TrySplit(source, type, plan, out mainText, out designerText, out error);
	}

	public static bool TrySplitSettings(string source, TypeDef type, out string mainText, out string designerText, out string? error)
	{
		var plan = BuildSettingsPlan(type);
		if (!plan.HasMoveMembers)
		{
			mainText = source;
			designerText = string.Empty;
			error = null;
			return false;
		}
		return TrySplit(source, type, plan, out mainText, out designerText, out error);
	}

	public static bool TrySplitXaml(string source, TypeDef type, out string mainText, out string? error)
	{
		var plan = BuildXamlPlan(type);
		mainText = source;
		error = null;
		if (!plan.HasMoveMembers && !plan.RemoveXamlInterfaces)
			return false;
		if (!TrySplitCore(source, type, plan, out var main, out _, out error))
		{
			mainText = source;
			return false;
		}
		mainText = main;
		return true;
	}

	public static bool TrySplitWinFormsVb(string source, TypeDef type, out string mainText, out string designerText, out string? error)
	{
		var plan = BuildWinFormsPlan(type);
		if (!plan.HasMoveMembers)
		{
			mainText = source;
			designerText = string.Empty;
			error = null;
			return false;
		}
		return TrySplitVb(source, type, plan, out mainText, out designerText, out error);
	}

	public static bool TrySplitSettingsVb(string source, TypeDef type, out string mainText, out string designerText, out string? error)
	{
		var plan = BuildSettingsPlan(type);
		if (!plan.HasMoveMembers)
		{
			mainText = source;
			designerText = string.Empty;
			error = null;
			return false;
		}
		return TrySplitVb(source, type, plan, out mainText, out designerText, out error);
	}

	public static bool TrySplitXamlVb(string source, TypeDef type, out string mainText, out string? error)
	{
		var plan = BuildXamlPlan(type);
		mainText = source;
		error = null;
		if (!plan.HasMoveMembers && !plan.RemoveXamlInterfaces)
			return false;
		if (!TrySplitVb(source, type, plan, out var main, out _, out error))
		{
			mainText = source;
			return false;
		}
		mainText = main;
		return true;
	}

	private static SplitPlan BuildWinFormsPlan(TypeDef type)
	{
		var plan = new SplitPlan();
		MethodDef? initialize = null;
		MethodDef? dispose = null;
		foreach (var method in type.Methods)
		{
			if (initialize is null && method.IsPrivate && !method.IsStatic && method.Name == "InitializeComponent" &&
				method.MethodSig.Params.Count == 0 && !method.IsStatic &&
				method.ReturnType.RemovePinnedAndModifiers().GetElementType() == ElementType.Void && method.Body is not null)
			{
				initialize = method;
			}
			if (dispose is null && method.Access == MethodAttributes.Family && !method.IsStatic &&
				method.Name == "Dispose" && method.MethodSig.Params.Count == 1 &&
				method.MethodSig.Params[0].RemovePinnedAndModifiers().GetElementType() == ElementType.Boolean &&
				method.ReturnType.RemovePinnedAndModifiers().GetElementType() == ElementType.Void && method.Body is not null)
			{
				dispose = method;
			}
		}
		if (initialize is not null)
		{
			plan.RemoveInitializeComponent = true;
			AddReferencedFields(plan, initialize, type, fieldsOnlyBool: false);
		}
		if (dispose is not null)
		{
			plan.RemoveWinFormsDispose = true;
			AddReferencedFields(plan, dispose, type, fieldsOnlyBool: false);
		}
		return plan;
	}

	private static SplitPlan BuildXamlPlan(TypeDef type)
	{
		var plan = new SplitPlan();
		var entryPoint = type.Module?.EntryPoint;
		if (entryPoint is not null && entryPoint.DeclaringType == type)
		{
			plan.EntryPointName = entryPoint.Name;
			plan.EntryPointParameterCount = entryPoint.MethodSig?.Params.Count ?? 0;
		}
		foreach (var method in type.Methods)
		{
			if (!method.IsStatic && method.Name == "InitializeComponent" && method.MethodSig?.Params.Count == 0 &&
				method.ReturnType.RemovePinnedAndModifiers().GetElementType() == ElementType.Void)
			{
				plan.RemoveInitializeComponent = true;
				if (method.Body is not null)
					AddReferencedFields(plan, method, type, fieldsOnlyBool: true);
			}
			if (IsXamlConnectMethod(method))
			{
				plan.RemoveConnectMethods = true;
				if (method.Body is not null)
					AddReferencedFields(plan, method, type, fieldsOnlyBool: false);
			}
			if (IsCreateDelegateMethod(method))
				plan.RemoveCreateDelegate = true;
		}
		plan.RemoveXamlInterfaces = true;
		return plan;
	}

	private static SplitPlan BuildSettingsPlan(TypeDef type)
	{
		var plan = new SplitPlan();
		foreach (var property in type.Properties)
		{
			if (IsDefaultSettingsProperty(property, type))
			{
				plan.PropertyNames.Add(property.Name);
				foreach (var method in property.GetMethods)
					AddReferencedFields(plan, method, type, fieldsOnlyBool: false);
				continue;
			}
			if (property.CustomAttributes.IsDefined("System.Configuration.DefaultSettingValueAttribute"))
				plan.PropertyNames.Add(property.Name);
		}
		return plan;
	}

	private static bool IsDefaultSettingsProperty(PropertyDef property, TypeDef type)
	{
		if (property.Name != "Default")
			return false;
		var getter = property.GetMethod;
		if (getter is null || !getter.IsStatic || property.SetMethod is not null || property.OtherMethods.Count != 0)
			return false;
		if (getter.MethodSig?.Params.Count != 0)
			return false;
		if (getter.ReturnType.RemovePinnedAndModifiers().TryGetTypeDef() != type)
			return false;
		return getter.Body is not null;
	}

	private static bool IsXamlConnectMethod(MethodDef method)
	{
		if (method.IsStatic || method.MethodSig?.Params.Count != 2)
			return false;
		if (method.ReturnType.RemovePinnedAndModifiers().GetElementType() != ElementType.Void)
			return false;
		var parameters = method.MethodSig.Params;
		if (parameters[0].RemovePinnedAndModifiers().GetElementType() != ElementType.I4 ||
			parameters[1].RemovePinnedAndModifiers().GetElementType() != ElementType.Object)
			return false;
		foreach (var o in method.Overrides)
		{
			var decl = o.MethodDeclaration;
			if (decl?.DeclaringType?.FullName is "System.Windows.Markup.IComponentConnector" or "System.Windows.Markup.IStyleConnector" &&
				decl.Name == "Connect")
				return true;
		}
		return method.Name == "Connect";
	}

	private static bool IsCreateDelegateMethod(MethodDef method)
	{
		if (method.Name != "_CreateDelegate" || method.IsStatic || !method.IsAssembly)
			return false;
		var sig = method.MethodSig;
		if (sig?.Params.Count != 2)
			return false;
		if (sig.RetType.RemovePinnedAndModifiers().FullName != "System.Delegate")
			return false;
		if (sig.Params[0].RemovePinnedAndModifiers().FullName != "System.Type")
			return false;
		return sig.Params[1].RemovePinnedAndModifiers().GetElementType() == ElementType.String;
	}

	private static void AddReferencedFields(SplitPlan plan, MethodDef method, TypeDef type, bool fieldsOnlyBool)
	{
		if (method.Body is null)
			return;
		foreach (var instruction in method.Body.Instructions)
		{
			if (instruction.Operand is not IField field)
				continue;
			if (field.DeclaringType != type)
				continue;
			if (fieldsOnlyBool && field.FieldSig?.Type.RemovePinnedAndModifiers().GetElementType() != ElementType.Boolean)
				continue;
			plan.FieldNames.Add(field.Name);
		}
	}

	private static bool TrySplit(string source, TypeDef type, SplitPlan plan, out string mainText, out string designerText, out string? error)
	{
		if (!TrySplitCore(source, type, plan, out var main, out var designer, out error))
		{
			mainText = source;
			designerText = string.Empty;
			return false;
		}
		mainText = main;
		designerText = designer ?? string.Empty;
		return true;
	}

	private static bool TrySplitCore(string source, TypeDef type, SplitPlan plan, out string mainText, out string? designerText, out string? error)
	{
		mainText = source;
		designerText = null;
		error = null;
		if (type.DeclaringType is not null)
		{
			error = $"Cannot split nested type '{type.FullName}'.";
			return false;
		}
		CompilationUnitSyntax root;
		try
		{
			root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetCompilationUnitRoot();
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			error = $"Could not parse source: {ex.Message}";
			return false;
		}

		var typeDecl = FindTypeDeclaration(root, type);
		if (typeDecl is null)
		{
			error = $"Type declaration '{type.Name}' was not found in decompiled source.";
			return false;
		}

		bool IsMovedMember(MemberDeclarationSyntax member)
		{
			switch (member)
			{
				case FieldDeclarationSyntax field:
					return field.Declaration.Variables.Any(v => plan.FieldNames.Contains(v.Identifier.ValueText));
				case PropertyDeclarationSyntax property:
					return plan.PropertyNames.Contains(property.Identifier.ValueText);
				case MethodDeclarationSyntax method:
					return plan.ShouldRemoveMethod(method);
				default:
					return false;
			}
		}

		var movedMembers = typeDecl.Members.Where(IsMovedMember).ToList();
		var keptMembers = typeDecl.Members.Where(m => !IsMovedMember(m)).ToList();
		if (movedMembers.Count == 0 && !plan.RemoveXamlInterfaces)
		{
			error = "No matching generated members were found in decompiled source.";
			return false;
		}

		var mainType = typeDecl.WithMembers(SyntaxFactory.List(keptMembers));
		mainType = AddPartialModifier(mainType);
		if (plan.RemoveXamlInterfaces)
			mainType = RemoveXamlInterfaces(mainType);

		var replaced = root.ReplaceNode(typeDecl, mainType);
		mainText = replaced.ToFullString();

		if (movedMembers.Count == 0)
		{
			designerText = null;
			return true;
		}

		var designerType = typeDecl
			.WithAttributeLists(default)
			.WithBaseList(null)
			.WithMembers(SyntaxFactory.List(movedMembers));
		designerType = AddPartialModifier(designerType);

		var designerMember = WrapInNamespaces(typeDecl, designerType);
		var designerRoot = SyntaxFactory.CompilationUnit()
			.WithExterns(root.Externs)
			.WithUsings(root.Usings)
			.WithMembers(SyntaxFactory.SingletonList(designerMember));
		designerText = designerRoot.NormalizeWhitespace("\t", "\n").ToFullString();
		return true;
	}

	private static bool TrySplitVb(string source, TypeDef type, SplitPlan plan, out string mainText, out string designerText, out string? error)
	{
		mainText = source;
		designerText = string.Empty;
		error = null;
		if (type.DeclaringType is not null)
		{
			error = $"Cannot split nested type '{type.FullName}'.";
			return false;
		}
		SyntaxTree vbTree;
		try
		{
			vbTree = Vb.VisualBasicSyntaxTree.ParseText(source, new Vb.VisualBasicParseOptions(Vb.LanguageVersion.Latest));
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			error = $"Could not parse Visual Basic source: {ex.Message}";
			return false;
		}
		var root = (VbSyntax.CompilationUnitSyntax)vbTree.GetRoot();
		var classBlock = root.DescendantNodes()
			.OfType<VbSyntax.ClassBlockSyntax>()
			.FirstOrDefault(b => b.Ancestors().OfType<VbSyntax.ClassBlockSyntax>().All(_ => false) &&
				string.Equals(GetVbTypeName(b.ClassStatement.Identifier.ValueText), type.Name, StringComparison.Ordinal));
		if (classBlock is null)
		{
			error = $"Type declaration '{type.Name}' was not found in decompiled Visual Basic source.";
			return false;
		}
		var sourceText = vbTree.GetText();
		var movedMembers = new List<VbSyntax.StatementSyntax>();
		foreach (var member in classBlock.Members)
		{
			if (IsVbMovedMember(member, plan))
				movedMembers.Add(member);
		}
		if (movedMembers.Count == 0 && !plan.RemoveXamlInterfaces)
		{
			error = "No matching generated members were found in decompiled Visual Basic source.";
			return false;
		}
		var edits = new List<(int Start, int End, string Replacement)>();
		foreach (var member in movedMembers)
		{
			var span = ExpandToFullLines(sourceText, member.FullSpan);
			edits.Add((span.Start, span.End, string.Empty));
		}
		var classStatement = classBlock.ClassStatement;
		var hasPartial = classStatement.Modifiers.Any(m => m.IsKind(Vb.SyntaxKind.PartialKeyword));
		if (!hasPartial)
			edits.Add((classStatement.ClassKeyword.SpanStart, classStatement.ClassKeyword.SpanStart, "Partial "));
		if (plan.RemoveXamlInterfaces)
		{
			foreach (var implementsStmt in classBlock.Implements)
			{
				var keptTypes = new List<string>();
				foreach (var ifaceType in implementsStmt.Types)
				{
					var typeText = sourceText.ToString(ifaceType.Span);
					if (IsXamlConnectorVbType(typeText))
						continue;
					keptTypes.Add(typeText);
				}
				if (keptTypes.Count == implementsStmt.Types.Count)
					continue;
				if (keptTypes.Count == 0)
				{
					var span = ExpandToFullLines(sourceText, implementsStmt.FullSpan);
					edits.Add((span.Start, span.End, string.Empty));
				}
				else
				{
					edits.Add((implementsStmt.SpanStart, implementsStmt.Span.End, "Implements " + string.Join(", ", keptTypes)));
				}
			}
		}
		mainText = ApplyTextEdits(source, edits);
		if (movedMembers.Count == 0)
			return true;
		designerText = BuildVbDesignerText(source, sourceText, root, classBlock, movedMembers);
		return true;
	}

	private static string GetVbTypeName(string name)
	{
		var idx = name.IndexOf('`', StringComparison.Ordinal);
		return idx >= 0 ? name[..idx] : name;
	}

	private static bool IsVbMovedMember(VbSyntax.StatementSyntax member, SplitPlan plan)
	{
		switch (member)
		{
			case VbSyntax.FieldDeclarationSyntax field:
				return field.Declarators.SelectMany(d => d.Names).Any(n => plan.FieldNames.Contains(n.Identifier.ValueText));
			case VbSyntax.PropertyBlockSyntax propertyBlock:
				return plan.PropertyNames.Contains(propertyBlock.PropertyStatement.Identifier.ValueText);
			case VbSyntax.PropertyStatementSyntax property:
				return plan.PropertyNames.Contains(property.Identifier.ValueText);
			case VbSyntax.MethodBlockSyntax methodBlock when methodBlock.SubOrFunctionStatement is VbSyntax.MethodStatementSyntax methodStatement:
				return plan.ShouldRemoveMethod(methodStatement.Identifier.ValueText, GetVbParameterTypes(methodStatement.ParameterList));
			case VbSyntax.MethodStatementSyntax methodStatement:
				return plan.ShouldRemoveMethod(methodStatement.Identifier.ValueText, GetVbParameterTypes(methodStatement.ParameterList));
			default:
				return false;
		}
	}

	private static List<string> GetVbParameterTypes(VbSyntax.ParameterListSyntax? parameterList)
	{
		var result = new List<string>();
		if (parameterList is null)
			return result;
		foreach (var parameter in parameterList.Parameters)
			result.Add(parameter.AsClause?.Type?.ToString() ?? string.Empty);
		return result;
	}

	private static bool IsXamlConnectorVbType(string typeText)
	{
		var text = typeText.Trim();
		var generic = text.IndexOf("(Of ", StringComparison.OrdinalIgnoreCase);
		if (generic >= 0)
			text = text[..generic];
		var dot = text.LastIndexOf('.');
		if (dot >= 0)
			text = text[(dot + 1)..];
		return text is "IComponentConnector" or "IStyleConnector";
	}

	private static TextSpan ExpandToFullLines(SourceText text, TextSpan span)
	{
		if (text.Length == 0)
			return new TextSpan(0, 0);
		var start = Math.Clamp(span.Start, 0, text.Length);
		var end = Math.Clamp(span.End, start, text.Length);
		var firstLine = text.Lines.GetLineFromPosition(start);
		var lastPosition = end > start ? end - 1 : start;
		var lastLine = text.Lines.GetLineFromPosition(Math.Clamp(lastPosition, 0, Math.Max(0, text.Length - 1)));
		return TextSpan.FromBounds(firstLine.Start, lastLine.EndIncludingLineBreak);
	}

	private static string ApplyTextEdits(string source, List<(int Start, int End, string Replacement)> edits)
	{
		if (edits.Count == 0)
			return source;
		var builder = new System.Text.StringBuilder(source);
		foreach (var edit in edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
		{
			if (edit.End < edit.Start || edit.Start < 0 || edit.End > builder.Length)
				continue;
			builder.Remove(edit.Start, edit.End - edit.Start);
			if (edit.Replacement.Length > 0)
				builder.Insert(edit.Start, edit.Replacement);
		}
		return builder.ToString();
	}

	private static string BuildVbDesignerText(string source, SourceText sourceText, VbSyntax.CompilationUnitSyntax root, VbSyntax.ClassBlockSyntax classBlock, List<VbSyntax.StatementSyntax> movedMembers)
	{
		var sb = new System.Text.StringBuilder();
		foreach (var import in root.Imports)
			sb.AppendLine(import.ToString().Trim());
		if (root.Imports.Count > 0)
			sb.AppendLine();

		var namespaces = classBlock.Ancestors().OfType<VbSyntax.NamespaceBlockSyntax>().Reverse().ToList();
		foreach (var ns in namespaces)
			sb.AppendLine(ns.NamespaceStatement.ToString().Trim());

		var classStatement = classBlock.ClassStatement;
		var headerStart = classStatement.Modifiers.Count > 0
			? classStatement.Modifiers[0].SpanStart
			: classStatement.ClassKeyword.SpanStart;
		var headerEnd = classStatement.Span.End;
		var classLine = sourceText.Lines.GetLineFromPosition(classStatement.SpanStart);
		var originalLinePrefix = source.Substring(classLine.Start, Math.Max(0, classStatement.SpanStart - classLine.Start));
		var indentLength = originalLinePrefix.Length - originalLinePrefix.TrimStart(' ', '	').Length;
		var indent = originalLinePrefix[..indentLength];
		var header = source.Substring(headerStart, Math.Max(0, headerEnd - headerStart));
		var hasPartial = classStatement.Modifiers.Any(m => m.IsKind(Vb.SyntaxKind.PartialKeyword));
		if (!hasPartial)
		{
			var relative = Math.Max(0, classStatement.ClassKeyword.SpanStart - headerStart);
			header = header.Insert(relative, "Partial ");
		}
		sb.Append(indent).AppendLine(header);
		foreach (var member in movedMembers)
		{
			var span = ExpandToFullLines(sourceText, member.FullSpan);
			var memberText = source.Substring(span.Start, span.Length).Trim('\r', '\n');
			if (memberText.Length > 0)
				sb.AppendLine(memberText);
		}
		sb.Append(indent).AppendLine("End Class");
		for (var i = namespaces.Count - 1; i >= 0; i--)
			sb.AppendLine("End Namespace");
		return sb.ToString();
	}

	private static TypeDeclarationSyntax? FindTypeDeclaration(CompilationUnitSyntax root, TypeDef type)
	{
		var name = type.Name;
		var ns = type.Namespace?.String ?? string.Empty;
		foreach (var decl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
		{
			if (decl.Identifier.ValueText != name)
				continue;
			if (decl.Parent is TypeDeclarationSyntax)
				continue;
			if (!string.Equals(GetNamespaceName(decl), ns, StringComparison.Ordinal))
				continue;
			return decl;
		}
		return null;
	}

	private static string GetNamespaceName(SyntaxNode node)
	{
		var parts = new List<string>();
		for (var current = node.Parent; current is not null; current = current.Parent)
		{
			if (current is BaseNamespaceDeclarationSyntax namespaceDecl)
				parts.Add(namespaceDecl.Name.ToString());
		}
		parts.Reverse();
		return string.Join(".", parts);
	}

	private static T AddPartialModifier<T>(T type) where T : TypeDeclarationSyntax
	{
		if (type.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
			return type;
		var modifiers = type.Modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword).WithTrailingTrivia(SyntaxFactory.Space));
		return (T)type.WithModifiers(modifiers);
	}

	private static TypeDeclarationSyntax RemoveXamlInterfaces(TypeDeclarationSyntax type)
	{
		if (type.BaseList is null)
			return type;
		var kept = type.BaseList.Types
			.Where(t => !IsXamlConnectorInterface(t.Type))
			.ToList();
		if (kept.Count == type.BaseList.Types.Count)
			return type;
		if (kept.Count == 0)
			return type.WithBaseList(null);
		return type.WithBaseList(type.BaseList.WithTypes(SyntaxFactory.SeparatedList(kept)));
	}

	private static bool IsXamlConnectorInterface(TypeSyntax type)
	{
		var name = type switch
		{
			QualifiedNameSyntax q => q.Right.Identifier.ValueText,
			AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
			IdentifierNameSyntax i => i.Identifier.ValueText,
			_ => type.ToString().Split('.').Last().Trim(),
		};
		return name is "IComponentConnector" or "IStyleConnector";
	}

	private static MemberDeclarationSyntax WrapInNamespaces(TypeDeclarationSyntax originalType, TypeDeclarationSyntax designerType)
	{
		var namespaces = new List<BaseNamespaceDeclarationSyntax>();
		for (var current = originalType.Parent; current is not null; current = current.Parent)
		{
			if (current is BaseNamespaceDeclarationSyntax ns)
				namespaces.Add(ns);
		}
		namespaces.Reverse();
		MemberDeclarationSyntax member = designerType;
		for (int i = namespaces.Count - 1; i >= 0; i--)
		{
			var ns = namespaces[i];
			if (ns is FileScopedNamespaceDeclarationSyntax fileScoped)
			{
				member = SyntaxFactory.NamespaceDeclaration(fileScoped.Name)
					.WithExterns(fileScoped.Externs)
					.WithUsings(fileScoped.Usings)
					.WithMembers(SyntaxFactory.SingletonList(member));
			}
			else
			{
				member = ns.WithMembers(SyntaxFactory.SingletonList(member));
			}
		}
		return member;
	}
}
