using System.Text;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.App.Services;

/// <summary>Hover tooltip information for a symbol resolved in a decompiled document.</summary>
public sealed record SymbolTooltipInfo(
	string Header,
	string Kind,
	string? FullName,
	string? ContainingType,
	int Token,
	string? DeclarationText,
	int DeclarationLine,
	string Hint,
	string? Documentation = null)
{
	public string Text
	{
		get
		{
			var sb = new StringBuilder();
			sb.Append(Header);
			sb.Append('\n');
			sb.Append(Kind);
			if (!string.IsNullOrEmpty(ContainingType)) {
				sb.Append(Localization.T(" in "));
				sb.Append(ContainingType);
			}
			if (!string.IsNullOrEmpty(FullName) && !string.Equals(FullName, Header, StringComparison.Ordinal)) {
				sb.Append('\n');
				sb.Append(FullName);
			}
			if (Token != 0) {
				sb.Append('\n');
				sb.Append(string.Format(Localization.T("Token: 0x{0}"), Token.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
			}
			if (DeclarationLine > 0) {
				sb.Append('\n');
				sb.Append(string.Format(Localization.T("Line {0}"), DeclarationLine));
				if (!string.IsNullOrEmpty(DeclarationText)) {
					sb.Append(Localization.T(": "));
					sb.Append(DeclarationText);
				}
			}
			if (!string.IsNullOrWhiteSpace(Documentation)) {
				sb.Append('\n');
				sb.Append(Documentation);
			}
			if (!string.IsNullOrEmpty(Hint)) {
				sb.Append('\n');
				sb.Append(Hint);
			}
			return sb.ToString();
		}
	}
}

/// <summary>Builds baseline-style hover tooltip data from <see cref="CodeSymbolNavigator"/> results.</summary>
public static class SymbolTooltipBuilder
{
	public const string GoToDefinitionHint = "Ctrl+Click to go to definition";
	public const string GoToDeclarationHint = "Ctrl+Click to go to declaration";

	public static SymbolTooltipInfo? Build(
		CodeSymbolNavigator navigator,
		LoadedAssembly assembly,
		AssemblyTreeNode? contextNode,
		string documentText,
		int lineIndex,
		int columnIndex,
		IEnumerable<LoadedAssembly>? otherLoadedAssemblies = null,
		bool includeDocumentation = true)
	{
		if (navigator is null || assembly is null)
			return null;
		var target = navigator.Resolve(assembly, contextNode, documentText, lineIndex, columnIndex, otherLoadedAssemblies);
		if (target is null)
			return null;
		return FromTarget(target, documentText, includeDocumentation);
	}

	public static SymbolTooltipInfo FromTarget(SymbolNavigationTarget target, string documentText, bool includeDocumentation = true)
	{
		if (target.SameDocument) {
			string name = target.DisplayName ?? Localization.T("local");
			string? declaration = null;
			string kind = Localization.T("local variable");
			int declarationLine = target.CaretLine;
			if (declarationLine > 0 && !string.IsNullOrEmpty(documentText)) {
				var lines = documentText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
				if (declarationLine <= lines.Length) {
					declaration = lines[declarationLine - 1].Trim();
					if (LooksLikeParameter(declaration, name))
						kind = Localization.T("parameter");
				}
			}
			string? documentation = includeDocumentation
				? GetPrecedingXmlDocumentation(documentText, declarationLine)
				: null;
			return new SymbolTooltipInfo(
				name,
				kind,
				null,
				null,
				0,
				string.IsNullOrEmpty(declaration) ? null : declaration,
				declarationLine,
				Localization.T(GoToDeclarationHint),
				documentation);
		}

		var node = target.Node;
		if (node is null && target.TargetToken != 0 && target.Assembly is { } tokenAssembly) {
			try {
				node = tokenAssembly.FindNodeByTokenIncludingHidden(target.TargetToken);
			}
			catch {
				node = null;
			}
		}
		if (node is null) {
			return new SymbolTooltipInfo(
				target.DisplayName ?? Localization.T("symbol"),
				Localization.T("symbol"),
				null,
				null,
				target.TargetToken,
				null,
				0,
				Localization.T(GoToDefinitionHint));
		}

		string header = GetHeader(node);
		string kindName = GetKindName(node);
		string? containingType = GetContainingType(node);
		string? fullName = node.FullName;
		if (string.IsNullOrEmpty(fullName))
			fullName = node.Detail;
		string? metadataDocumentation = includeDocumentation
			? XmlDocCommentReader.TryGetDocumentation(target.Assembly?.Path, node.MetadataObject)
			: null;
		return new SymbolTooltipInfo(
			header,
			kindName,
			fullName,
			containingType,
			node.Token,
			null,
			0,
			Localization.T(GoToDefinitionHint),
			metadataDocumentation);
	}

	private static string? GetPrecedingXmlDocumentation(string documentText, int declarationLine)
	{
		if (declarationLine <= 1 || string.IsNullOrEmpty(documentText))
			return null;
		var lines = documentText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		int index = Math.Min(lines.Length - 1, declarationLine - 2);
		var collected = new List<string>();
		while (index >= 0) {
			string trimmed = lines[index].TrimStart();
			if (!trimmed.StartsWith("///", StringComparison.Ordinal))
				break;
			string content = trimmed.Substring(3).Trim();
			if (content.StartsWith('<') && content.EndsWith("/>", StringComparison.Ordinal))
				content = string.Empty;
			else
				content = content.Replace("<summary>", "", StringComparison.Ordinal)
					.Replace("</summary>", "", StringComparison.Ordinal)
					.Replace("<remarks>", "", StringComparison.Ordinal)
					.Replace("</remarks>", "", StringComparison.Ordinal)
					.Replace("<returns>", "", StringComparison.Ordinal)
					.Replace("</returns>", "", StringComparison.Ordinal)
					.Trim();
			if (content.Length > 0)
				collected.Add(content);
			index--;
		}
		if (collected.Count == 0)
			return null;
		collected.Reverse();
		return string.Join(" ", collected).Trim();
	}

	private static string GetHeader(AssemblyTreeNode node)
	{
		if (node.MetadataObject is MethodDef method) {
			string signature = DisplayFormatter.FormatMethodSignature(method);
			string returnType = DisplayFormatter.FormatType(method.ReturnType);
			if (!string.IsNullOrEmpty(returnType))
				return $"{returnType} {signature}";
			return signature;
		}
		if (!string.IsNullOrWhiteSpace(node.DisplayName))
			return node.DisplayName;
		return node.Name;
	}

	private static string GetKindName(AssemblyTreeNode node)
	{
		if (node.MetadataObject is TypeDef type) {
			if (type.IsInterface)
				return Localization.T("interface");
			if (type.IsEnum)
				return Localization.T("enum");
			if (type.IsValueType)
				return Localization.T("struct");
			if (type.IsDelegate)
				return Localization.T("delegate");
			return Localization.T("class");
		}
		return node.Kind switch
		{
			AssemblyNodeKind.Method => Localization.T("method"),
			AssemblyNodeKind.Field => Localization.T("field"),
			AssemblyNodeKind.Property => Localization.T("property"),
			AssemblyNodeKind.Event => Localization.T("event"),
			AssemblyNodeKind.Type => Localization.T("type"),
			AssemblyNodeKind.Namespace => Localization.T("namespace"),
			AssemblyNodeKind.Assembly => Localization.T("assembly"),
			AssemblyNodeKind.Resource => Localization.T("resource"),
			AssemblyNodeKind.Reference => Localization.T("assembly reference"),
			_ => node.Kind.ToString().ToLowerInvariant(),
		};
	}

	private static string? GetContainingType(AssemblyTreeNode node)
	{
		if (node.Kind == AssemblyNodeKind.Type)
			return null;
		for (var parent = node.Parent; parent is not null; parent = parent.Parent) {
			if (parent.Kind == AssemblyNodeKind.Type)
				return parent.FullName ?? parent.DisplayName;
		}
		return null;
	}

	private static bool LooksLikeParameter(string? declaration, string name)
	{
		if (string.IsNullOrEmpty(declaration))
			return false;
		int openParen = declaration.IndexOf('(');
		if (openParen < 0)
			return false;
		int nameIndex = declaration.IndexOf(name, StringComparison.Ordinal);
		if (nameIndex <= openParen)
			return false;
		int closeParen = declaration.LastIndexOf(')');
		if (closeParen > nameIndex)
			return true;
		// Multi-line signatures end with ',' or an opening brace on the declaration line.
		string tail = declaration[nameIndex..];
		if (tail.Contains('=') && declaration.EndsWith(';'))
			return false;
		return !declaration.EndsWith(';');
	}
}
