namespace DnSpy.Core;

/// <summary>Baseline-like analyzer node categories, including the tree-expansion nodes.</summary>
public enum AnalysisCategory
{
	Callers,
	Callees,
	FieldsAccessed,
	TypesReferenced,
	BaseType,
	Interfaces,
	DerivedTypes,
	Members,
	ReferencedBy,
	MethodUses,
	MethodUsedBy,
	VirtualMethodUsedBy,
	MethodOverrides,
	MethodOverriddenBy,
	InterfaceMethodImplementedBy,
	FieldReadBy,
	FieldAssignedBy,
	TypeUsedBy,
	TypeInstantiations,
	TypeExposedBy,
	TypeExtensionMethods,
	Subtypes,
	AttributeAppliedTo,
	PropertyAccessors,
	PropertyOverrides,
	PropertyOverriddenBy,
	InterfacePropertyImplementedBy,
	EventAccessors,
	EventFiredBy,
	EventOverrides,
	EventOverriddenBy,
	InterfaceEventImplementedBy,
	Other,
}

/// <summary>
/// One analyzer section with UI-facing metadata for tree-expansion/context menus. Each section maps
/// to one baseline Analyzer tree node (for example "Used By", "Overridden By", "Instantiated By").
/// </summary>
public sealed record AnalysisSection(
	AnalysisCategory Category,
	string Title,
	string KindLabel,
	string IconHint,
	bool CanAnalyzeFurther,
	IReadOnlyList<AnalysisItem> Items)
{
	public string GroupTitle => $"{Title} ({Items.Count})";
}

/// <summary>Full analyzer report including section/category metadata.</summary>
public sealed record AnalysisReport(
	string TargetTitle,
	string Summary,
	IReadOnlyList<AnalysisSection> Sections,
	TimeSpan Elapsed);

/// <summary>Presentation helpers so the UI can render analyzer items without editing Core models.</summary>
public static class AnalysisPresentation
{
	public static string GetIconHint(AnalysisCategory category) => category switch
	{
		AnalysisCategory.Callers or AnalysisCategory.MethodUsedBy or AnalysisCategory.MethodUses or
		AnalysisCategory.Callees or AnalysisCategory.VirtualMethodUsedBy or AnalysisCategory.MethodOverrides or
		AnalysisCategory.MethodOverriddenBy or AnalysisCategory.InterfaceMethodImplementedBy or
		AnalysisCategory.PropertyAccessors or AnalysisCategory.EventAccessors or AnalysisCategory.EventFiredBy or
		AnalysisCategory.PropertyOverrides or AnalysisCategory.PropertyOverriddenBy or
		AnalysisCategory.EventOverrides or AnalysisCategory.EventOverriddenBy or
		AnalysisCategory.InterfacePropertyImplementedBy or AnalysisCategory.InterfaceEventImplementedBy or
		AnalysisCategory.TypeInstantiations or AnalysisCategory.TypeExtensionMethods or
		AnalysisCategory.AttributeAppliedTo => "MethodPublic",
		AnalysisCategory.FieldReadBy or AnalysisCategory.FieldAssignedBy or AnalysisCategory.FieldsAccessed => "FieldPublic",
		AnalysisCategory.BaseType or AnalysisCategory.Interfaces or AnalysisCategory.DerivedTypes or
		AnalysisCategory.TypeUsedBy or AnalysisCategory.TypeExposedBy or AnalysisCategory.Subtypes or
		AnalysisCategory.TypesReferenced => "ClassPublic",
		AnalysisCategory.Members or AnalysisCategory.ReferencedBy => "Property",
		_ => "Reference",
	};

	public static string GetKindLabel(AnalysisCategory category) => category switch
	{
		AnalysisCategory.Callers or AnalysisCategory.MethodUsedBy or AnalysisCategory.Callees or
		AnalysisCategory.MethodUses => "method",
		AnalysisCategory.VirtualMethodUsedBy => "virtual caller",
		AnalysisCategory.MethodOverrides => "overridden method",
		AnalysisCategory.MethodOverriddenBy => "override",
		AnalysisCategory.InterfaceMethodImplementedBy => "implementation",
		AnalysisCategory.FieldReadBy => "reader",
		AnalysisCategory.FieldAssignedBy => "writer",
		AnalysisCategory.TypeUsedBy => "member",
		AnalysisCategory.TypeInstantiations => "instantiating method",
		AnalysisCategory.TypeExposedBy => "exposing member",
		AnalysisCategory.TypeExtensionMethods => "extension method",
		AnalysisCategory.Subtypes => "subtype",
		AnalysisCategory.AttributeAppliedTo => "attributed entity",
		AnalysisCategory.PropertyAccessors or AnalysisCategory.EventAccessors => "accessor",
		AnalysisCategory.EventFiredBy => "raising method",
		AnalysisCategory.PropertyOverrides or AnalysisCategory.PropertyOverriddenBy or
		AnalysisCategory.EventOverrides or AnalysisCategory.EventOverriddenBy => "property/event",
		AnalysisCategory.InterfacePropertyImplementedBy or AnalysisCategory.InterfaceEventImplementedBy => "implementation",
		_ => "item",
	};

	public static bool CanAnalyzeFurther(AnalysisItem item) => item.IsLocal && item.Token != 0;

	public static string GetItemIconHint(AnalysisItem item) => item.Kind switch
	{
		AnalysisItemKind.Caller or AnalysisItemKind.Callee or AnalysisItemKind.Accessor => "MethodPublic",
		AnalysisItemKind.FieldAccess => "FieldPublic",
		AnalysisItemKind.TypeReference or AnalysisItemKind.BaseType or AnalysisItemKind.Interface or
		AnalysisItemKind.DerivedType or AnalysisItemKind.InstantiatedType or AnalysisItemKind.Instantiation => "ClassPublic",
		AnalysisItemKind.Member => "Property",
		_ => "Reference",
	};

	public static string GetItemKindLabel(AnalysisItem item) => item.Kind switch
	{
		AnalysisItemKind.Caller => "caller",
		AnalysisItemKind.Callee => "callee",
		AnalysisItemKind.FieldAccess => "field",
		AnalysisItemKind.TypeReference => "type",
		AnalysisItemKind.BaseType => "base type",
		AnalysisItemKind.Interface => "interface",
		AnalysisItemKind.DerivedType => "derived type",
		AnalysisItemKind.Member => "member",
		AnalysisItemKind.InstantiatedType => "instantiated type",
		AnalysisItemKind.Instantiation => "instantiation",
		AnalysisItemKind.Accessor => "accessor",
		_ => "item",
	};
}
