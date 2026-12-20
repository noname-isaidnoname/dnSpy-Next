using dnlib.DotNet;
using DnSpy.Core;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Core.Tests;

public sealed class AnalyzerTests
{
	private static string SampleAssemblyPath => typeof(SampleTaskBoard).Assembly.Location;

	private static AssemblyWorkspace LoadSample(out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(SampleAssemblyPath);
		return workspace;
	}

	private static AssemblyTreeNode FindType(LoadedAssembly assembly, string fullName)
	{
		var node = assembly.FindTypeNode(fullName);
		Assert.NotNull(node);
		return node;
	}

	private static AssemblyTreeNode FindMethod(LoadedAssembly assembly, string typeFullName, string methodName)
	{
		var typeNode = FindType(assembly, typeFullName);
		var method = typeNode.DescendantsAndSelf().FirstOrDefault(n =>
			n.Kind == AssemblyNodeKind.Method &&
			n.Name == methodName &&
			ReferenceEquals(n.Parent?.MetadataObject, typeNode.MetadataObject));
		Assert.NotNull(method);
		return method;
	}

	private static AssemblyTreeNode FindMember(LoadedAssembly assembly, string typeFullName, AssemblyNodeKind kind, string name)
	{
		var typeNode = FindType(assembly, typeFullName);
		var member = typeNode.GetChildren().FirstOrDefault(n => n.Kind == kind && n.Name == name);
		Assert.NotNull(member);
		return member;
	}

	private static AnalysisGroup GetGroup(AnalysisResult result, string titlePrefix)
	{
		var group = result.Groups.FirstOrDefault(g => g.Title.StartsWith(titlePrefix, StringComparison.Ordinal));
		Assert.NotNull(group);
		return group;
	}

	[Fact]
	public void Analyze_Method_GetAllAsync_CallersIncludeBuildReportAsync()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMethod(assembly, "DnSpy.SampleLibrary.ITaskRepository", "GetAllAsync");
		var result = analyzer.Analyze(workspace, node);

		Assert.Contains("GetAllAsync", result.TargetTitle);
		var callers = GetGroup(result, "Callers");
		Assert.NotEmpty(callers.Items);
		Assert.Contains(callers.Items, i => i.Title.Contains("BuildReportAsync", StringComparison.Ordinal));
		Assert.Contains(callers.Items, i => i.Title.Contains("StreamAsync", StringComparison.Ordinal));
		Assert.All(callers.Items, i =>
		{
			Assert.Equal(AnalysisItemKind.Caller, i.Kind);
			Assert.True(i.IsLocal);
			Assert.NotEqual(0, i.Token);
			Assert.StartsWith("in ", i.Subtitle);
		});
		Assert.Contains("callers", result.Summary);
	}

	[Fact]
	public void Analyze_Method_Notify_CallersIncludeImportAsync()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMethod(assembly, "DnSpy.SampleLibrary.TaskBoard", "Notify");
		var result = analyzer.Analyze(workspace, node);

		var callers = GetGroup(result, "Callers").Items;
		Assert.Contains(callers, i => i.Title.Contains("ImportAsync", StringComparison.Ordinal));
	}

	[Fact]
	public void Analyze_Method_AddAsync_CallersIncludeImportAsync()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMethod(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository", "AddAsync");
		var result = analyzer.Analyze(workspace, node);

		var callers = GetGroup(result, "Callers").Items;
		Assert.Contains(callers, i => i.Title.Contains("ImportAsync", StringComparison.Ordinal));
	}

	[Fact]
	public void Analyze_Method_AddAsync_FindsCalleesFieldsAndTypes()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMethod(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository", "AddAsync");
		var result = analyzer.Analyze(workspace, node);

		var callees = GetGroup(result, "Callees").Items;
		Assert.NotEmpty(callees);
		Assert.Contains(callees, i => i.Title.Contains("ThrowIfNull", StringComparison.Ordinal));
		Assert.Contains(callees, i => i.Title.Contains("TryAdd", StringComparison.Ordinal));
		Assert.Contains(callees, i => i.Title.Contains("get_Id", StringComparison.Ordinal));
		Assert.Contains(callees, i => !i.IsLocal && i.Token == 0 && i.Subtitle == "external");
		Assert.All(callees, i => Assert.Equal(AnalysisItemKind.Callee, i.Kind));

		var fields = GetGroup(result, "Fields Accessed").Items;
		var itemsField = fields.FirstOrDefault(i => i.Title.Contains("_items", StringComparison.Ordinal));
		Assert.NotNull(itemsField);
		Assert.Equal(AnalysisItemKind.FieldAccess, itemsField.Kind);
		Assert.True(itemsField.IsLocal);
		Assert.NotEqual(0, itemsField.Token);
		Assert.Contains("InMemoryTaskRepository", itemsField.Title);
		Assert.Contains(fields, i => i.Title.Contains("_nextId", StringComparison.Ordinal));

		var types = GetGroup(result, "Types Referenced").Items;
		Assert.NotEmpty(types);
		Assert.Contains(types, i => i.Title.Contains("WorkItem", StringComparison.Ordinal));
		Assert.Contains(types, i => i.Title.Contains("ConcurrentDictionary", StringComparison.Ordinal));
		var workItemType = types.First(i => i.Title.EndsWith("WorkItem", StringComparison.Ordinal));
		Assert.True(workItemType.IsLocal);
		Assert.NotEqual(0, workItemType.Token);
		Assert.All(types, i => Assert.Equal(AnalysisItemKind.TypeReference, i.Kind));

		Assert.Contains("callees", result.Summary);
		Assert.Contains("fields", result.Summary);
		Assert.Contains("types", result.Summary);
		Assert.True(result.Elapsed >= TimeSpan.Zero);
	}

	[Fact]
	public void Analyze_Method_IsOverdue_TypesReferencedIncludePriority()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMethod(assembly, "DnSpy.SampleLibrary.WorkItem", "IsOverdue");
		var result = analyzer.Analyze(workspace, node);

		var types = GetGroup(result, "Types Referenced").Items;
		var priority = types.FirstOrDefault(i => i.Title == "DnSpy.SampleLibrary.Priority");
		Assert.NotNull(priority);
		Assert.True(priority.IsLocal);
		Assert.NotEqual(0, priority.Token);
		Assert.Contains(types, i => i.Title == "DnSpy.SampleLibrary.WorkItem");
		Assert.Contains(types, i => i.Subtitle == "external" && i.Token == 0);
	}

	[Fact]
	public void Analyze_Type_ITaskRepository_FindsDerivedTypesAndMembers()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindType(assembly, "DnSpy.SampleLibrary.ITaskRepository");
		var result = analyzer.Analyze(workspace, node);

		Assert.Contains("ITaskRepository", result.TargetTitle);
		Assert.DoesNotContain(result.Groups, g => g.Title == "Base Type");

		var derived = GetGroup(result, "Derived Types").Items;
		var implementation = derived.FirstOrDefault(i => i.Title.Contains("InMemoryTaskRepository", StringComparison.Ordinal));
		Assert.NotNull(implementation);
		Assert.Equal(AnalysisItemKind.DerivedType, implementation.Kind);
		Assert.True(implementation.IsLocal);
		Assert.NotEqual(0, implementation.Token);

		var members = GetGroup(result, "Members").Items;
		Assert.NotEmpty(members);
		Assert.Contains(members, i => i.Title.Contains("GetAllAsync", StringComparison.Ordinal));
		Assert.Contains(members, i => i.Title.Contains("AddAsync", StringComparison.Ordinal));
		Assert.All(members, i =>
		{
			Assert.Equal(AnalysisItemKind.Member, i.Kind);
			Assert.NotEqual(0, i.Token);
			Assert.True(i.IsLocal);
		});

		Assert.Contains("derived", result.Summary);
		Assert.Contains("members", result.Summary);
	}

	[Fact]
	public void Analyze_Type_WorkItem_OmitsObjectBaseAndFindsReferences()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindType(assembly, "DnSpy.SampleLibrary.WorkItem");
		var result = analyzer.Analyze(workspace, node);

		var baseGroup = result.Groups.FirstOrDefault(g => g.Title == "Base Type");
		Assert.True(baseGroup is null || baseGroup.Items.All(i => !i.Title.Contains("System.Object", StringComparison.Ordinal)));

		var members = GetGroup(result, "Members").Items;
		Assert.Contains(members, i => i.Title.Contains("IsOverdue", StringComparison.Ordinal));
		Assert.Contains(members, i => i.Title.Contains("Title", StringComparison.Ordinal));
		Assert.Contains(members, i => i.Subtitle == "property");
		Assert.Contains(members, i => i.Subtitle == "field");

		var referencedBy = GetGroup(result, "Referenced By").Items;
		Assert.Contains(referencedBy, i => i.Title.Contains("Classify", StringComparison.Ordinal));
		Assert.Contains(referencedBy, i => i.Title.Contains("ImportAsync", StringComparison.Ordinal));
		Assert.Contains(referencedBy, i => i.Title.Contains("BuildReportAsync", StringComparison.Ordinal));
		Assert.True(referencedBy.Count <= 300);
	}

	[Fact]
	public void Analyze_Type_Priority_FindsExternalBaseAndIsOverdueReference()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindType(assembly, "DnSpy.SampleLibrary.Priority");
		var result = analyzer.Analyze(workspace, node);

		var baseGroup = GetGroup(result, "Base Type").Items;
		var baseItem = Assert.Single(baseGroup);
		Assert.Equal(AnalysisItemKind.BaseType, baseItem.Kind);
		Assert.Contains("System.Enum", baseItem.Title);
		Assert.False(baseItem.IsLocal);
		Assert.Equal(0, baseItem.Token);
		Assert.Equal("external", baseItem.Subtitle);

		var referencedBy = GetGroup(result, "Referenced By").Items;
		Assert.Contains(referencedBy, i => i.Title.Contains("IsOverdue", StringComparison.Ordinal));
		Assert.All(referencedBy, i =>
		{
			Assert.Equal(AnalysisItemKind.TypeReference, i.Kind);
			Assert.True(i.IsLocal);
			Assert.NotEqual(0, i.Token);
		});
	}

	[Fact]
	public void Analyze_Field_Repository_CallersIncludeBuildReportAndStream()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMember(assembly, "DnSpy.SampleLibrary.TaskBoard", AssemblyNodeKind.Field, "_repository");
		var result = analyzer.Analyze(workspace, node);

		Assert.Contains("_repository", result.TargetTitle);
		var callers = GetGroup(result, "Callers").Items;
		Assert.Contains(callers, i => i.Title.Contains("BuildReportAsync", StringComparison.Ordinal));
		Assert.Contains(callers, i => i.Title.Contains("StreamAsync", StringComparison.Ordinal));
		Assert.All(callers, i =>
		{
			Assert.Equal(AnalysisItemKind.Caller, i.Kind);
			Assert.NotEqual(0, i.Token);
			Assert.True(i.IsLocal);
		});
		Assert.Contains("callers", result.Summary);
	}

	[Fact]
	public void Analyze_Property_Priority_CallersIncludeIsOverdueAndClassify()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMember(assembly, "DnSpy.SampleLibrary.WorkItem", AssemblyNodeKind.Property, "Priority");
		var result = analyzer.Analyze(workspace, node);

		Assert.Contains("Priority", result.TargetTitle);
		var callers = GetGroup(result, "Callers").Items;
		Assert.Contains(callers, i => i.Title.Contains("IsOverdue", StringComparison.Ordinal));
		Assert.Contains(callers, i => i.Title.Contains("Classify", StringComparison.Ordinal));
	}

	[Fact]
	public void Analyze_Event_ItemAdded_ReturnsCallersGroup()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var node = FindMember(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository", AssemblyNodeKind.Event, "ItemAdded");
		var result = analyzer.Analyze(workspace, node);

		Assert.Contains("ItemAdded", result.TargetTitle);
		var group = Assert.Single(result.Groups);
		Assert.StartsWith("Callers (", group.Title);
		Assert.All(group.Items, i => Assert.Equal(AnalysisItemKind.Caller, i.Kind));
		Assert.Contains("callers", result.Summary);
	}

	[Fact]
	public void Analyze_NonMemberNodes_ReturnGracefully()
	{
		using var workspace = LoadSample(out var assembly);
		var analyzer = new AssemblyAnalyzer();

		var rootResult = analyzer.Analyze(workspace, assembly.Tree);
		Assert.Equal(assembly.Tree.DisplayName, rootResult.TargetTitle);
		Assert.NotNull(rootResult.Groups);

		var moduleNode = assembly.Tree.GetChildren().First();
		var namespaceNode = moduleNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Namespace && n.Name == "DnSpy.SampleLibrary");
		var namespaceResult = analyzer.Analyze(workspace, namespaceNode);
		Assert.Equal(namespaceNode.DisplayName, namespaceResult.TargetTitle);
		Assert.NotNull(namespaceResult.Groups);

		var referencesNode = moduleNode.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Folder && n.Name == "References");
		if (referencesNode is not null)
		{
			var referencesResult = analyzer.Analyze(workspace, referencesNode);
			Assert.Equal(referencesNode.DisplayName, referencesResult.TargetTitle);
			Assert.NotNull(referencesResult.Groups);
		}
	}
}
