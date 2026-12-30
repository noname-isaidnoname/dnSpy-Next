using DnSpy.App.Services;
using DnSpy.Extensions;

namespace DnSpy.App.Controls;

/// <summary>One Completion list category filter (ported from dnSpy's RoslynIntellisenseFilters).</summary>
public sealed class CompletionFilterItem
{
	public required string ToolTip { get; init; }
	public required string AccessKey { get; init; }
	public required string IconHint { get; init; }
	public required string[] Tags { get; init; }
	public bool IsChecked { get; set; }
}

/// <summary>The 16 C# IntelliSense category filters in baseline order.</summary>
public static class CSharpCompletionFilterCatalog
{
	public static IReadOnlyList<CompletionFilterItem> Create() =>
	[
		new() { ToolTip = Localization.T("Locals & Parameters"), AccessKey = "L", IconHint = "LocalVariable", Tags = ["Local", "Parameter"] },
		new() { ToolTip = Localization.T("Constants"), AccessKey = "O", IconHint = "ConstantPublic", Tags = ["Constant"] },
		new() { ToolTip = Localization.T("Properties"), AccessKey = "P", IconHint = "Property", Tags = ["Property"] },
		new() { ToolTip = Localization.T("Events"), AccessKey = "V", IconHint = "EventPublic", Tags = ["Event"] },
		new() { ToolTip = Localization.T("Fields"), AccessKey = "F", IconHint = "FieldPublic", Tags = ["Field"] },
		new() { ToolTip = Localization.T("Methods"), AccessKey = "M", IconHint = "MethodPublic", Tags = ["Method"] },
		new() { ToolTip = Localization.T("Extension Methods"), AccessKey = "X", IconHint = "ExtensionMethod", Tags = ["ExtensionMethod"] },
		new() { ToolTip = Localization.T("Interfaces"), AccessKey = "I", IconHint = "InterfacePublic", Tags = ["Interface"] },
		new() { ToolTip = Localization.T("Classes"), AccessKey = "C", IconHint = "ClassPublic", Tags = ["Class"] },
		new() { ToolTip = Localization.T("Modules"), AccessKey = "U", IconHint = "ModulePublic", Tags = ["Module"] },
		new() { ToolTip = Localization.T("Structures"), AccessKey = "S", IconHint = "StructurePublic", Tags = ["Structure", "Struct"] },
		new() { ToolTip = Localization.T("Enums"), AccessKey = "E", IconHint = "EnumerationPublic", Tags = ["Enum"] },
		new() { ToolTip = Localization.T("Delegates"), AccessKey = "D", IconHint = "DelegatePublic", Tags = ["Delegate"] },
		new() { ToolTip = Localization.T("Namespaces"), AccessKey = "N", IconHint = "Namespace", Tags = ["Namespace"] },
		new() { ToolTip = Localization.T("Keywords"), AccessKey = "K", IconHint = "IntellisenseKeyword", Tags = ["Keyword"] },
		new() { ToolTip = Localization.T("Snippets"), AccessKey = "T", IconHint = "Snippet", Tags = ["Snippet"] },
	];

	public static string IconHintForKind(string? kind) => kind switch
	{
		"Method" => "MethodPublic",
		"ExtensionMethod" => "ExtensionMethod",
		"Property" => "Property",
		"Event" => "EventPublic",
		"Field" => "FieldPublic",
		"Constant" => "ConstantPublic",
		"Local" => "LocalVariable",
		"Parameter" => "LocalVariable",
		"TypeParameter" => "StructurePublic",
		"Class" or "Alias" => "ClassPublic",
		"Struct" or "Structure" => "StructurePublic",
		"Interface" => "InterfacePublic",
		"Enum" => "EnumerationPublic",
		"Delegate" => "DelegatePublic",
		"Module" => "ModulePublic",
		"Namespace" => "Namespace",
		"Keyword" => "IntellisenseKeyword",
		"Snippet" => "Snippet",
		_ => "ClassPublic",
	};

	public static string[] ResolveTags(CSharpCompletionItem item)
	{
		if (item.Tags is { Count: > 0 })
			return item.Tags.ToArray();
		if (string.IsNullOrWhiteSpace(item.Kind))
			return [];
		return [NormalizeKindTag(item.Kind)];
	}

	private static string NormalizeKindTag(string kind) => kind.Trim() switch
	{
		"Struct" => "Structure",
		"Local" or "Parameter" => kind.Trim(),
		_ => kind.Trim(),
	};
}
