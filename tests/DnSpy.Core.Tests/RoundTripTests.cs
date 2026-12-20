using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class RoundTripTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	[Fact]
	public void Rename_InMemory_DecompilerAndDisassemblerSeeNewName_BeforeSaving()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var editor = new AssemblyEditor();
		var methodNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
			.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");

		var result = editor.Rename(methodNode, "CategorizeRenamed");
		Assert.True(result.Success, result.Error);
		Assert.True(assembly.HasInMemoryEdits);
		var renamedNode = assembly.FindNodeByToken(methodNode.Token);
		Assert.NotNull(renamedNode);
		Assert.Equal("CategorizeRenamed", renamedNode!.Name);

		var csharp = workspace.Decompiler.Decompile(assembly, renamedNode.Token, DecompilerLanguage.CSharp);
		Assert.True(csharp.Success, csharp.Error);
		Assert.Contains("CategorizeRenamed", csharp.Text);
		Assert.DoesNotContain("string Classify(", csharp.Text);

		var il = workspace.Decompiler.Decompile(assembly, renamedNode.Token, DecompilerLanguage.IL);
		Assert.True(il.Success, il.Error);
		Assert.Contains("CategorizeRenamed", il.Text);

		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var typeCSharp = workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.CSharp);
		Assert.True(typeCSharp.Success, typeCSharp.Error);
		Assert.Contains("CategorizeRenamed", typeCSharp.Text);

		var moduleIl = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
		Assert.True(moduleIl.Success, moduleIl.Error);
		Assert.Contains("CategorizeRenamed", moduleIl.Text);
	}

	[Fact]
	public void Rename_InMemory_ExportUsesEditedMetadata()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var editor = new AssemblyEditor();
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var result = editor.Rename(typeNode, "RenamedWorkItem");
		Assert.True(result.Success, result.Error);

		var target = Path.Combine(Path.GetTempPath(), "dnspy-next-roundtrip-export-" + Guid.NewGuid().ToString("N"));
		try
		{
			var exporter = new ProjectExporter();
			var export = exporter.Export(assembly, new ExportOptions(target));
			Assert.True(export.Success, string.Join("\n", export.Errors));
			Assert.True(File.Exists(export.ProjectFile));
			var allSource = string.Join("\n", Directory.GetFiles(target, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
			Assert.Contains("RenamedWorkItem", allSource);
			Assert.DoesNotContain("class WorkItem", allSource);
		}
		finally
		{
			if (Directory.Exists(target))
				Directory.Delete(target, recursive: true);
		}
	}

	[Fact]
	public void Rename_SaveAs_ReopenSavedAssembly_RoundTrips()
	{
		using var workspace = new AssemblyWorkspace();
		var copyDir = Path.Combine(Path.GetTempPath(), "dnspy-next-roundtrip-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(copyDir);
		try
		{
			var copyPath = Path.Combine(copyDir, "DnSpy.SampleLibrary.dll");
			File.Copy(SamplePath, copyPath, overwrite: true);
			File.Copy(Path.ChangeExtension(SamplePath, ".pdb"), Path.ChangeExtension(copyPath, ".pdb"), overwrite: true);
			var assembly = workspace.LoadAssembly(copyPath);
			var editor = new AssemblyEditor();
			var methodNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
				.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
			Assert.True(editor.Rename(methodNode, "CategorizeSaved").Success);

			var savedPath = Path.Combine(copyDir, "saved.dll");
			editor.SaveAs(assembly, savedPath);
			Assert.True(File.Exists(savedPath));
			Assert.False(assembly.IsDirty);

			using var reopenedWorkspace = new AssemblyWorkspace();
			var reopened = reopenedWorkspace.LoadAssembly(savedPath);
			var reopenedType = reopened.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			Assert.Contains(reopenedType.GetChildren(), n => n.Kind == AssemblyNodeKind.Method && n.Name == "CategorizeSaved");
			Assert.DoesNotContain(reopenedType.GetChildren(), n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
			var doc = reopenedWorkspace.Decompiler.Decompile(reopened, reopenedType.Token, DecompilerLanguage.CSharp);
			Assert.True(doc.Success, doc.Error);
			Assert.Contains("CategorizeSaved", doc.Text);
			Assert.DoesNotContain("string Classify(", doc.Text);
		}
		finally
		{
			try { Directory.Delete(copyDir, recursive: true); } catch { }
		}
	}
}
