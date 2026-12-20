using dnlib.DotNet;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class AssemblyEditorTests
{
	private static string CreateTempDir()
	{
		return Path.Combine(Path.GetTempPath(), "dnspy-editor-tests", Guid.NewGuid().ToString("N"));
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, recursive: true);
		}
		catch
		{
			// best-effort cleanup of temp output
		}
	}

	private static AssemblyWorkspace CreateWorkspace(out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
		return workspace;
	}

	private static AssemblyTreeNode FindChild(LoadedAssembly assembly, string typeFullName, AssemblyNodeKind kind, string name)
	{
		var typeNode = assembly.FindTypeNode(typeFullName);
		Assert.NotNull(typeNode);
		var node = typeNode!.GetChildren().FirstOrDefault(c => c.Kind == kind && c.Name == name);
		Assert.NotNull(node);
		return node!;
	}

	private static AssemblyTreeNode FindNamespace(LoadedAssembly assembly, string ns)
	{
		var node = assembly.EnumerateAllNodes().FirstOrDefault(c =>
			c.Kind == AssemblyNodeKind.Namespace && string.Equals(c.FullName ?? c.Name, ns, StringComparison.Ordinal));
		Assert.NotNull(node);
		return node!;
	}

	private static TypeDef? FindType(ModuleDef module, string ns, string name)
	{
		return module.Types.FirstOrDefault(t =>
			string.Equals(t.Namespace?.String, ns, StringComparison.Ordinal) &&
			string.Equals(t.Name?.String, name, StringComparison.Ordinal));
	}

	[Fact]
	public void Rename_Method_Classify_To_Categorize_Persists()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var node = FindChild(assembly, "DnSpy.SampleLibrary.TaskBoard", AssemblyNodeKind.Method, "Classify");
			var method = Assert.IsAssignableFrom<MethodDef>(node.MetadataObject);
			Assert.True(editor.CanRename(node));

			var result = editor.Rename(node, "  Categorize  ");

			Assert.True(result.Success, result.Error);
			Assert.Equal("Classify", result.OldName);
			Assert.Equal("Categorize", result.NewName);
			Assert.Equal("Categorize", method.Name.String);
			Assert.True(assembly.IsDirty);

			var refreshedMethod = assembly.EnumerateAllNodes()
				.FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.MetadataObject is MethodDef m && m.DeclaringType?.Name == "TaskBoard" && m.Name == "Categorize");
			Assert.NotNull(refreshedMethod);
			Assert.Contains("Categorize", refreshedMethod!.DisplayName);
			Assert.DoesNotContain(assembly.EnumerateAllNodes(), n =>
				n.Kind == AssemblyNodeKind.Method && n.MetadataObject is MethodDef m && m.DeclaringType?.Name == "TaskBoard" && m.Name == "Classify");

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);
			Assert.False(assembly.IsDirty);
			Assert.True(File.Exists(savedPath));
			Assert.Equal(Path.GetFullPath(typeof(dnSpySample.TaskBoard).Assembly.Location), assembly.Path);

			using var saved = ModuleDefMD.Load(savedPath);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard");
			Assert.NotNull(savedType);
			Assert.Contains(savedType!.Methods, m => m.Name == "Categorize");
			Assert.DoesNotContain(savedType.Methods, m => m.Name == "Classify");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_Type_WorkItem_To_TaskItem_Persists()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(node);
			Assert.True(editor.CanRename(node!));

			var result = editor.Rename(node!, "TaskItem");

			Assert.True(result.Success, result.Error);
			Assert.Equal("WorkItem", result.OldName);
			Assert.Equal("TaskItem", result.NewName);
			Assert.True(assembly.IsDirty);

			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.TaskItem"));
			Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));
			Assert.DoesNotContain(assembly.EnumerateAllNodes(), n =>
				n.Kind == AssemblyNodeKind.Type && n.MetadataObject is TypeDef t && t.Name == "WorkItem");
			var refreshed = assembly.EnumerateAllNodes().FirstOrDefault(n =>
				n.Kind == AssemblyNodeKind.Type && n.MetadataObject is TypeDef t && t.Name == "TaskItem");
			Assert.NotNull(refreshed);
			Assert.Equal("TaskItem", refreshed!.DisplayName);

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);

			using var saved = ModuleDefMD.Load(savedPath);
			Assert.NotNull(FindType(saved, "DnSpy.SampleLibrary", "TaskItem"));
			Assert.Null(FindType(saved, "DnSpy.SampleLibrary", "WorkItem"));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_Property_Title_To_Subject_RenamesAccessors()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(typeNode);
			var propertyNode = typeNode!.GetChildren().FirstOrDefault(c => c.Kind == AssemblyNodeKind.Property && c.Name == "Title");
			Assert.NotNull(propertyNode);
			Assert.True(editor.CanRename(propertyNode!));

			var result = editor.Rename(propertyNode!, "Subject");

			Assert.True(result.Success, result.Error);
			Assert.Equal("Title", result.OldName);
			Assert.Equal("Subject", result.NewName);
			Assert.True(assembly.IsDirty);

			var refreshedType = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(refreshedType);
			var children = refreshedType!.GetChildren();
			var subject = children.FirstOrDefault(c => c.Kind == AssemblyNodeKind.Property && c.Name == "Subject");
			Assert.NotNull(subject);
			var accessors = subject!.GetChildren();
			Assert.Contains(accessors, c => c.Kind == AssemblyNodeKind.Method && c.Name == "get_Subject");
			Assert.Contains(accessors, c => c.Kind == AssemblyNodeKind.Method && c.Name == "set_Subject");
			Assert.DoesNotContain(children, c => c.Kind == AssemblyNodeKind.Property && c.Name == "Title");
			Assert.DoesNotContain(assembly.EnumerateAllNodes(), c => c.Token != 0 && c.Kind == AssemblyNodeKind.Method && (c.Name == "get_Title" || c.Name == "set_Title"));

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);

			using var saved = ModuleDefMD.Load(savedPath);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "WorkItem");
			Assert.NotNull(savedType);
			var savedProp = savedType!.Properties.FirstOrDefault(p => p.Name == "Subject");
			Assert.NotNull(savedProp);
			Assert.Equal("get_Subject", savedProp!.GetMethod?.Name?.String);
			Assert.Equal("set_Subject", savedProp.SetMethod?.Name?.String);
			Assert.DoesNotContain(savedType.Properties, p => p.Name == "Title");
			Assert.Contains(savedType.Methods, m => m.Name == "get_Subject");
			Assert.Contains(savedType.Methods, m => m.Name == "set_Subject");
			Assert.DoesNotContain(savedType.Methods, m => m.Name == "get_Title" || m.Name == "set_Title");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_Field_Repository_Persists()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var node = FindChild(assembly, "DnSpy.SampleLibrary.TaskBoard", AssemblyNodeKind.Field, "_repository");
			var field = Assert.IsAssignableFrom<FieldDef>(node.MetadataObject);
			var token = node.Token;
			Assert.True(editor.CanRename(node));

			var result = editor.Rename(node, "_repo");

			Assert.True(result.Success, result.Error);
			Assert.Equal("_repository", result.OldName);
			Assert.Equal("_repo", result.NewName);
			Assert.Equal("_repo", field.Name.String);
			Assert.True(assembly.IsDirty);

			var refreshedType = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
			Assert.NotNull(refreshedType);
			Assert.Contains(refreshedType!.GetChildren(), c => c.Kind == AssemblyNodeKind.Field && c.Name == "_repo");
			Assert.DoesNotContain(refreshedType.GetChildren(), c => c.Kind == AssemblyNodeKind.Field && c.Name == "_repository");

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);

			using var saved = ModuleDefMD.Load(savedPath);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard");
			Assert.NotNull(savedType);
			var savedField = savedType!.Fields.FirstOrDefault(f => f.MDToken.Raw == (uint)token);
			Assert.NotNull(savedField);
			Assert.Equal("_repo", savedField!.Name?.String);
			Assert.DoesNotContain(savedType.Fields, f => f.Name == "_repository");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_Event_ItemAdded_To_TaskAdded_RenamesAccessors()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var node = FindChild(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository", AssemblyNodeKind.Event, "ItemAdded");
			Assert.True(editor.CanRename(node));

			var result = editor.Rename(node, "TaskAdded");

			Assert.True(result.Success, result.Error);
			Assert.Equal("ItemAdded", result.OldName);
			Assert.Equal("TaskAdded", result.NewName);
			Assert.True(assembly.IsDirty);

			var refreshedType = assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository");
			Assert.NotNull(refreshedType);
			var children = refreshedType!.GetChildren();
			var taskAdded = children.FirstOrDefault(c => c.Kind == AssemblyNodeKind.Event && c.Name == "TaskAdded");
			Assert.NotNull(taskAdded);
			var accessors = taskAdded!.GetChildren();
			Assert.Contains(accessors, c => c.Kind == AssemblyNodeKind.Method && c.Name == "add_TaskAdded");
			Assert.Contains(accessors, c => c.Kind == AssemblyNodeKind.Method && c.Name == "remove_TaskAdded");
			Assert.DoesNotContain(children, c => c.Kind == AssemblyNodeKind.Event && c.Name == "ItemAdded");
			Assert.DoesNotContain(assembly.EnumerateAllNodes(), c => c.Token != 0 && c.Kind == AssemblyNodeKind.Method && (c.Name == "add_ItemAdded" || c.Name == "remove_ItemAdded"));

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);

			using var saved = ModuleDefMD.Load(savedPath);
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "InMemoryTaskRepository");
			Assert.NotNull(savedType);
			var savedEvent = savedType!.Events.FirstOrDefault(e => e.Name == "TaskAdded");
			Assert.NotNull(savedEvent);
			Assert.Equal("add_TaskAdded", savedEvent!.AddMethod?.Name?.String);
			Assert.Equal("remove_TaskAdded", savedEvent.RemoveMethod?.Name?.String);
			Assert.DoesNotContain(savedType.Events, e => e.Name == "ItemAdded");
			Assert.Contains(savedType.Methods, m => m.Name == "add_TaskAdded");
			Assert.Contains(savedType.Methods, m => m.Name == "remove_TaskAdded");
			Assert.DoesNotContain(savedType.Methods, m => m.Name == "add_ItemAdded" || m.Name == "remove_ItemAdded");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_Namespace_DnSpySampleLibrary_To_AcmeTaskBoard_MovesTopLevelTypes()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var nsNode = FindNamespace(assembly, "DnSpy.SampleLibrary");
			Assert.True(editor.CanRename(nsNode));

			var result = editor.Rename(nsNode, "Acme.TaskBoard");

			Assert.True(result.Success, result.Error);
			Assert.Equal("DnSpy.SampleLibrary", result.OldName);
			Assert.Equal("Acme.TaskBoard", result.NewName);
			Assert.True(assembly.IsDirty);

			var topLevelTypes = assembly.Module.Types.Where(t => !t.IsGlobalModuleType).ToList();
			Assert.NotEmpty(topLevelTypes);
			Assert.All(topLevelTypes, t => Assert.Equal("Acme.TaskBoard", t.Namespace?.String));

			Assert.Contains(assembly.EnumerateAllNodes(), c =>
				c.Kind == AssemblyNodeKind.Namespace && (c.FullName ?? c.Name) == "Acme.TaskBoard");
			Assert.DoesNotContain(assembly.EnumerateAllNodes(), c =>
				c.Kind == AssemblyNodeKind.Namespace && (c.FullName ?? c.Name) == "DnSpy.SampleLibrary");
			Assert.NotNull(assembly.FindTypeNode("Acme.TaskBoard.TaskBoard"));

			var savedPath = Path.Combine(dir, "saved.dll");
			editor.SaveAs(assembly, savedPath);

			using var saved = ModuleDefMD.Load(savedPath);
			Assert.NotNull(FindType(saved, "Acme.TaskBoard", "TaskBoard"));
			Assert.NotNull(FindType(saved, "Acme.TaskBoard", "WorkItem"));
			Assert.Null(FindType(saved, "DnSpy.SampleLibrary", "TaskBoard"));
			Assert.All(saved.Types.Where(t => !t.IsGlobalModuleType), t => Assert.Equal("Acme.TaskBoard", t.Namespace?.String));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Rename_InvalidInputs_FailWithoutMutation()
	{
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(typeNode);
			var titleNode = typeNode!.GetChildren().First(c => c.Kind == AssemblyNodeKind.Property && c.Name == "Title");
			var getTitleNode = assembly.EnumerateAllNodes().First(c => c.Kind == AssemblyNodeKind.Method && c.Name == "get_Title");
			var boardNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
			Assert.NotNull(boardNode);
			var classifyNode = boardNode!.GetChildren().First(c => c.Kind == AssemblyNodeKind.Method && c.Name == "Classify");
			var ctorNode = boardNode.GetChildren().First(c => c.Kind == AssemblyNodeKind.Method && c.MetadataObject is MethodDef m && m.IsConstructor);
			var nsNode = FindNamespace(assembly, "DnSpy.SampleLibrary");

			Assert.False(editor.Rename(typeNode, "").Success);
			Assert.False(editor.Rename(typeNode, "   ").Success);
			Assert.False(editor.Rename(typeNode, "Bad.Name").Success);
			Assert.False(editor.Rename(typeNode, "Bad/Name").Success);
			Assert.False(editor.Rename(typeNode, "Bad+Name").Success);
			Assert.False(editor.Rename(typeNode, "Bad::Name").Success);
			Assert.False(editor.Rename(typeNode, "Bad Name").Success);
			Assert.False(editor.Rename(typeNode, "Bad<Name>").Success);
			Assert.False(editor.Rename(typeNode, "Bad(Name)").Success);
			Assert.False(editor.Rename(classifyNode, ".ctor").Success);
			Assert.False(editor.Rename(ctorNode, "Ctor").Success);
			Assert.False(editor.Rename(getTitleNode, "get_Other").Success);
			Assert.False(editor.Rename(titleNode, "Bad.Name").Success);
			Assert.False(editor.Rename(nsNode, "").Success);
			Assert.False(editor.Rename(nsNode, ".Bad").Success);
			Assert.False(editor.Rename(nsNode, "Bad.").Success);
			Assert.False(editor.Rename(nsNode, "Bad..Name").Success);
			Assert.False(editor.Rename(nsNode, "Bad Name").Success);
			Assert.False(editor.RenameNamespace(nsNode, "1Bad").Success);

			Assert.False(editor.CanRename(assembly.Tree));
			var assemblyRename = editor.Rename(assembly.Tree, "OtherAssembly");
			Assert.False(assemblyRename.Success);
			Assert.NotNull(assemblyRename.Error);

			// Add a synthetic resource to exercise the Resource node rule too.
			assembly.Module.Resources.Add(new EmbeddedResource("test.resource", [1, 2, 3], ManifestResourceAttributes.Public));
			assembly.RefreshTree();
			var resourceNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource);
			Assert.NotNull(resourceNode);
			Assert.False(editor.CanRename(resourceNode!));
			var resourceRename = editor.Rename(resourceNode!, "renamed.resource");
			Assert.False(resourceRename.Success);
			Assert.NotNull(resourceRename.Error);

			// Nothing was mutated by the failed attempts.
			Assert.False(assembly.IsDirty);
			Assert.Equal("WorkItem", typeNode.MetadataObject is TypeDef t ? t.Name.String : null);
			Assert.Equal("Title", titleNode.MetadataObject is PropertyDef p ? p.Name.String : null);
			Assert.Equal("get_Title", getTitleNode.MetadataObject is MethodDef gm ? gm.Name.String : null);
			Assert.Equal("Classify", classifyNode.MetadataObject is MethodDef cm ? cm.Name.String : null);
			Assert.Equal("DnSpy.SampleLibrary", nsNode.MetadataObject is null && nsNode.Kind == AssemblyNodeKind.Namespace ? nsNode.FullName : null);
			Assert.All(assembly.Module.Types.Where(t => !t.IsGlobalModuleType), t => Assert.Equal("DnSpy.SampleLibrary", t.Namespace?.String));
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void Rename_GenericType_PreservesAritySuffix()
	{
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var module = assembly.Module;
			var genericType = new TypeDefUser("DnSpy.SampleLibrary", "Box`1");
			genericType.GenericParameters.Add(new GenericParamUser(0, (GenericParamAttributes)0, "T"));
			module.Types.Add(genericType);
			assembly.RefreshTree();

			var editor = new AssemblyEditor();
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.Box`1");
			Assert.NotNull(node);
			var result = editor.Rename(node!, "Container");
			Assert.True(result.Success, result.Error);
			Assert.Equal("Box`1", result.OldName);
			Assert.Equal("Container`1", result.NewName);
			Assert.Equal("Container`1", genericType.Name.String);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public void SaveAs_CreatesNestedDirectory_AndRejectsExistingDirectory()
	{
		var dir = CreateTempDir();
		var workspace = CreateWorkspace(out var assembly);
		try
		{
			var editor = new AssemblyEditor();
			var nested = Path.Combine(dir, "a", "b", "c", "output.dll");
			editor.SaveAs(assembly, nested);
			Assert.True(File.Exists(nested));
			Assert.True(new FileInfo(nested).Length > 1000);
			Assert.Equal(Path.GetFullPath(typeof(dnSpySample.TaskBoard).Assembly.Location), assembly.Path);

			Assert.Throws<IOException>(() => editor.SaveAs(assembly, dir));
			Assert.Throws<InvalidOperationException>(() => editor.SaveAs(assembly, ""));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void SaveAs_OverwriteSamePath_WritesRenamedModule()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			Directory.CreateDirectory(dir);
			var copyPath = Path.Combine(dir, "copy.dll");
			File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, copyPath);
			var assembly = workspace.LoadAssembly(copyPath);
			var editor = new AssemblyEditor();
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(node);
			Assert.True(editor.Rename(node!, "TaskItem").Success);

			editor.SaveAs(assembly, copyPath);

			Assert.False(assembly.IsDirty);
			Assert.Equal(copyPath, assembly.Path);
			using var saved = ModuleDefMD.Load(copyPath);
			Assert.NotNull(FindType(saved, "DnSpy.SampleLibrary", "TaskItem"));
			Assert.Null(FindType(saved, "DnSpy.SampleLibrary", "WorkItem"));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}
}
