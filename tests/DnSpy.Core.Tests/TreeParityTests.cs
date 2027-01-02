using dnlib.DotNet;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class TreeParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static void WithAssembly(Action<LoadedAssembly> test, Action<AssemblyTreeOptions>? configure = null)
	{
		var previous = AssemblyTreeSettings.Current;
		try
		{
			var options = new AssemblyTreeOptions();
			configure?.Invoke(options);
			AssemblyTreeSettings.Current = options;
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(SamplePath);
			test(assembly);
		}
		finally
		{
			AssemblyTreeSettings.Current = previous;
		}
	}

	private static AssemblyTreeNode ModuleNode(LoadedAssembly assembly) => assembly.Tree.GetChildren().Single();

	private static AssemblyTreeNode TypeNode(LoadedAssembly assembly, string fullName)
	{
		var node = assembly.FindTypeNode(fullName);
		Assert.NotNull(node);
		return node!;
	}

	private static string[] ChildKinds(AssemblyTreeNode node) =>
		node.GetChildren().Select(c => c.Kind.ToString()).ToArray();

	[Fact]
	public void Assembly_Module_ContainsPeTypeRefsReferencesAndNamespaces()
	{
		WithAssembly(assembly =>
		{
			var module = ModuleNode(assembly);
			Assert.Equal(AssemblyNodeKind.Folder, module.Kind);
			Assert.Equal(AssemblyNodeCategory.Module, module.Category);
			Assert.Equal(assembly.ModuleName, module.Name);

			var children = module.GetChildren();
			Assert.Equal(AssemblyNodeCategory.Pe, children[0].Category);
			Assert.Equal("PE", children[0].Name);
			var typeRefs = children.First(c => c.Category == AssemblyNodeCategory.TypeReferences);
			Assert.Equal("Type References", typeRefs.Name);
			Assert.Contains(children, c => c.Kind == AssemblyNodeKind.Folder && c.Name == "References");
			Assert.Contains(children, c => c.Kind == AssemblyNodeKind.Namespace && c.FullName == "" && c.DisplayName == "{ }");
			Assert.Contains(children, c => c.Kind == AssemblyNodeKind.Namespace && c.FullName == "DnSpy.SampleLibrary");
			Assert.DoesNotContain(children, c => c.Kind == AssemblyNodeKind.Folder && c.Name == "Resources");

			// Type References are grouped by scope and contain real TypeRef leaves.
			var runtimeScope = typeRefs.GetChildren().FirstOrDefault(s => s.Name == "System.Runtime");
			Assert.NotNull(runtimeScope);
			var runtimeTypes = runtimeScope!.GetChildren();
			Assert.NotEmpty(runtimeTypes);
			Assert.Contains(runtimeTypes, t => t.Kind == AssemblyNodeKind.Reference && t.DisplayName == "System.Object");
			Assert.All(runtimeTypes, t => Assert.Equal(AssemblyNodeCategory.TypeReference, t.Category));

			// References contain real assembly references with version formatted as baseline.
			var refs = children.First(c => c.Kind == AssemblyNodeKind.Folder && c.Name == "References");
			var refChildren = refs.GetChildren();
			Assert.Contains(refChildren, r => r.Kind == AssemblyNodeKind.Reference && r.Name == "System.Runtime" && r.DisplayName.StartsWith("System.Runtime (", StringComparison.Ordinal));

			// Namespace contains the actual types.
			var ns = children.First(c => c.Kind == AssemblyNodeKind.Namespace && c.FullName == "DnSpy.SampleLibrary");
			Assert.Contains(ns.GetChildren(), t => t.Kind == AssemblyNodeKind.Type && t.Name == "TaskBoard");
		});
	}

	[Fact]
	public void PeNode_ExpandsRealHeadersSectionsClrMetadataStreamsAndTables()
	{
		WithAssembly(assembly =>
		{
			var pe = ModuleNode(assembly).GetChildren().First(c => c.Category == AssemblyNodeCategory.Pe);
			var peChildren = pe.GetChildren();
			Assert.Contains(peChildren, c => c.DisplayName == "DOS Header");
			Assert.Contains(peChildren, c => c.DisplayName == "File Header");
			Assert.Contains(peChildren, c => c.DisplayName == "Optional Header");
			Assert.Contains(peChildren, c => c.DisplayName == "CLR Header");
			Assert.Contains(peChildren, c => c.DisplayName == "Metadata");

			var fileHeader = peChildren.First(c => c.DisplayName == "File Header");
			var machine = fileHeader.GetChildren().First(c => c.Name == "Machine");
			Assert.Contains("I386", machine.DisplayName);
			Assert.Equal(AssemblyNodeCategory.PeField, machine.Category);

			var clr = peChildren.First(c => c.DisplayName == "CLR Header");
			Assert.Contains(clr.GetChildren(), f => f.Name == "Header size (cb)" && f.DisplayName.Contains("72", StringComparison.Ordinal));
			Assert.Contains(clr.GetChildren(), f => f.Name == "Flags" && f.Category == AssemblyNodeCategory.PeField);

			var metadata = peChildren.First(c => c.DisplayName == "Metadata");
			var metadataChildren = metadata.GetChildren();
			Assert.Contains(metadataChildren, c => c.DisplayName == "Header");
			Assert.Contains(metadataChildren, c => c.DisplayName == "Streams (5)");
			Assert.Contains(metadataChildren, c => c.DisplayName == "Tables");
			var streams = metadataChildren.First(c => c.DisplayName.StartsWith("Streams", StringComparison.Ordinal));
			Assert.Contains(streams.GetChildren(), s => s.DisplayName == "#~");
			Assert.Contains(streams.GetChildren(), s => s.DisplayName == "#Strings");
			var tables = metadataChildren.First(c => c.DisplayName == "Tables");
			Assert.Contains(tables.GetChildren(), t => t.Name == "TypeDef rows");
			Assert.Contains(tables.GetChildren(), t => t.Name == "MethodDef rows");
		});
	}

	[Fact]
	public void TypeNode_HasBaseDerivedFolders_WithResolvedLinksAndNames()
	{
		WithAssembly(assembly =>
		{
			var repo = TypeNode(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository");
			var children = repo.GetChildren();
			Assert.Equal(AssemblyNodeCategory.BaseTypesFolder, children[0].Category);
			Assert.Equal("Base Type and Interfaces", children[0].DisplayName);
			Assert.Equal(AssemblyNodeCategory.DerivedTypesFolder, children[1].Category);
			Assert.Equal("Derived Types", children[1].DisplayName);

			var baseTypes = children[0].GetChildren();
			Assert.Contains(baseTypes, t => t.DisplayName == "System.Object" && t.Category == AssemblyNodeCategory.BaseType);
			Assert.Contains(baseTypes, t => t.DisplayName == "DnSpy.SampleLibrary.ITaskRepository" && t.Category == AssemblyNodeCategory.BaseType);
			Assert.Empty(children[1].GetChildren());

			var iface = TypeNode(assembly, "DnSpy.SampleLibrary.ITaskRepository");
			var derived = iface.GetChildren()[1];
			var derivedChildren = derived.GetChildren();
			Assert.Contains(derivedChildren, t => t.DisplayName == "DnSpy.SampleLibrary.InMemoryTaskRepository" && t.Category == AssemblyNodeCategory.DerivedType);
			Assert.Equal(AssemblyNodeCategory.DerivedType, derivedChildren[0].Category);
		});
	}

	[Fact]
	public void Members_UseDefaultOrder_ReturnTypeLabels_AndNestedAccessors()
	{
		WithAssembly(assembly =>
		{
			var repo = TypeNode(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository");
			var children = repo.GetChildren();
			// First two children are the folders, then Methods, Properties, Events, Fields.
			var kinds = children.Skip(2).Select(c => c.Kind).Distinct().ToList();
			Assert.Equal(new[]
			{
				AssemblyNodeKind.Method,
				AssemblyNodeKind.Property,
				AssemblyNodeKind.Event,
				AssemblyNodeKind.Field,
			}, kinds);

			var method = children.First(c => c.Kind == AssemblyNodeKind.Method && c.Name == "AddAsync");
			Assert.Equal("AddAsync(WorkItem, CancellationToken) : Task", method.DisplayName);
			var ctor = children.First(c => c.Kind == AssemblyNodeKind.Method && c.Name == ".ctor");
			Assert.Equal("InMemoryTaskRepository() : void", ctor.DisplayName);

			var count = children.First(c => c.Kind == AssemblyNodeKind.Property && c.Name == "Count");
			Assert.Equal("Count : int", count.DisplayName);
			var getter = Assert.Single(count.GetChildren());
			Assert.Equal(AssemblyNodeKind.Method, getter.Kind);
			Assert.Equal(AssemblyNodeCategory.Accessor, getter.Category);
			Assert.Equal("get_Count", getter.Name);
			Assert.Equal("get_Count() : int", getter.DisplayName);
			Assert.DoesNotContain(children, c => c.Kind == AssemblyNodeKind.Method && c.Name == "get_Count");

			var evt = children.First(c => c.Kind == AssemblyNodeKind.Event && c.Name == "ItemAdded");
			Assert.Equal("ItemAdded : EventHandler<WorkItem>", evt.DisplayName);
			var accessors = evt.GetChildren();
			Assert.Contains(accessors, a => a.Kind == AssemblyNodeKind.Method && a.Name == "add_ItemAdded" && a.Category == AssemblyNodeCategory.Accessor);
			Assert.Contains(accessors, a => a.Kind == AssemblyNodeKind.Method && a.Name == "remove_ItemAdded" && a.Category == AssemblyNodeCategory.Accessor);
			Assert.DoesNotContain(children, c => c.Kind == AssemblyNodeKind.Method && (c.Name == "add_ItemAdded" || c.Name == "remove_ItemAdded"));

			var field = children.First(c => c.Kind == AssemblyNodeKind.Field && c.Name == "_items");
			Assert.StartsWith("_items : ", field.DisplayName);
		});
	}

	[Fact]
	public void MemberOrder_Configuration_ReordersMemberGroups()
	{
		WithAssembly(assembly =>
		{
			var repo = TypeNode(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository");
			var kinds = repo.GetChildren().Skip(2).Select(c => c.Kind).Distinct().ToList();
			Assert.Equal(new[]
			{
				AssemblyNodeKind.Field,
				AssemblyNodeKind.Event,
				AssemblyNodeKind.Property,
				AssemblyNodeKind.Method,
			}, kinds);
		}, options =>
		{
			options.MemberOrder =
			[
				TreeMemberKind.NestedTypes,
				TreeMemberKind.Fields,
				TreeMemberKind.Events,
				TreeMemberKind.Properties,
				TreeMemberKind.Methods,
			];
		});
	}

	[Fact]
	public void CompilerGeneratedMembers_AreHiddenInCSharp_ShownInILOrWhenEnabled()
	{
		WithAssembly(assembly =>
		{
			var taskBoard = TypeNode(assembly, "DnSpy.SampleLibrary.TaskBoard");
			Assert.DoesNotContain(taskBoard.GetChildren(), c => c.Kind == AssemblyNodeKind.Type);
			var compileGeneratedNames = assembly.EnumerateAllNodes()
				.Where(n => (n.Kind == AssemblyNodeKind.Type || n.Kind == AssemblyNodeKind.Method) && (n.Name.StartsWith("<", StringComparison.Ordinal) || n.Name.Contains("<>", StringComparison.Ordinal)))
				.ToList();
			Assert.Empty(compileGeneratedNames);
		});

		WithAssembly(assembly =>
		{
			var taskBoard = TypeNode(assembly, "DnSpy.SampleLibrary.TaskBoard");
			var nested = taskBoard.GetChildren().Where(c => c.Kind == AssemblyNodeKind.Type).ToList();
			Assert.NotEmpty(nested);
			Assert.Contains(nested, c => c.Name == "<>c");
			Assert.Contains(nested, c => c.Name.Contains("BuildReportAsync", StringComparison.Ordinal));
			// Compiler-generated fields of nested state machines are visible in IL view too.
			var stateMachine = nested.First(c => c.Name.Contains("BuildReportAsync", StringComparison.Ordinal));
			Assert.Contains(stateMachine.GetChildren(), c => c.Kind == AssemblyNodeKind.Field && c.Name.Contains("<>t__builder", StringComparison.Ordinal));
		}, options => options.IsIL = true);

		WithAssembly(assembly =>
		{
			var taskBoard = TypeNode(assembly, "DnSpy.SampleLibrary.TaskBoard");
			Assert.Contains(taskBoard.GetChildren(), c => c.Kind == AssemblyNodeKind.Type && c.Name == "<>c");
		}, options => options.ShowCompilerGeneratedMembers = true);
	}

	[Fact]
	public void ResourcesFolder_AppearsWhenModuleHasResources()
	{
		WithAssembly(assembly =>
		{
			Assert.DoesNotContain(ModuleNode(assembly).GetChildren(), c => c.Kind == AssemblyNodeKind.Folder && c.Name == "Resources");
			assembly.Module.Resources.Add(new EmbeddedResource("test.resource", [1, 2, 3], ManifestResourceAttributes.Public));
			assembly.RefreshTree();
			var resources = ModuleNode(assembly).GetChildren().First(c => c.Kind == AssemblyNodeKind.Folder && c.Name == "Resources");
			var resource = Assert.Single(resources.GetChildren());
			Assert.Equal(AssemblyNodeKind.Resource, resource.Kind);
			Assert.Equal("test.resource", resource.Name);
			Assert.NotEqual(0, resource.Token);
		});
	}

	[Fact]
	public void AssemblyDisplayName_Settings_RefreshExistingTree()
	{
		WithAssembly(assembly =>
		{
			Assert.StartsWith($"{assembly.Name} (", assembly.Tree.DisplayName);
			Assert.Contains(assembly.Assembly!.Version.ToString(), assembly.Tree.DisplayName);

			var options = AssemblyTreeSettings.Current;
			options.ShowAssemblyVersion = false;
			assembly.RefreshTree();
			Assert.Equal(assembly.Name, assembly.Tree.DisplayName);
		});
	}

	[Fact]
	public void AssemblyTreeLookup_FindsCompilerGeneratedTokenHiddenInCSharpView()
	{
		WithAssembly(assembly =>
		{
			var hidden = assembly.Module.GetTypes()
				.First(t => t.Name?.String?.Contains("BuildReportAsync", StringComparison.Ordinal) == true);
			Assert.Null(assembly.FindNodeByToken((int)hidden.MDToken.Raw));
			var found = AssemblyTreeLookup.FindNodeByToken(assembly, (int)hidden.MDToken.Raw);
			Assert.NotNull(found);
			Assert.Equal(AssemblyNodeKind.Type, found!.Kind);
			Assert.Equal((int)hidden.MDToken.Raw, found.Token);
		});
	}

	[Fact]
	public void TreeNodes_IncludeMetadataTokens_ForTokenizedKinds()
	{
		WithAssembly(assembly =>
		{
			var taskBoard = TypeNode(assembly, "DnSpy.SampleLibrary.TaskBoard");
			Assert.NotEqual(0, taskBoard.Token);
			var method = taskBoard.GetChildren().First(c => c.Kind == AssemblyNodeKind.Method && c.Name == "Classify");
			Assert.NotEqual(0, method.Token);
			Assert.Contains($"0x{method.Token:X8}", method.Detail);
		});
	}
}
